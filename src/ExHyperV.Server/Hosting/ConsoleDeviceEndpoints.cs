using System.Text.Json;
using ExHyperV.ConsoleIpc;
using ExHyperV.Server.Localization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace ExHyperV.Server.Hosting;

internal static class ConsoleDeviceEndpoints
{
    private const long MaxCameraFileBytes = 512L * 1024 * 1024;
    private static readonly HashSet<string> AllowedCameraExtensions = new(StringComparer.OrdinalIgnoreCase)
        { ".mp4", ".mkv", ".mov", ".avi", ".webm", ".m4v" };

    internal sealed record Selection(string Id);
    internal sealed record CameraFilePathRequest(string? Path);

    internal static ConsoleRights ChangeRight(IpcMessage operation) =>
        operation is IpcMessage.DisplayApply or IpcMessage.DisplayModes or IpcMessage.TransportApply or IpcMessage.TransportModes or IpcMessage.DisplayRefresh
            ? ConsoleRights.DisplayMode
            : ConsoleRights.Control;

    private static string CameraTempDir(LaunchOptions options) => Path.Combine(options.StateDirectory, "tmp-camera");

    private static void TryPruneCameraTempDir(LaunchOptions options, string? keepPath = null)
    {
        try
        {
            string dir = CameraTempDir(options);
            if (!Directory.Exists(dir)) return;
            foreach (string file in Directory.EnumerateFiles(dir))
            {
                if (keepPath != null && string.Equals(file, keepPath, StringComparison.OrdinalIgnoreCase)) continue;
                try { File.Delete(file); } catch { }
            }
        }
        catch { }
    }

