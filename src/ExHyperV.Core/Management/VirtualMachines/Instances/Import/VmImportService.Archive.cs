using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using ZipArchive = ExHyperV.Tools.CoreZipArchive;
using ZipArchiveEntry = ExHyperV.Tools.CoreZipArchive.CoreZipEntry;
using System.Security.Cryptography;
using ExHyperV.Models;
using ExHyperV.Tools;

namespace ExHyperV.Services;

public static partial class VmImportService
{
    private static async Task<IReadOnlyList<SourceLayout>> PrepareZipLayoutsAsync(
        FileStream archiveSource,
        VmImportBatchSession batch,
        CancellationToken cancellationToken)
    {
        var context = batch.ArchiveContext ?? throw new InvalidOperationException(SR.VmImport_ZipReadOptionsMissing);
        using var archive = new ZipArchive(archiveSource, context.Password, context, leaveOpen: true);
        var entries = ValidateArchiveEntries(archive);
        string temp = Path.Combine(context.TemporaryDirectory, "ExHyperV-Import-" + Guid.NewGuid().ToString("N"));
        // 在首次写文件前记录所有者，预览失败时仍能返回清理与重试入口。
        batch.TemporaryRoot = temp;
        CreateOwnedImportDirectory(temp, batch.OwnedCreatedPaths, batch.OwnedPathIdentities);
        if (!batch.OwnedPathIdentities.ContainsKey(temp))
            throw new IOException(SR.VmImport_ZipStagingCommitFailed);
        IReadOnlyDictionary<string, long> entryIndex = entries
            .Where(entry => !string.IsNullOrEmpty(entry.Name))
            .ToDictionary(
                entry => NormalizeEntryName(entry.FullName),
                entry => entry.Length,
                StringComparer.OrdinalIgnoreCase);
        var candidates = entries.Where(e =>
                e.FullName.EndsWith(".vmcx", StringComparison.OrdinalIgnoreCase)
                && IsMainConfigurationEntry(e.FullName))
            .OrderBy(e => e.FullName, StringComparer.OrdinalIgnoreCase)
            .ToArray();
        if (candidates.Length == 0)
            throw new InvalidDataException(SR.VmImport_ZipConfigFileNotFound);

        // 预览只读取 Virtual Machines 目录下的 .vmcx；Snapshots 中的配置属于快照，
        // 不应被当成另一台待导入虚拟机。VMRS/VMGS 是 Hyper-V 实体化时使用的状态文件，
        // 与卡片字段无关；尤其保存态 VMRS 可能很大，不应为预览提前解压。
        foreach (var entry in candidates)
        {
            cancellationToken.ThrowIfCancellationRequested();
            await ExtractEntryAsync(entry, temp, batch.OwnedCreatedPaths, batch.OwnedPathIdentities, cancellationToken);
        }

        var layouts = new List<SourceLayout>(candidates.Length);
        foreach (ZipArchiveEntry candidate in candidates)
        {
            string mainEntry = NormalizeEntryName(candidate.FullName);
            string marker = "/Virtual Machines/";
            int markerIndex = ("/" + mainEntry).LastIndexOf(marker, StringComparison.OrdinalIgnoreCase);
            string rootPrefix = markerIndex <= 0 ? string.Empty : mainEntry[..markerIndex];
            string mainLocal = SafeDestination(temp, mainEntry);
            string sourceRoot = string.IsNullOrEmpty(rootPrefix) ? temp : SafeDestination(temp, rootPrefix);
            layouts.Add(new SourceLayout(
                sourceRoot,
                mainLocal,
                sourceRoot,
                temp,
                rootPrefix,
                mainEntry,
                entryIndex));
        }

        return layouts;
    }

