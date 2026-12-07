using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using ExHyperV.Models;
using R = ExHyperV.Properties.Resources;

namespace ExHyperV.Services;

internal static class LinuxGpuPvBundleService
{
    internal const string GuestSetupCommand = "sudo mount -L GPUPV /mnt && sudo sh /mnt/setup";
    internal const string IsoVolumeLabel = "GPUPV";
    internal const string DefaultCdnBaseUrl = "https://api.exhyperv.com/packages/linux-gpupv";
    private const string Sha256SumsAssetName = "SHA256SUMS";
    private const int MaxJsonEntryBytes = 4 * 1024 * 1024;
    private const int MaxSha256SumsBytes = 1 * 1024 * 1024;
    private const long MaxDownloadArchiveBytes = 4L * 1024 * 1024 * 1024;
    private const int MaxArchiveEntries = 4096;
    private const long MaxExtractedTotalBytes = 8L * 1024 * 1024 * 1024;
    internal const string SolidModulesArchivePath = "prebuilt/modules.tar.xz";
    internal static readonly string[] RequiredLibraries = ["libdxcore.so", "libd3d12.so", "libd3d12core.so"];
    private static ReadOnlySpan<byte> XzMagicBytes => [0xFD, 0x37, 0x7A, 0x58, 0x5A, 0x00];
    private static readonly Regex LowerSha256Regex = new("^[0-9a-f]{64}$", RegexOptions.Compiled);
    private static readonly Regex VersionRegex = new("^[A-Za-z0-9][A-Za-z0-9._-]*$", RegexOptions.Compiled);
    private static readonly Regex ReleaseRegex = new("^[A-Za-z0-9][A-Za-z0-9.+_-]*$", RegexOptions.Compiled);
    private static readonly Regex SafeAssetNameRegex = new(@"^linuxpv-bundle-[A-Za-z0-9._-]+\.zip$", RegexOptions.Compiled);
    private static readonly Regex Sha256LineRegex = new(@"^([0-9a-fA-F]{64})\s+\*?(.+)$", RegexOptions.Compiled);

    private static readonly HttpClient SharedHttpClient = CreateHttpClient();

    internal static string GetTargetArchitecture() => RuntimeInformation.OSArchitecture switch
    {
        Architecture.X64 => "x86_64",
        Architecture.Arm64 => "aarch64",
        var other => throw new NotSupportedException(string.Format(R.Error_Gpu_LinuxArchUnsupported, other))
    };

    internal static ushort GetExpectedElfMachine(string arch) => arch switch
    {
        "x86_64" => 62,
        "aarch64" => 183,
        _ => throw new ArgumentOutOfRangeException(nameof(arch), arch, null)
    };

    internal static bool IsValidElf64Header(ReadOnlySpan<byte> header, ushort expectedMachine, ReadOnlySpan<ushort> allowedTypes)
    {
        if (header.Length < 64) return false;
        // 0x7F 'E' 'L' 'F', ELFCLASS64 (2), ELFDATA2LSB (1)
        if (header[0] != 0x7F || header[1] != (byte)'E' || header[2] != (byte)'L' || header[3] != (byte)'F'
            || header[4] != 2 || header[5] != 1)
            return false;

        ushort eType = (ushort)(header[16] | (header[17] << 8));
        ushort eMachine = (ushort)(header[18] | (header[19] << 8));
        if (eMachine != expectedMachine) return false;

        foreach (ushort allowed in allowedTypes)
        {
            if (eType == allowed) return true;
        }
        return false;
    }

    internal static void AssertValidElf64File(string filePath, ushort expectedMachine, ReadOnlySpan<ushort> allowedTypes, string label)
    {
        Span<byte> header = stackalloc byte[64];
        using var stream = File.OpenRead(filePath);
        int totalRead = 0;
        while (totalRead < 64)
        {
            int n = stream.Read(header[totalRead..]);
            if (n <= 0) break;
            totalRead += n;
        }
        if (totalRead < 64 || !IsValidElf64Header(header, expectedMachine, allowedTypes))
            throw new LinuxBundleException(string.Format(R.Error_Gpu_LinuxBundleBadElf, label));
    }

    internal static Task<LinuxGpuPvBundleInfo> InspectAsync(
        string zipPath,
        string? expectedArch = null,
        Action<int>? progressPercent = null,
        CancellationToken cancellationToken = default)
        => Task.Run(() => ValidateAndInspectCore(zipPath, expectedArch ?? GetTargetArchitecture(), progressPercent, cancellationToken), cancellationToken);

