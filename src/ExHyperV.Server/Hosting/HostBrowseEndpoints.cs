using System.Diagnostics;
using System.Text.Json;
using System.Xml;
using System.Xml.Linq;
using ExHyperV.Server.Api;
using ExHyperV.Server.Localization;
using ExHyperV.Services;
using ExHyperV.Tools;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace ExHyperV.Server.Hosting;

internal static class HostBrowseEndpoints
{
    private const int MaxDirectoryEntries = 500;
    internal const int MaxDirectoryScanEntries = 1024;
    private const int MaxGuardianXmlBytes = 512 * 1024;
    private static readonly HashSet<string> HiddenSystemFolders = new(StringComparer.OrdinalIgnoreCase)
        { "$RECYCLE.BIN", "System Volume Information" };

    internal sealed record GrantHostRequest(string? XmlContent = null, string? HostPath = null, string? Password = null, string? MetadataPath = null);

    internal static void Map(RouteGroupBuilder api, LaunchOptions options)
    {
        api.MapGet("/host/fs", (string? path, string? kind, string? ext, HttpContext context) =>
            ListHostFileSystem(options, context, path, kind, ext));

        api.MapPost("/vms/{vmId:guid}/vtpm/guardian-cert/export", (Guid vmId, HttpContext context) =>
            ExportGuardianCertificateAsync(options, vmId, context));

        api.MapPost("/vms/{vmId:guid}/vtpm/grant-host", (Guid vmId, HttpContext context) =>
            GrantHostAccessAsync(options, vmId, context));
    }

    private static SocketAuthorization RequireSession(HttpContext context, LaunchOptions options, string toolset, bool write)
    {
        var grant = (SocketAuthorization)context.Items[HttpAccess.SessionKey]!;
        if (grant.Scoped || !options.Toolsets.Contains(toolset))
            throw new UnauthorizedAccessException(L.Format("Browse_ToolsetOrPermissionDenied", toolset));
        if (write && options.ReadOnly)
            throw new UnauthorizedAccessException(L.Get("Browse_ReadOnlyBlocked"));
        return grant;
    }

    private static object ListHostFileSystem(LaunchOptions options, HttpContext context, string? path, string? kind, string? ext)
    {
        RequireSession(context, options, "host", write: false);
        var resolver = context.RequestServices.GetService<LocalPathResolver>() ?? LocalPathResolver.Default;
        var token = context.RequestAborted;
        token.ThrowIfCancellationRequested();
        string mode = string.IsNullOrWhiteSpace(kind) ? "any" : kind.Trim().ToLowerInvariant();
        if (mode is not ("any" or "dir" or "file"))
            throw new ArgumentException(L.Get("Browse_InvalidKind"));

        HashSet<string>? allowedExts = null;
        if (!string.IsNullOrWhiteSpace(ext))
        {
            allowedExts = ext.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
                .Select(e => e.StartsWith('.') ? e : "." + e)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
        }

        if (string.IsNullOrWhiteSpace(path))
        {
            var drives = DriveInfo.GetDrives()
                .Where(d => LocalPathResolver.IsLocal(resolver.GetDriveType(d.Name)) && d.IsReady)
                .Select(d => new
                {
                    name = string.IsNullOrWhiteSpace(d.VolumeLabel) ? d.Name.TrimEnd('\\') : $"{d.VolumeLabel} ({d.Name.TrimEnd('\\')})",
                    fullPath = d.RootDirectory.FullName,
                    isDirectory = true,
                    kind = "drive",
                    driveType = d.DriveType.ToString(),
                    sizeBytes = SafeDriveMetric(() => d.TotalSize),
                    freeBytes = SafeDriveMetric(() => d.AvailableFreeSpace),
                    lastWriteTimeUtc = (DateTimeOffset?)null
                })
                .OrderBy(d => d.fullPath, StringComparer.OrdinalIgnoreCase)
                .ToArray();

            return new
            {
                currentPath = string.Empty,
                parentPath = string.Empty,
                truncated = false,
                entries = drives
            };
        }

        string? normalized = null;
        string parentPath;
        var entries = new List<object>();
        bool truncated = false;
        var enumOpts = new EnumerationOptions { IgnoreInaccessible = true, AttributesToSkip = 0 };