    private static FileStream OpenImportReadGuard(string path)
    {
        VmPurgeFileSafety.EnsureNoReparseAncestors(path);
        var handle = OpenImportHandleNoReparse(path, directory: false, asyncSequential: true);
        try
        {
            if (!GetImportFileInformationByHandle(handle, out var info))
                throw new Win32Exception(Marshal.GetLastWin32Error());
            if ((info.FileAttributes & ((uint)FileAttributes.ReparsePoint | (uint)FileAttributes.Directory)) != 0)
                throw new IOException(SR.Vm_ConfigCleanupReparsePointSkipped(path));
            VmPurgeFileSafety.EnsureNoReparse(path);
            return new FileStream(handle, FileAccess.Read, 81920, isAsync: true);
        }
        catch { handle.Dispose(); throw; }
    }

    private static async Task<string> HashZipSourceAsync(FileStream source, CancellationToken cancellationToken)
    {
        byte[] digest = await SHA256.HashDataAsync(source, cancellationToken);
        source.Position = 0;
        return Convert.ToHexString(digest);
    }

    private static async Task<FileStream> OpenVerifiedImportZipAsync(
        ImportArchiveContext? context, CancellationToken cancellationToken)
    {
        if (context?.PreviewSource is not { } expected) throw ZipSourceConflict();
        FileStream? source = null;
        try
        {
            source = OpenImportReadGuard(expected.Path);
            if (HostDiskResource.Image(source.SafeFileHandle) != expected.Identity
                || await HashZipSourceAsync(source, cancellationToken) != expected.Sha256)
                throw ZipSourceConflict();
            return source;
        }
        catch (Exception error)
        {
            source?.Dispose();
            if (error is IOException or Win32Exception) throw ZipSourceConflict(error);
            throw;
        }
    }

    private static void VerifyZipSourcePath(ImportArchiveContext context)
    {
        var expected = context.PreviewSource!.Value;
        try
        {
            using var current = OpenImportReadGuard(expected.Path);
            if (HostDiskResource.Image(current.SafeFileHandle) != expected.Identity) throw ZipSourceConflict();
        }
        catch (Exception error) when (error is IOException or Win32Exception)
        { throw ZipSourceConflict(error); }
    }

    private static CoreOperationException ZipSourceConflict(Exception? error = null)
        => new(ApiResponse.Fail(SR.VmImport_ZipSourceChanged, exception: error, kind: ApiErrorKind.Conflict));

    internal static async Task ExtractArchiveToTargetStagingAsync(
        VmImportSession session,
        FileStream archiveSource,
        IProgress<int>? progress,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(session.TargetConfigurationRoot)
            || string.IsNullOrWhiteSpace(session.TargetDiskRoot)
            || string.IsNullOrWhiteSpace(session.MainConfigurationEntry))
        {
            throw new InvalidOperationException(SR.VmImport_ZipTargetDirectoryNotReady);
        }

        string token = Guid.NewGuid().ToString("N");
        var (configStaging, diskStaging) = GetImportStagingRoots(
            session.TargetConfigurationRoot, session.TargetDiskRoot, token);

        foreach (string path in new[]
                 {
                     session.TargetConfigurationRoot,
                     session.TargetDiskRoot,
                     configStaging,
                     diskStaging
                 }.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            VmPurgeFileSafety.EnsureNoReparseAncestors(path);
            EnsureTargetAbsent(path);
        }

        session.ConfigurationStagingRoot = configStaging;
        session.DiskStagingRoot = diskStaging;
        var context = session.ArchiveContext!;
        using var archive = new ZipArchive(archiveSource, context.Password, context, leaveOpen: true);
        var entries = ValidateArchiveEntries(archive)
            .Where(entry => !string.IsNullOrEmpty(entry.Name))
            .Where(entry => IsArchiveEntryForSession(session, NormalizeEntryName(entry.FullName)))
            .ToList();
        if (!entries.Any(entry => string.Equals(
                NormalizeEntryName(entry.FullName),
                session.MainConfigurationEntry,
                StringComparison.OrdinalIgnoreCase)))
        {
            throw new InvalidDataException(SR.VmImport_ZipPrimaryConfigNotFound);
        }