    internal static Task<LinuxGpuPvBundleInfo> ExtractAndVerifyAsync(
        string zipPath,
        string destinationDirectory,
        string? expectedArch = null,
        Action<int>? progressPercent = null,
        CancellationToken cancellationToken = default)
        => Task.Run(() =>
        {
            string arch = expectedArch ?? GetTargetArchitecture();
            var info = ValidateAndInspectCore(zipPath, arch, pct => progressPercent?.Invoke(pct / 2), cancellationToken);
            ExtractSafeCore(zipPath, destinationDirectory, arch, pct => progressPercent?.Invoke(50 + pct / 2), cancellationToken);
            return info;
        }, cancellationToken);

    internal static Task<string> DownloadLatestAsync(
        Action<int, string>? progress = null,
        CancellationToken cancellationToken = default)
        => DownloadLatestCoreAsync(SharedHttpClient, DefaultCdnBaseUrl, GetDefaultCacheDirectory(), GetTargetArchitecture(), progress, cancellationToken);

    internal static Task<string> DownloadLatestCoreAsync(
        HttpClient httpClient,
        string cdnBaseUrl,
        string cacheDirectory,
        string expectedArch,
        Action<int, string>? progress = null,
        CancellationToken cancellationToken = default) =>
        DownloadFromCdnInternalAsync(httpClient, cdnBaseUrl, cacheDirectory, expectedArch, progress, cancellationToken);