        try
        {
            normalized = LocalFilePaths.Normalize(path.Trim(), resolver);
            parentPath = Directory.GetParent(normalized)?.FullName ?? string.Empty;
            using var handle = resolver.OpenDirectory(normalized);
            var info = new DirectoryInfo(resolver.RequireLocal(handle, normalized));
            var candidates = new List<FileSystemInfo>();
            using (var scan = info.EnumerateFileSystemInfos("*", enumOpts).GetEnumerator())
            {
                int scanned = 0;
                while (scan.MoveNext())
                {
                    token.ThrowIfCancellationRequested();
                    if (scanned >= MaxDirectoryScanEntries) { truncated = true; break; }
                    scanned++;
                    var item = scan.Current;
                    if ((item.Attributes & (FileAttributes.Hidden | FileAttributes.System)) != 0) continue;
                    if (item is DirectoryInfo && HiddenSystemFolders.Contains(item.Name)) continue;
                    if (item is FileInfo && (mode == "dir" || allowedExts is { Count: > 0 } && !allowedExts.Contains(item.Extension))) continue;
                    candidates.Add(item);
                }
            }

            foreach (var item in candidates.OrderBy(item => item is FileInfo).ThenBy(item => item.Name, StringComparer.OrdinalIgnoreCase))
            {
                token.ThrowIfCancellationRequested();
                if (entries.Count >= MaxDirectoryEntries) { truncated = true; break; }
                bool isDirectory = item is DirectoryInfo;
                entries.Add(new
                {
                    name = item.Name,
                    fullPath = Path.Combine(normalized, item.Name),
                    isDirectory,
                    kind = isDirectory ? "directory" : "file",
                    driveType = (string?)null,
                    sizeBytes = item is FileInfo file ? SafeDriveMetric(() => file.Length) : null,
                    freeBytes = (long?)null,
                    lastWriteTimeUtc = new DateTimeOffset(item.LastWriteTimeUtc, TimeSpan.Zero)
                });
            }
        }
        catch (UnauthorizedAccessException) when (normalized != null)
        {
            throw new UnauthorizedAccessException(L.Format("Browse_DirAccessDenied", normalized));
        }
        catch (DirectoryNotFoundException)
        {
            throw new KeyNotFoundException(L.Format("Browse_DirNotFound", normalized));
        }
        catch (Exception error) when (error is PathTooLongException || unchecked((uint)error.HResult) is 0x800700CE or 0x8007007B)
        {
            throw new ArgumentException(L.Format("Console_InvalidParam", nameof(path)), error);
        }
        catch (IOException error)
        {
            throw new InvalidOperationException(string.IsNullOrWhiteSpace(error.Message) ? L.Get("Browse_ReadDirFailed") : error.Message);
        }

        return new
        {
            currentPath = normalized,
            parentPath,
            truncated,
            entries
        };
    }

    private static long? SafeDriveMetric(Func<long> reader)
    {
        try { return reader(); }
        catch (Exception ex)
        {
            CoreDiagnostics.Report("ServerDriveMetricProbeFailed", TraceEventType.Verbose, error: ex);
            return null;
        }
    }

    private static StateTempDirectory VtpmTemp(LaunchOptions options) => new(options.StateDirectory, "tmp-vtpm", credential: true);

    private static async Task<IResult> ExportGuardianCertificateAsync(LaunchOptions options, Guid vmId, HttpContext context)
    {
        RequireSession(context, options, "vm", write: true);
        if (vmId == Guid.Empty) throw new ArgumentException(L.Get("Browse_InvalidVmId"));

        var vtpmTemp = VtpmTemp(options);
        string tempPath = vtpmTemp.PrepareFilePath($"guardian-{vmId:N}-{Guid.NewGuid():N}.xml");
        try
        {
            var result = await VmSecurityService.ExportLocalGuardianAsync(vmId, tempPath);
            if (!result.Success) return MapCoreFailure(result);
            string xmlContent = await vtpmTemp.ReadAllTextVerifiedAsync(tempPath, context.RequestAborted);
            return Results.Ok(new
            {
                fileName = $"{Environment.MachineName}-Guardian.xml",
                xmlContent
            });
        }
        finally
        {
            try { vtpmTemp.TryDelete(tempPath); } catch { }
        }
    }

    private static async Task<IResult> GrantHostAccessAsync(LaunchOptions options, Guid vmId, HttpContext context)
    {
        RequireSession(context, options, "vm", write: true);
        if (vmId == Guid.Empty) throw new ArgumentException(L.Get("Browse_InvalidVmId"));

        if (context.Request.ContentLength > MaxGuardianXmlBytes)
            throw new BadHttpRequestException(L.Get("Browse_CertPayloadTooLarge"), 413);
        if (context.Features.Get<IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } bodyLimit)
            bodyLimit.MaxRequestBodySize = Math.Min(bodyLimit.MaxRequestBodySize ?? MaxGuardianXmlBytes, MaxGuardianXmlBytes);