    internal static void Map(RouteGroupBuilder api, LaunchOptions options)
    {
        const string path = "/vms/{vmId:guid}/console/devices/";

        async Task<(SocketAuthorization Grant, bool CanChange)> AuthorizeAsync(Guid vmId, HttpContext context, ConsoleDirectory directory, IpcMessage operation)
        {
            var grant = (SocketAuthorization)context.Items[HttpAccess.SessionKey]!;
            bool query = operation is IpcMessage.CameraSources or IpcMessage.UsbDevices or IpcMessage.DisplayModes or IpcMessage.TransportModes;
            if (grant.Subject == "loopback" || grant.Scoped || !options.Toolsets.Contains("console") ||
                !HttpAccess.SecureConsole(context) || !query && options.ReadOnly)
                throw new UnauthorizedAccessException(L.Get("Device_Unauthorized"));
            var vm = await directory.InspectVm(vmId, context.RequestAborted);
            var rights = directory.Allowed(ConsoleDirectory.ExtensionSlot, vmId, grant, options, vm, true, out var access);
            rights &= grant.Rights;
            if (!rights.HasFlag(ConsoleRights.Watch) || access?.Ipc == null || access.Revoked.IsCancellationRequested)
                throw new UnauthorizedAccessException(L.Get("Device_ExtensionUnavailable"));
            var required = ChangeRight(operation);
            bool canChange = !options.ReadOnly && rights.HasFlag(required);
            if (!query && !canChange) throw new UnauthorizedAccessException();
            return (grant, canChange);
        }

        async Task<ConsoleDeviceList> Device(Guid vmId, HttpContext context, ConsoleDirectory directory,
            IpcMessage operation, string? id)
        {
            var (grant, canChange) = await AuthorizeAsync(vmId, context, directory, operation);
            var discovery = context.RequestServices.GetService<ConsoleIpcDiscovery>();
            var result = await ConsoleDeviceClient.Call(vmId, grant.Subject, 2, operation, id, context.RequestAborted, discovery: discovery);
            if (operation == IpcMessage.CameraStop) TryPruneCameraTempDir(options);
            return result with { CanChange = result.CanChange && canChange };
        }

        async Task<ConsoleDeviceList> StartCameraFile(Guid vmId, HttpContext context, ConsoleDirectory directory)
        {
            var (grant, canChange) = await AuthorizeAsync(vmId, context, directory, IpcMessage.CameraStartFile);
            string mediaPath;
            bool uploadedTemp = false;
            if (context.Request.HasFormContentType)
            {
                // Reserve small envelope headroom for multipart boundaries while file.Length enforces the exact 512 MiB cap.
                const long maxMultipartBodyBytes = MaxCameraFileBytes + (1024L * 1024);
                if (context.Features.Get<IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } bodyLimit)
                    bodyLimit.MaxRequestBodySize = maxMultipartBodyBytes;
                context.Features.Set<IFormFeature>(new FormFeature(context.Request, new FormOptions
                {
                    MultipartBodyLengthLimit = maxMultipartBodyBytes
                }));
                var form = await context.Request.ReadFormAsync(context.RequestAborted);
                var file = form.Files.GetFile("file") ?? form.Files.FirstOrDefault();
                if (file == null || file.Length <= 0 || file.Length > MaxCameraFileBytes)
                    throw new ArgumentException(L.Get("Device_CameraInvalidFile"));
                string ext = Path.GetExtension(file.FileName ?? string.Empty);
                if (!AllowedCameraExtensions.Contains(ext))
                    throw new ArgumentException(L.Get("Device_CameraUnsupportedExt"));
                string tempDir = CameraTempDir(options);
                Directory.CreateDirectory(tempDir);
                mediaPath = Path.Combine(tempDir, $"{vmId:N}_{Guid.NewGuid():N}{ext}");
                uploadedTemp = true;
                try
                {
                    await using (var target = new FileStream(mediaPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                        await file.CopyToAsync(target, context.RequestAborted);
                }
                catch
                {
                    try { File.Delete(mediaPath); } catch { }
                    throw;
                }
            }
            else
            {
                CameraFilePathRequest? body = null;
                try { body = await JsonSerializer.DeserializeAsync<CameraFilePathRequest>(context.Request.Body, new JsonSerializerOptions(JsonSerializerDefaults.Web), context.RequestAborted); }
                catch (JsonException) { throw new ArgumentException(L.Get("Device_CameraPathRequired")); }
                string rawPath = (body?.Path ?? string.Empty).Trim();
                if (string.IsNullOrWhiteSpace(rawPath))
                    throw new ArgumentException(L.Get("Device_CameraPathRequired"));
                mediaPath = LocalFilePaths.Normalize(rawPath);
                string ext = Path.GetExtension(mediaPath);
                if (!AllowedCameraExtensions.Contains(ext))
                    throw new ArgumentException(L.Get("Device_CameraUnsupportedExt"));
                if (!File.Exists(mediaPath))
                    throw new KeyNotFoundException(L.Get("Device_CameraFileNotFound"));
            }

            try
            {
                using var stream = new FileStream(mediaPath, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
                var discovery = context.RequestServices.GetService<ConsoleIpcDiscovery>();
                var result = await ConsoleDeviceClient.Call(vmId, grant.Subject, 2, IpcMessage.CameraStartFile, null, context.RequestAborted, stream, discovery);
                if (uploadedTemp) TryPruneCameraTempDir(options, mediaPath);
                return result with { CanChange = result.CanChange && canChange };
            }
            catch
            {
                if (uploadedTemp) { try { File.Delete(mediaPath); } catch { } }
                throw;
            }
        }

        foreach (var (route, op) in new[] { ("camera", IpcMessage.CameraSources), ("usb", IpcMessage.UsbDevices),
                ("display", IpcMessage.DisplayModes), ("transport", IpcMessage.TransportModes) })
            api.MapGet(path + route, (Guid vmId, HttpContext ctx, ConsoleDirectory directory) =>
                Device(vmId, ctx, directory, op, null));
        foreach (var (route, op) in new[] { ("camera/start", IpcMessage.CameraStart), ("camera/stop", IpcMessage.CameraStop),
                ("display/apply", IpcMessage.DisplayApply), ("transport/apply", IpcMessage.TransportApply),
                ("usb/assign", IpcMessage.UsbAssign), ("usb/return", IpcMessage.UsbReturn), ("usb/recover", IpcMessage.UsbRecover) })
            api.MapPost(path + route, (Guid vmId, Selection selection, HttpContext ctx, ConsoleDirectory directory) =>
                Device(vmId, ctx, directory, op, selection.Id));
        api.MapPost(path + "camera/startFile", (Guid vmId, HttpContext ctx, ConsoleDirectory directory) =>
            StartCameraFile(vmId, ctx, directory));
    }
}