    private static async Task<string> DownloadFromCdnInternalAsync(
        HttpClient httpClient,
        string cdnBaseUrl,
        string cacheDirectory,
        string expectedArch,
        Action<int, string>? progress,
        CancellationToken cancellationToken)
    {
        progress?.Invoke(0, R.Msg_Gpu_FetchingBundleInfo);
        string trimmedBase = cdnBaseUrl.TrimEnd('/');
        string sumsUrl = $"{trimmedBase}/{Sha256SumsAssetName}";
        string sumsText;
        try
        {
            using var req = CreateDownloadRequest(sumsUrl);
            using var resp = await httpClient.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
            EnsureHttpSuccess(resp);
            if (string.Equals(resp.Content.Headers.ContentType?.MediaType, "text/html", StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Unexpected HTML response");
            if (resp.Content.Headers.ContentLength is > MaxSha256SumsBytes)
                throw new InvalidDataException("SHA256SUMS exceeds 1 MiB limit.");
            await using var sumsStream = await resp.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
            byte[] sumsBytes = await ReadStreamBoundedAsync(sumsStream, MaxSha256SumsBytes, cancellationToken).ConfigureAwait(false);
            sumsText = Encoding.UTF8.GetString(sumsBytes);
        }
        catch (OperationCanceledException) { throw; }
        catch (LinuxBundleException) { throw; }
        catch (Exception ex)
        {
            throw new LinuxBundleException(string.Format(R.Error_Gpu_LinuxBundleOnlineFetchFailed, ex.Message), ex);
        }

        (string assetName, string expectedZipHash) = FindArchBundleInSha256Sums(sumsText, expectedArch)
            ?? throw new LinuxBundleException(string.Format(R.Error_Gpu_LinuxBundleArchAssetMissing, expectedArch));

        string downloadUrl = $"{trimmedBase}/{assetName}";
        return await DownloadAndVerifyBundleAsync(
            httpClient,
            assetName,
            downloadUrl,
            expectedZipHash,
            cacheDirectory,
            expectedArch,
            progress,
            cancellationToken).ConfigureAwait(false);
    }

    private static async Task<string> DownloadAndVerifyBundleAsync(
        HttpClient httpClient,
        string assetName,
        string downloadUrl,
        string expectedZipHash,
        string cacheDirectory,
        string expectedArch,
        Action<int, string>? progress,
        CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(cacheDirectory);
        string cachedPath = Path.Combine(cacheDirectory, assetName);
        if (File.Exists(cachedPath))
        {
            try
            {
                string existingHash = await ComputeFileSha256Async(cachedPath, cancellationToken).ConfigureAwait(false);
                if (string.Equals(existingHash, expectedZipHash, StringComparison.OrdinalIgnoreCase))
                {
                    await Task.Run(() => ValidateAndInspectCore(cachedPath, expectedArch, null, cancellationToken), cancellationToken).ConfigureAwait(false);
                    progress?.Invoke(100, string.Format(R.Msg_Gpu_DownloadingBundlePct, 100));
                    return cachedPath;
                }
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception)
            {
                // 缓存文件损坏或失效时忽略缓存并重新下载
            }
        }

        string partPath = Path.Combine(cacheDirectory, $"{assetName}.{Guid.NewGuid():N}.part");
        try
        {
            using var req = CreateDownloadRequest(downloadUrl);
            using var resp = await httpClient.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
            EnsureHttpSuccess(resp);

            long totalBytes = resp.Content.Headers.ContentLength ?? 0;
            if (totalBytes > MaxDownloadArchiveBytes)
                throw new InvalidDataException("Bundle archive exceeds 4 GiB limit.");
            long receivedBytes = 0;
            int lastPct = -1;

            await using (var remoteStream = await resp.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false))
            await using (var fileStream = new FileStream(partPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, useAsync: true))
            {
                byte[] buffer = new byte[81920];
                int read;
                while ((read = await remoteStream.ReadAsync(buffer, cancellationToken).ConfigureAwait(false)) > 0)
                {
                    receivedBytes += read;
                    if (receivedBytes > MaxDownloadArchiveBytes)
                        throw new InvalidDataException("Bundle archive exceeds 4 GiB limit.");
                    await fileStream.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
                    int pct = totalBytes > 0
                        ? (int)Math.Clamp(receivedBytes * 100L / totalBytes, 0, 99)
                        : 0;
                    if (pct != lastPct)
                    {
                        lastPct = pct;
                        progress?.Invoke(pct, string.Format(R.Msg_Gpu_DownloadingBundlePct, pct));
                    }
                }
                await fileStream.FlushAsync(cancellationToken).ConfigureAwait(false);
            }

            string actualHash = await ComputeFileSha256Async(partPath, cancellationToken).ConfigureAwait(false);
            if (!string.Equals(actualHash, expectedZipHash, StringComparison.OrdinalIgnoreCase))
                throw new LinuxBundleException(string.Format(R.Error_Gpu_LinuxBundleChecksumMismatch, assetName));

            await Task.Run(() => ValidateAndInspectCore(partPath, expectedArch, null, requireZipExtension: false, cancellationToken), cancellationToken).ConfigureAwait(false);
            File.Move(partPath, cachedPath, overwrite: true);
            progress?.Invoke(100, string.Format(R.Msg_Gpu_DownloadingBundlePct, 100));
            return cachedPath;
        }
        catch (OperationCanceledException) { throw; }
        catch (LinuxBundleException) { throw; }
        catch (Exception ex)
        {
            throw new LinuxBundleException(string.Format(R.Error_Gpu_LinuxBundleDownloadFailed, ex.Message), ex);
        }
        finally
        {
            try { if (File.Exists(partPath)) File.Delete(partPath); } catch { }
        }
    }

    private static LinuxGpuPvBundleInfo ValidateAndInspectCore(
        string zipPath,
        string expectedArch,
        Action<int>? progressPercent,
        CancellationToken cancellationToken)
        => ValidateAndInspectCore(zipPath, expectedArch, progressPercent, requireZipExtension: true, cancellationToken);

    private static LinuxGpuPvBundleInfo ValidateAndInspectCore(
        string zipPath,
        string expectedArch,
        Action<int>? progressPercent,
        bool requireZipExtension,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(zipPath) || !File.Exists(zipPath))
            throw new LinuxBundleException(R.Error_Gpu_LinuxBundleNotFound);

        var fileInfo = new FileInfo(zipPath);
        if (requireZipExtension && !string.Equals(fileInfo.Extension, ".zip", StringComparison.OrdinalIgnoreCase))
            throw new LinuxBundleException(R.Error_Gpu_LinuxBundleNotZip);

        ushort expectedMachine = GetExpectedElfMachine(expectedArch);

        ZipArchive archive;
        try
        {
            archive = ZipFile.OpenRead(fileInfo.FullName);
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException)
        {
            throw new LinuxBundleException(string.Format(R.Error_Gpu_LinuxBundleInvalidZip, ex.Message), ex);
        }

        using (archive)
        {
            if (archive.Entries.Count > MaxArchiveEntries)
                throw new LinuxBundleException(string.Format(R.Error_Gpu_LinuxBundleInvalidZip, "Archive entry count exceeds limit."));

            var entryMap = new Dictionary<string, ZipArchiveEntry>(StringComparer.Ordinal);
            var caseInsensitivePaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            long declaredTotalBytes = 0;
            bool hasKernelFiles = false;

            foreach (var entry in archive.Entries)
            {
                cancellationToken.ThrowIfCancellationRequested();
                string fullName = entry.FullName;
                if (!IsAllowedBundleEntryPath(fullName))
                    throw new LinuxBundleException(string.Format(R.Error_Gpu_LinuxBundleUnsafePath, fullName));

                if (fullName.EndsWith('/')) continue;
                if (entry.Length < 0 || entry.Length > MaxExtractedTotalBytes - declaredTotalBytes)
                    throw new LinuxBundleException(string.Format(R.Error_Gpu_LinuxBundleInvalidZip, "Archive uncompressed size exceeds limit."));
                declaredTotalBytes += entry.Length;

                if (!entryMap.TryAdd(fullName, entry) || !caseInsensitivePaths.Add(fullName))
                    throw new LinuxBundleException(string.Format(R.Error_Gpu_LinuxBundleDuplicateEntry, fullName));

                if (fullName.StartsWith("kernel/", StringComparison.Ordinal))
                    hasKernelFiles = true;
            }

            if (!entryMap.ContainsKey("guest/setup") || !hasKernelFiles)
                throw new LinuxBundleException(R.Error_Gpu_LinuxBundleMissingCoreFiles);

            if (!entryMap.TryGetValue("manifest.json", out var manifestEntry))
                throw new LinuxBundleException(string.Format(R.Error_Gpu_LinuxBundleMissingMember, "manifest.json"));

            LinuxBundleManifest manifest = ReadJsonEntry(manifestEntry, CoreJson.Default.LinuxBundleManifest, "manifest.json");
            if (manifest.SchemaVersion is not (1 or 2) || string.IsNullOrWhiteSpace(manifest.Version) || !VersionRegex.IsMatch(manifest.Version))
                throw new LinuxBundleException(R.Error_Gpu_LinuxBundleBadManifest);

            if (!string.Equals(manifest.Arch, expectedArch, StringComparison.Ordinal))
                throw new LinuxBundleException(string.Format(R.Error_Gpu_LinuxBundleArchMismatch, expectedArch, manifest.Arch));

            if (!LowerSha256Regex.IsMatch(manifest.ProbeSha256 ?? string.Empty))
                throw new LinuxBundleException(string.Format(R.Error_Gpu_LinuxBundleBadChecksumSpec, "guest/d3d12-compute"));

            foreach (string libName in RequiredLibraries)
            {
                if (!manifest.Libraries.TryGetValue(libName, out string? hash) || !LowerSha256Regex.IsMatch(hash ?? string.Empty))
                    throw new LinuxBundleException(string.Format(R.Error_Gpu_LinuxBundleMissingMember, $"lib/{libName}"));
            }

            if (!entryMap.TryGetValue("prebuilt/index.json", out var indexEntry))
                throw new LinuxBundleException(string.Format(R.Error_Gpu_LinuxBundleMissingMember, "prebuilt/index.json"));

            List<LinuxBundleKernelEntry> indexEntries = ReadJsonEntry(indexEntry, CoreJson.Default.ListLinuxBundleKernelEntry, "prebuilt/index.json");
            if (indexEntries.Count == 0 || !KernelListsEqual(indexEntries, manifest.Kernels))
                throw new LinuxBundleException(R.Error_Gpu_LinuxBundleBadKernelIndex);

            var verifications = new List<(string MemberName, string ExpectedHash, ushort[] AllowedElfTypes)>(RequiredLibraries.Length + 1 + indexEntries.Count);
            foreach (string libName in RequiredLibraries)
                verifications.Add(($"lib/{libName}", manifest.Libraries[libName], [3]));

            verifications.Add(("guest/d3d12-compute", manifest.ProbeSha256!, [2, 3]));

            foreach (var kernel in indexEntries)
            {
                if (!ReleaseRegex.IsMatch(kernel.Release ?? string.Empty)
                    || !string.Equals(kernel.Arch, expectedArch, StringComparison.Ordinal)
                    || !string.Equals(kernel.Name, "dxgkrnl", StringComparison.Ordinal)
                    || !(kernel.Vermagic ?? string.Empty).StartsWith(kernel.Release + " ", StringComparison.Ordinal)
                    || !LowerSha256Regex.IsMatch(kernel.Sha256 ?? string.Empty))
                    throw new LinuxBundleException(string.Format(R.Error_Gpu_LinuxBundleBadKernelMeta, kernel.Release));

                if (manifest.SchemaVersion == 1)
                    verifications.Add(($"prebuilt/{expectedArch}/{kernel.Release}/dxgkrnl.ko", kernel.Sha256!, [1]));
            }

            long remainingVerifyBudget = MaxExtractedTotalBytes;
            int totalVerifications = verifications.Count + (manifest.SchemaVersion == 2 ? 1 : 0);
            for (int i = 0; i < verifications.Count; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var (memberName, expectedHash, allowedTypes) = verifications[i];
                if (!entryMap.TryGetValue(memberName, out var memberEntry))
                    throw new LinuxBundleException(string.Format(R.Error_Gpu_LinuxBundleMissingMember, memberName));

                VerifyZipMemberElfAndSha256(memberEntry, memberName, expectedHash, expectedMachine, allowedTypes, ref remainingVerifyBudget, cancellationToken);
                progressPercent?.Invoke((i + 1) * 100 / Math.Max(1, totalVerifications));
            }

            if (manifest.SchemaVersion == 2)
            {
                if (!string.Equals(manifest.ModulesArchive, SolidModulesArchivePath, StringComparison.Ordinal))
                    throw new LinuxBundleException(R.Error_Gpu_LinuxBundleBadManifest);
                if (!LowerSha256Regex.IsMatch(manifest.ModulesSha256 ?? string.Empty))
                    throw new LinuxBundleException(string.Format(R.Error_Gpu_LinuxBundleBadChecksumSpec, SolidModulesArchivePath));
                if (!entryMap.TryGetValue(SolidModulesArchivePath, out var modulesEntry))
                    throw new LinuxBundleException(string.Format(R.Error_Gpu_LinuxBundleMissingMember, SolidModulesArchivePath));

                VerifyZipMemberMagicAndSha256(modulesEntry, SolidModulesArchivePath, manifest.ModulesSha256!, XzMagicBytes, ref remainingVerifyBudget, cancellationToken);
                progressPercent?.Invoke(100);
            }

            return new LinuxGpuPvBundleInfo(
                fileInfo.FullName,
                fileInfo.Name,
                manifest.Version,
                manifest.Arch,
                indexEntries.Count,
                fileInfo.Length);
        }
    }