        GrantHostRequest? body;
        try
        {
            body = await JsonSerializer.DeserializeAsync(
                context.Request.Body, ServerWebJsonContext.Default.GrantHostRequest, context.RequestAborted);
        }
        catch (JsonException)
        {
            throw new ArgumentException(L.Get("Browse_InvalidBody"));
        }

        if (body == null) throw new ArgumentException(L.Get("Browse_CertOrPathRequired"));

        var resolver = context.RequestServices.GetService<LocalPathResolver>() ?? LocalPathResolver.Default;
        string? normalizedMetadataPath = !string.IsNullOrWhiteSpace(body.MetadataPath)
            ? LocalFilePaths.Normalize(body.MetadataPath.Trim(), resolver)
            : null;

        string? tempPath = null;
        string effectivePath;
        if (!string.IsNullOrWhiteSpace(body.XmlContent))
        {
            if (body.XmlContent.Length > MaxGuardianXmlBytes)
                throw new ArgumentException(L.Get("Browse_CertContentTooLarge"));
            try
            {
                using var stringReader = new StringReader(body.XmlContent);
                using var xmlReader = XmlReader.Create(stringReader, new XmlReaderSettings
                {
                    DtdProcessing = DtdProcessing.Prohibit,
                    XmlResolver = null
                });
                _ = XDocument.Load(xmlReader, LoadOptions.None);
            }
            catch (XmlException)
            {
                throw new ArgumentException(L.Get("Browse_CertInvalidXml"));
            }

            var vtpmTemp = VtpmTemp(options);
            tempPath = await vtpmTemp.WriteNewTextAsync($"grant-{vmId:N}-{Guid.NewGuid():N}.xml", body.XmlContent, context.RequestAborted);
            effectivePath = tempPath;
        }
        else if (!string.IsNullOrWhiteSpace(body.HostPath))
        {
            effectivePath = LocalFilePaths.Normalize(body.HostPath.Trim(), resolver);
        }
        else
        {
            throw new ArgumentException(L.Get("Browse_CertOrLocalPathRequired"));
        }

        try
        {
            using var hostFile = tempPath == null ? OpenGuardian(effectivePath) : null;
            using var metadata = normalizedMetadataPath != null ? OpenGuardian(normalizedMetadataPath) : null;
            if (hostFile != null) effectivePath = resolver.RequireLocal(hostFile.SafeFileHandle, effectivePath);
            if (metadata != null) normalizedMetadataPath = resolver.RequireLocal(metadata.SafeFileHandle, normalizedMetadataPath!);
            var result = await VmSecurityService.GrantHostAccessAsync(vmId, effectivePath, body.Password, normalizedMetadataPath);
            if (!result.Success) return MapCoreFailure(result);
            return Results.Ok(new { success = true });
        }
        finally
        {
            if (tempPath != null)
            {
                try { VtpmTemp(options).TryDelete(tempPath); } catch { }
            }
        }
    }

    private static FileStream OpenGuardian(string path)
    {
        try { return new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read); }
        catch (IOException error) when (error is FileNotFoundException or DirectoryNotFoundException)
        { throw new KeyNotFoundException(L.Get("Browse_CertOrLocalPathRequired")); }
    }

    private static IResult MapCoreFailure(ApiResponse result)
    {
        var presented = CoreErrorPresenter.Present(result, Api.DisplayText.ResolveUiCulture());
        string summary = string.IsNullOrWhiteSpace(presented.Summary)
            ? Api.DisplayText.Clean(L.Get("Common_OperationFailed"))
            : presented.Summary;
        string detail = string.IsNullOrWhiteSpace(presented.Detail) ? summary : presented.Detail;
        int status = result.ErrorKind switch
        {
            ApiErrorKind.InvalidArgument => 400,
            ApiErrorKind.AccessDenied => 403,
            ApiErrorKind.NotFound => 404,
            ApiErrorKind.InvalidState or ApiErrorKind.Conflict => 409,
            _ => 200
        };
        var payload = new CoreFailureReply(
            false,
            presented.ErrorKind,
            summary,
            detail,
            presented.DiagnosticCode.ToString(),
            result.DiagnosticArgs,
            result.Code,
            result.ErrorSource.ToString());
        if (status == 200)
            return Results.Json(payload, ServerWebJsonContext.Default.CoreFailureReply);
        return Results.Json(payload, ServerWebJsonContext.Default.CoreFailureReply, statusCode: status);
    }
}