        EnsureZipTargetSpace(session, entries, configStaging, diskStaging);
        context.CheckRemaining(entries.Sum(entry => entry.Length));
        CreateOwnedImportDirectory(configStaging, session.OwnedCreatedPaths, session.OwnedPathIdentities);
        if (!string.Equals(configStaging, diskStaging, StringComparison.OrdinalIgnoreCase))
            CreateOwnedImportDirectory(diskStaging, session.OwnedCreatedPaths, session.OwnedPathIdentities);
        if (!session.OwnedPathIdentities.ContainsKey(configStaging) || !session.OwnedPathIdentities.ContainsKey(diskStaging))
            throw new IOException(SR.VmImport_ZipStagingCommitFailed);

        long total = entries.Sum(entry => entry.Length);
        long done = 0;
        int lastReportedProgress = -1;
        byte[] buffer = new byte[1024 * 1024];
        var extracted = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (ZipArchiveEntry entry in entries)
        {
            cancellationToken.ThrowIfCancellationRequested();
            string entryName = NormalizeEntryName(entry.FullName);
            string relative = GetSessionArchiveRelativePath(session, entryName);
            bool isDisk = IsVirtualDiskEntry(relative);
            if (isDisk)
                relative = TrimVirtualHardDiskDirectory(relative);
            string target = SafeDestination(isDisk ? diskStaging : configStaging, relative);
            await using var output = CreateOwnedImportFile(target, buffer.Length, session.OwnedCreatedPaths,
                session.OwnedPathIdentities, isDisk ? diskStaging : configStaging);
            await CopyArchiveEntryWithValidationAsync(
                entry,
                output,
                buffer,
                bytesCopied =>
                {
                    done += bytesCopied;
                    int currentProgress = 2 + (int)Math.Min(
                        78,
                        total == 0 ? 78 : done * 78 / total);
                    if (currentProgress != lastReportedProgress)
                    {
                        lastReportedProgress = currentProgress;
                        progress?.Report(currentProgress);
                    }
                },
                cancellationToken);

            extracted[entryName] = target;
        }