    private static void ExtractSafeCore(
        string zipPath,
        string destinationDirectory,
        string expectedArch,
        Action<int>? progressPercent,
        CancellationToken cancellationToken)
    {
        string destRoot = Path.GetFullPath(destinationDirectory).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        string destPrefix = destRoot + Path.DirectorySeparatorChar;
        Directory.CreateDirectory(destRoot);

        using var archive = ZipFile.OpenRead(zipPath);
        if (archive.Entries.Count > MaxArchiveEntries)
            throw new LinuxBundleException(string.Format(R.Error_Gpu_LinuxBundleInvalidZip, "Archive entry count exceeds limit."));

        int total = Math.Max(1, archive.Entries.Count);
        int count = 0;
        long remainingBudget = MaxExtractedTotalBytes;
        var extractedPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        byte[] copyBuffer = new byte[81920];

        foreach (var entry in archive.Entries)
        {
            cancellationToken.ThrowIfCancellationRequested();
            count++;
            string fullName = entry.FullName;
            if (!IsAllowedBundleEntryPath(fullName))
                throw new LinuxBundleException(string.Format(R.Error_Gpu_LinuxBundleUnsafePath, fullName));

            if (fullName.EndsWith('/')) continue;
            if (!extractedPaths.Add(fullName))
                throw new LinuxBundleException(string.Format(R.Error_Gpu_LinuxBundleDuplicateEntry, fullName));
            if (entry.Length < 0 || entry.Length > remainingBudget)
                throw new LinuxBundleException(string.Format(R.Error_Gpu_LinuxBundleInvalidZip, "Archive uncompressed size exceeds limit."));

            string relative = fullName.Replace('/', Path.DirectorySeparatorChar);
            string targetPath = Path.GetFullPath(Path.Combine(destRoot, relative));
            if (!targetPath.StartsWith(destPrefix, StringComparison.OrdinalIgnoreCase))
                throw new LinuxBundleException(string.Format(R.Error_Gpu_LinuxBundleUnsafePath, fullName));

            string? parentDir = Path.GetDirectoryName(targetPath);
            if (!string.IsNullOrEmpty(parentDir)) Directory.CreateDirectory(parentDir);

            using (var src = entry.Open())
            using (var dst = new FileStream(targetPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                int read;
                while ((read = src.Read(copyBuffer, 0, copyBuffer.Length)) > 0)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (read > remainingBudget)
                        throw new LinuxBundleException(string.Format(R.Error_Gpu_LinuxBundleInvalidZip, "Archive uncompressed size exceeds limit."));
                    remainingBudget -= read;
                    dst.Write(copyBuffer, 0, read);
                }
            }
            progressPercent?.Invoke(count * 100 / total);
        }

        // 解压后再核对核心文件存在及 ELF/XZ 头部完整性。
        ushort expectedMachine = GetExpectedElfMachine(expectedArch);
        foreach (string libName in RequiredLibraries)
            AssertValidElf64File(Path.Combine(destRoot, "lib", libName), expectedMachine, [3], $"lib/{libName}");
        AssertValidElf64File(Path.Combine(destRoot, "guest", "d3d12-compute"), expectedMachine, [2, 3], "guest/d3d12-compute");

        string solidModulesOnDisk = Path.Combine(destRoot, "prebuilt", "modules.tar.xz");
        if (File.Exists(solidModulesOnDisk))
        {
            Span<byte> xzHead = stackalloc byte[6];
            using var xzStream = File.OpenRead(solidModulesOnDisk);
            int totalRead = 0;
            while (totalRead < xzHead.Length)
            {
                int chunk = xzStream.Read(xzHead[totalRead..]);
                if (chunk == 0) break;
                totalRead += chunk;
            }
            if (totalRead < xzHead.Length || !xzHead.SequenceEqual(XzMagicBytes))
                throw new LinuxBundleException(string.Format(R.Error_Gpu_LinuxBundleInvalidZip, SolidModulesArchivePath));
        }
    }