        progress?.Report(80);
        session.ExtractedArchivePaths = extracted;
        session.SourceRoot = configStaging;
        session.MainConfigurationPath = extracted[session.MainConfigurationEntry];
        session.SnapshotFolder = configStaging;
    }

    internal static void CommitZipStaging(VmImportSession session)
    {
        string configStaging = session.ConfigurationStagingRoot
            ?? throw new InvalidOperationException(SR.VmImport_ZipConfigStagingNotFound);
        string diskStaging = session.DiskStagingRoot
            ?? throw new InvalidOperationException(SR.VmImport_ZipDiskStagingNotFound);

        var moves = new[]
            {
                (Staging: configStaging, Target: session.TargetConfigurationRoot),
                (Staging: diskStaging, Target: session.TargetDiskRoot)
            }
            .DistinctBy(item => item.Staging, StringComparer.OrdinalIgnoreCase)
            .Where(item => !new[] { configStaging, diskStaging }.Any(parent =>
                !string.Equals(item.Staging, parent, StringComparison.OrdinalIgnoreCase) && IsWithin(item.Staging, parent)))
            .ToArray();

        foreach (var move in moves)
        {
            var owned = session.OwnedPathIdentities;
            var stagingPaths = owned.Where(pair => IsSameOrWithin(pair.Key, move.Staging)).ToArray();
            if (!owned.TryGetValue(move.Staging, out var directory) || !directory.Directory)
                throw new IOException(SR.VmImport_ZipStagingCommitFailed);
            var stagedFiles = VmPurgeFileSafety.EnumerateFilesNoReparse(move.Staging);
            if (stagedFiles.Count != stagingPaths.Count(pair => !pair.Value.Directory)
                || stagedFiles.Any(path => !owned.TryGetValue(path, out var file) || file.Directory
                    || HostDiskResource.Image(path) != file.Identity))
                throw new IOException(SR.VmImport_ZipStagingCommitFailed);
            foreach (var (path, entry) in stagingPaths)
                if (entry.Directory) VerifyOwnedImportDirectory(path, owned);
            VmPurgeFileSafety.EnsureNoReparseAncestors(move.Target);
            EnsureTargetAbsent(move.Target);
            try { OwnedFileOperations.MoveDirectory(move.Staging, directory.Identity, move.Target); }
            catch (Win32Exception error) when (error.NativeErrorCode is 80 or 183 || !IsImportPathMissing(move.Target))
            {
                throw ImportTargetConflict(move.Target);
            }
            catch (IOException) when (!IsImportPathMissing(move.Target))
            {
                throw ImportTargetConflict(move.Target);
            }
            foreach (var pair in stagingPaths)
            {
                string relative = Path.GetRelativePath(move.Staging, pair.Key);
                string committedPath = relative == "." ? move.Target : Path.Combine(move.Target, relative);
                owned.Remove(pair.Key);
                owned[committedPath] = pair.Value;
                session.OwnedCreatedPaths.Remove(pair.Key);
                session.OwnedCreatedPaths.Add(committedPath);
            }
            VmPurgeFileSafety.EnsureNoReparse(move.Target);
        }

        var committed = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var pair in session.ExtractedArchivePaths
                     ?? new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase))
        {
            committed[pair.Key] = MovePathRoot(
                pair.Value,
                configStaging,
                session.TargetConfigurationRoot,
                diskStaging,
                session.TargetDiskRoot);
        }

        session.ExtractedArchivePaths = committed;
        session.SourceRoot = session.TargetConfigurationRoot;
        session.MainConfigurationPath = committed[session.MainConfigurationEntry!];
        session.SnapshotFolder = session.TargetConfigurationRoot;
        session.ConfigurationStagingRoot = null;
        session.DiskStagingRoot = null;
    }

    private static bool IsArchiveEntryForSession(VmImportSession session, string entryName)
    {
        string prefix = NormalizeEntryName(session.ZipRootPrefix ?? string.Empty).TrimEnd('/');
        return prefix.Length == 0
               || entryName.StartsWith(prefix + "/", StringComparison.OrdinalIgnoreCase);
    }

    private static string GetSessionArchiveRelativePath(
        VmImportSession session,
        string entryName)
    {
        string normalized = NormalizeEntryName(entryName);
        string prefix = NormalizeEntryName(session.ZipRootPrefix ?? string.Empty).TrimEnd('/');
        if (prefix.Length == 0)
            return normalized;

        string expectedPrefix = prefix + "/";
        if (!normalized.StartsWith(expectedPrefix, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException(SR.VmImport_ZipEntryWrongVm(entryName));
        return normalized[expectedPrefix.Length..];
    }

    private static bool IsVirtualDiskEntry(string relativePath)
        => DiskExtensions.Contains(
            Path.GetExtension(relativePath),
            StringComparer.OrdinalIgnoreCase);

    private static void EnsureZipTargetSpace(
        VmImportSession session,
        IReadOnlyCollection<ZipArchiveEntry> entries,
        string configStaging,
        string diskStaging)
    {
        var requiredByStaging = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        foreach (ZipArchiveEntry entry in entries)
        {
            string relative = GetSessionArchiveRelativePath(
                session,
                NormalizeEntryName(entry.FullName));
            string staging = IsVirtualDiskEntry(relative) ? diskStaging : configStaging;
            requiredByStaging[staging] = requiredByStaging.GetValueOrDefault(staging) + entry.Length;
        }

        foreach (var group in requiredByStaging
                     .GroupBy(
                         pair => Path.GetPathRoot(Path.GetFullPath(pair.Key)) ?? string.Empty,
                         StringComparer.OrdinalIgnoreCase))
        {
            if (string.IsNullOrWhiteSpace(group.Key))
                continue;

            long required = group.Sum(pair => pair.Value);
            try
            {
                var drive = new DriveInfo(group.Key);
                if (drive.IsReady && drive.AvailableFreeSpace < required)
                {
                    throw new IOException(
                        SR.VmImport_InsufficientTargetDriveSpace(drive.Name,FormatBinaryBytes(required),FormatBinaryBytes(drive.AvailableFreeSpace)));
                }
            }
            catch (ArgumentException)
            {
                // UNC 和部分自定义文件系统不支持 DriveInfo；实际写入仍会返回准确错误。
            }
            catch (DriveNotFoundException)
            {
                // 同上，让后续目录创建提供具体错误。
            }
        }
    }

    private static string FormatBinaryBytes(long bytes)
    {
        if (bytes <= 0) return "0 B";
        string[] units = ["B", "KiB", "MiB", "GiB", "TiB"];
        double value = bytes;
        int unit = 0;
        while (value >= 1024d && unit < units.Length - 1) { value /= 1024d; unit++; }
        return unit == 0 ? $"{bytes} B" : $"{value:0.##} {units[unit]}";
    }

    private static string MovePathRoot(
        string path,
        string configStaging,
        string configTarget,
        string diskStaging,
        string diskTarget)
    {
        if (IsWithin(path, diskStaging))
            return Path.Combine(diskTarget, Path.GetRelativePath(diskStaging, path));
        if (IsWithin(path, configStaging))
            return Path.Combine(configTarget, Path.GetRelativePath(configStaging, path));
        throw new InvalidDataException(SR.VmImport_ExtractedFileOutsideStaging(path));
    }

    private static List<ZipArchiveEntry> ValidateArchiveEntries(ZipArchive archive)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var result = new List<ZipArchiveEntry>();
        foreach (var entry in archive.Entries)
        {
            string name = NormalizeEntryName(entry.FullName);
            if (Path.IsPathRooted(name) || name.Contains(':') || name.Split('/').Any(part => part == ".."))
                throw new InvalidDataException(SR.VmImport_ZipUnsafePath(entry.FullName));
            if (!seen.Add(name)) throw new InvalidDataException(SR.VmImport_ZipDuplicatePath(entry.FullName));
            result.Add(entry);
        }
        return result;
    }

    private static async Task ExtractEntryAsync(ZipArchiveEntry entry, string root,
        ICollection<string> paths, Dictionary<string, VmImportOwnedPath> owned, CancellationToken cancellationToken)
    {
        string destination = SafeDestination(root, NormalizeEntryName(entry.FullName));
        await using var target = CreateOwnedImportFile(destination, 81920, paths, owned, root);
        byte[] buffer = new byte[81920];
        await CopyArchiveEntryWithValidationAsync(
            entry,
            target,
            buffer,
            null,
            cancellationToken);
    }

    private static async Task CopyArchiveEntryWithValidationAsync(
        ZipArchiveEntry entry,
        Stream output,
        byte[] buffer,
        Action<int>? copied,
        CancellationToken cancellationToken)
    {
        await using Stream input = entry.Open();
        long actualLength = 0;
        int read;
        while ((read = await input.ReadAsync(buffer, cancellationToken)) > 0)
        {
            if (actualLength > entry.Length || read > entry.Length - actualLength)
                throw CreateZipEntryValidationException(entry);

            await output.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
            actualLength += read;
            copied?.Invoke(read);
        }

        // CoreZipArchive checks CRC (AE-1/plain) or AES authentication as the entry reaches EOF.
        if (actualLength != entry.Length)
            throw CreateZipEntryValidationException(entry);
    }

    private static InvalidDataException CreateZipEntryValidationException(ZipArchiveEntry entry)
        => new(SR.VmImport_ZipEntryVerifyFailed(entry.FullName));

    private static bool TryFindArchiveDiskEntry(
        VmImportSession session,
        string configuredPath,
        string? childEntryName,
        out string? entryName)
    {
        entryName = null;
        if (session.SourceKind != VmImportSourceKind.Zip) return false;

        IReadOnlyCollection<string> files = session.ArchiveEntries?.Keys as IReadOnlyCollection<string>
            ?? Array.Empty<string>();

        var exactCandidates = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (!string.IsNullOrWhiteSpace(session.TemporaryRoot)
            && Path.IsPathRooted(configuredPath)
            && IsWithin(configuredPath, session.TemporaryRoot))
            exactCandidates.Add(NormalizeEntryName(Path.GetRelativePath(session.TemporaryRoot, configuredPath)));
        if (!string.IsNullOrWhiteSpace(session.SourceRoot)
            && Path.IsPathRooted(configuredPath)
            && IsWithin(configuredPath, session.SourceRoot))
        {
            string relative = NormalizeEntryName(Path.GetRelativePath(session.SourceRoot, configuredPath));
            exactCandidates.Add(string.IsNullOrWhiteSpace(session.ZipRootPrefix)
                ? relative
                : NormalizeEntryName(session.ZipRootPrefix + "/" + relative));
        }
        if (!string.IsNullOrWhiteSpace(childEntryName) && !Path.IsPathRooted(configuredPath))
        {
            string? parentDirectory = Path.GetDirectoryName(
                childEntryName.Replace('/', Path.DirectorySeparatorChar));
            string combined = Path.GetFullPath(Path.Combine(
                Path.DirectorySeparatorChar.ToString(),
                parentDirectory ?? string.Empty,
                configuredPath));
            exactCandidates.Add(NormalizeEntryName(combined));
        }
        if (!Path.IsPathRooted(configuredPath))
        {
            string relative = NormalizeEntryName(configuredPath);
            exactCandidates.Add(relative);
            if (!string.IsNullOrWhiteSpace(session.ZipRootPrefix))
                exactCandidates.Add(NormalizeEntryName(session.ZipRootPrefix + "/" + relative));
        }

        string? exact = files.FirstOrDefault(path => exactCandidates.Contains(path));
        if (exact != null)
        {
            entryName = exact;
            return true;
        }

        string fileName = Path.GetFileName(configuredPath);
        IEnumerable<string> scopedFiles = files;
        if (!string.IsNullOrWhiteSpace(session.ZipRootPrefix))
        {
            string prefix = NormalizeEntryName(session.ZipRootPrefix).TrimEnd('/') + "/";
            string[] localMatches = files
                .Where(path => path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
                               && string.Equals(Path.GetFileName(path), fileName, StringComparison.OrdinalIgnoreCase))
                .ToArray();
            if (localMatches.Length > 0)
                scopedFiles = localMatches;
        }

        var matches = scopedFiles
            .Where(path => string.Equals(Path.GetFileName(path), fileName, StringComparison.OrdinalIgnoreCase))
            .ToList();
        if (matches.Count > 1)
            throw new InvalidDataException(SR.VmImport_AmbiguousZipDiskName(fileName));
        if (matches.Count == 0) return false;
        entryName = matches[0];
        return true;
    }

    private static bool IsMainConfigurationEntry(string entry)
    {
        string normalized = NormalizeEntryName(entry);
        string? directory = Path.GetDirectoryName(normalized.Replace('/', Path.DirectorySeparatorChar));
        return string.Equals(Path.GetFileName(directory), "Virtual Machines", StringComparison.OrdinalIgnoreCase);
    }

    private static string NormalizeEntryName(string path) => path.Replace('\\', '/').TrimStart('/');

    private static string SafeDestination(string root, string relative)
    {
        string fullRoot = Path.GetFullPath(root) + Path.DirectorySeparatorChar;
        string destination = Path.GetFullPath(Path.Combine(root, relative.Replace('/', Path.DirectorySeparatorChar)));
        if (!destination.StartsWith(fullRoot, StringComparison.OrdinalIgnoreCase)
            && !string.Equals(destination, fullRoot.TrimEnd(Path.DirectorySeparatorChar), StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException(SR.VmImport_ZipPathEscapesTempDirectory);
        return destination;
    }
}