    private static void VerifyZipMemberMagicAndSha256(
        ZipArchiveEntry entry,
        string memberName,
        string expectedSha256,
        ReadOnlySpan<byte> expectedMagic,
        ref long remainingBudget,
        CancellationToken cancellationToken)
    {
        try
        {
            using var stream = entry.Open();
            using var hasher = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            byte[] buffer = new byte[81920];
            byte[] header = new byte[expectedMagic.Length];
            int headerBytes = 0;
            int read;
            while ((read = stream.Read(buffer, 0, buffer.Length)) > 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (read > remainingBudget)
                    throw new InvalidDataException("Archive member exceeds uncompressed size budget.");
                remainingBudget -= read;
                if (headerBytes < header.Length)
                {
                    int take = Math.Min(header.Length - headerBytes, read);
                    Buffer.BlockCopy(buffer, 0, header, headerBytes, take);
                    headerBytes += take;
                }
                hasher.AppendData(buffer, 0, read);
            }

            if (headerBytes < header.Length || !header.AsSpan().SequenceEqual(expectedMagic))
                throw new LinuxBundleException(string.Format(R.Error_Gpu_LinuxBundleInvalidZip, memberName));

            string actualHash = Convert.ToHexStringLower(hasher.GetHashAndReset());
            if (!string.Equals(actualHash, expectedSha256, StringComparison.Ordinal))
                throw new LinuxBundleException(string.Format(R.Error_Gpu_LinuxBundleChecksumMismatch, memberName));
        }
        catch (LinuxBundleException) { throw; }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex) when (ex is InvalidDataException or IOException)
        {
            throw new LinuxBundleException(string.Format(R.Error_Gpu_LinuxBundleInvalidZip, ex.Message), ex);
        }
    }

    private static void VerifyZipMemberElfAndSha256(
        ZipArchiveEntry entry,
        string memberName,
        string expectedSha256,
        ushort expectedMachine,
        ReadOnlySpan<ushort> allowedTypes,
        ref long remainingBudget,
        CancellationToken cancellationToken)
    {
        try
        {
            using var stream = entry.Open();
            using var hasher = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            byte[] buffer = new byte[81920];
            byte[] header = new byte[64];
            int headerBytes = 0;
            int read;
            while ((read = stream.Read(buffer, 0, buffer.Length)) > 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (read > remainingBudget)
                    throw new InvalidDataException("Archive member exceeds uncompressed size budget.");
                remainingBudget -= read;
                if (headerBytes < 64)
                {
                    int take = Math.Min(64 - headerBytes, read);
                    Buffer.BlockCopy(buffer, 0, header, headerBytes, take);
                    headerBytes += take;
                }
                hasher.AppendData(buffer, 0, read);
            }

            if (headerBytes < 64 || !IsValidElf64Header(header, expectedMachine, allowedTypes))
                throw new LinuxBundleException(string.Format(R.Error_Gpu_LinuxBundleBadElf, memberName));

            string actualHash = Convert.ToHexStringLower(hasher.GetHashAndReset());
            if (!string.Equals(actualHash, expectedSha256, StringComparison.Ordinal))
                throw new LinuxBundleException(string.Format(R.Error_Gpu_LinuxBundleChecksumMismatch, memberName));
        }
        catch (LinuxBundleException) { throw; }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex) when (ex is InvalidDataException or IOException)
        {
            throw new LinuxBundleException(string.Format(R.Error_Gpu_LinuxBundleInvalidZip, ex.Message), ex);
        }
    }

    private static T ReadJsonEntry<T>(ZipArchiveEntry entry, System.Text.Json.Serialization.Metadata.JsonTypeInfo<T> typeInfo, string memberName)
    {
        try
        {
            if (entry.Length < 0 || entry.Length > MaxJsonEntryBytes)
                throw new InvalidDataException("JSON member exceeds 4 MiB limit.");
            using var stream = entry.Open();
            byte[] bytes = ReadStreamBounded(stream, MaxJsonEntryBytes);
            return JsonSerializer.Deserialize(bytes, typeInfo)
                ?? throw new LinuxBundleException(string.Format(R.Error_Gpu_LinuxBundleBadJson, memberName));
        }
        catch (LinuxBundleException) { throw; }
        catch (Exception ex) when (ex is JsonException or InvalidDataException or IOException)
        {
            throw new LinuxBundleException(string.Format(R.Error_Gpu_LinuxBundleBadJson, memberName), ex);
        }
    }

    private static byte[] ReadStreamBounded(Stream stream, int maxBytes)
    {
        using var ms = new MemoryStream();
        byte[] buffer = new byte[16384];
        int read;
        while ((read = stream.Read(buffer, 0, buffer.Length)) > 0)
        {
            if (read > maxBytes - ms.Length)
                throw new InvalidDataException("Stream exceeds maximum allowed size.");
            ms.Write(buffer, 0, read);
        }
        return ms.ToArray();
    }

    private static async Task<byte[]> ReadStreamBoundedAsync(Stream stream, int maxBytes, CancellationToken cancellationToken)
    {
        using var ms = new MemoryStream();
        byte[] buffer = new byte[16384];
        int read;
        while ((read = await stream.ReadAsync(buffer, cancellationToken).ConfigureAwait(false)) > 0)
        {
            if (read > maxBytes - ms.Length)
                throw new InvalidDataException("Response exceeds maximum allowed size.");
            ms.Write(buffer, 0, read);
        }
        return ms.ToArray();
    }

    private static bool KernelListsEqual(IReadOnlyList<LinuxBundleKernelEntry> a, IReadOnlyList<LinuxBundleKernelEntry> b)
    {
        if (a.Count != b.Count) return false;
        for (int i = 0; i < a.Count; i++)
        {
            var left = a[i];
            var right = b[i];
            if (!string.Equals(left.Release, right.Release, StringComparison.Ordinal)
                || !string.Equals(left.Arch, right.Arch, StringComparison.Ordinal)
                || !string.Equals(left.Name, right.Name, StringComparison.Ordinal)
                || !string.Equals(left.Vermagic, right.Vermagic, StringComparison.Ordinal)
                || !string.Equals(left.Sha256, right.Sha256, StringComparison.Ordinal)
                || !string.Equals(left.SrcVersion, right.SrcVersion, StringComparison.Ordinal))
                return false;

            var leftTargets = left.Targets ?? [];
            var rightTargets = right.Targets ?? [];
            if (!leftTargets.SequenceEqual(rightTargets, StringComparer.Ordinal)) return false;
        }
        return true;
    }

    private static bool IsAllowedBundleEntryPath(string fullName)
    {
        if (!IsSafeArchiveEntryPath(fullName)) return false;
        // 宿主合成时拥有 drivers/ 与 device.json 所有权，不允许预打包覆盖。
        if (fullName.StartsWith("drivers/", StringComparison.OrdinalIgnoreCase)
            || string.Equals(fullName, "device.json", StringComparison.OrdinalIgnoreCase))
            return false;
        if (fullName.EndsWith('/'))
        {
            return fullName is "guest/" or "kernel/" or "lib/" or "prebuilt/"
                || fullName.StartsWith("guest/", StringComparison.Ordinal)
                || fullName.StartsWith("kernel/", StringComparison.Ordinal)
                || fullName.StartsWith("lib/", StringComparison.Ordinal)
                || fullName.StartsWith("prebuilt/", StringComparison.Ordinal);
        }
        bool isRootEntry = !fullName.Contains('/');
        return fullName is "manifest.json" or "setup"
            || (isRootEntry && (fullName.StartsWith("LICENSE", StringComparison.OrdinalIgnoreCase)
                || fullName.StartsWith("NOTICE", StringComparison.OrdinalIgnoreCase)
                || fullName.StartsWith("THIRD", StringComparison.OrdinalIgnoreCase)
                || fullName.StartsWith("README", StringComparison.OrdinalIgnoreCase)))
            || fullName.StartsWith("guest/", StringComparison.Ordinal)
            || fullName.StartsWith("kernel/", StringComparison.Ordinal)
            || fullName.StartsWith("lib/", StringComparison.Ordinal)
            || fullName.StartsWith("prebuilt/", StringComparison.Ordinal);
    }

    private static bool IsSafeArchiveEntryPath(string fullName)
    {
        if (string.IsNullOrEmpty(fullName) || fullName.StartsWith('/') || fullName.Contains('\\') || fullName.Contains(':') || fullName.Contains('\0'))
            return false;
        foreach (string part in fullName.Split('/'))
        {
            if (part is "." or "..") return false;
        }
        return true;
    }

    internal static (string AssetName, string Sha256)? FindArchBundleInSha256Sums(string text, string expectedArch)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        string archPrefix = $"linuxpv-bundle-{expectedArch}-";
        foreach (string rawLine in text.Split('\n'))
        {
            string line = rawLine.Trim();
            if (line.Length == 0) continue;
            var match = Sha256LineRegex.Match(line);
            if (!match.Success) continue;
            string listedName = match.Groups[2].Value.Trim();
            if (listedName.StartsWith(archPrefix, StringComparison.Ordinal)
                && listedName.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)
                && SafeAssetNameRegex.IsMatch(listedName))
            {
                return (listedName, match.Groups[1].Value.ToLowerInvariant());
            }
        }
        return null;
    }

    private static void EnsureHttpSuccess(HttpResponseMessage response)
    {
        if (!response.IsSuccessStatusCode)
        {
            string reason = string.IsNullOrWhiteSpace(response.ReasonPhrase)
                ? $"HTTP {(int)response.StatusCode}"
                : $"HTTP {(int)response.StatusCode} ({response.ReasonPhrase})";
            throw new HttpRequestException(reason, null, response.StatusCode);
        }
    }

    private static async Task<string> ComputeFileSha256Async(string path, CancellationToken cancellationToken)
    {
        await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, useAsync: true);
        byte[] hash = await SHA256.HashDataAsync(stream, cancellationToken).ConfigureAwait(false);
        return Convert.ToHexStringLower(hash);
    }

    private static string GetDefaultCacheDirectory() => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "ExHyperV",
        "linux-gpupv-bundles");

    private static HttpRequestMessage CreateDownloadRequest(string url)
    {
        var req = new HttpRequestMessage(HttpMethod.Get, url);
        req.Headers.UserAgent.ParseAdd("ExHyperV/2.0");
        return req;
    }

    private static HttpClient CreateHttpClient()
    {
        var handler = new SocketsHttpHandler { PooledConnectionLifetime = TimeSpan.FromMinutes(2) };
        return new HttpClient(handler, disposeHandler: true) { Timeout = TimeSpan.FromMinutes(15) };
    }
}
