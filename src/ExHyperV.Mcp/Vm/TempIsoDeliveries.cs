using System.Collections.Concurrent;
using System.Diagnostics;
using ExHyperV.Mcp.Api;
using ExHyperV.Mcp.Localization;
using ExHyperV.Models;
using ExHyperV.Services;
using ExHyperV.Tools;

namespace ExHyperV.Mcp.Vm;

public sealed record TempIsoDeliverySnapshot(
    Guid DeliveryId,
    Guid VmId,
    string IsoPath,
    string VolumeLabel,
    string ControllerType,
    int ControllerNumber,
    int ControllerLocation,
    bool AddedDrive,
    int FileCount,
    long TotalBytes,
    DateTimeOffset CreatedAt);

public sealed class ManagedTempIsoDelivery : IAsyncDisposable
{
    private readonly Func<ManagedTempIsoDelivery, Task> cleanup;
    private int disposed;

    public Guid DeliveryId { get; internal set; }
    public Guid VmId { get; }
    public string IsoPath { get; }
    public string VolumeLabel { get; }
    public string ControllerType { get; }
    public int ControllerNumber { get; }
    public int ControllerLocation { get; }
    public bool AddedDrive { get; }
    public int FileCount { get; }
    public long TotalBytes { get; }
    public DateTimeOffset CreatedAt { get; } = DateTimeOffset.UtcNow;

    internal ManagedTempIsoDelivery(
        Guid vmId,
        string isoPath,
        string volumeLabel,
        string controllerType,
        int controllerNumber,
        int controllerLocation,
        bool addedDrive,
        int fileCount,
        long totalBytes,
        Func<ManagedTempIsoDelivery, Task> cleanup)
    {
        VmId = vmId;
        IsoPath = isoPath;
        VolumeLabel = volumeLabel;
        ControllerType = controllerType;
        ControllerNumber = controllerNumber;
        ControllerLocation = controllerLocation;
        AddedDrive = addedDrive;
        FileCount = fileCount;
        TotalBytes = totalBytes;
        this.cleanup = cleanup;
    }

    public TempIsoDeliverySnapshot Snapshot() => new(
        DeliveryId, VmId, IsoPath, VolumeLabel,
        ControllerType, ControllerNumber, ControllerLocation,
        AddedDrive, FileCount, TotalBytes, CreatedAt);

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref disposed, 1) != 0) return;
        await cleanup(this);
    }
}

public sealed class TempIsoDeliveries
{
    public const int MaxDeliveries = 32;
    public const int MaxFileCount = 4096;
    public const int MaxDirectoryDepth = 32;
    public const long MaxTotalBytes = 2L * 1024 * 1024 * 1024; // 2 GiB safety limit

    private readonly ApiObjects objects;
    private readonly string isoRootDirectory;
    private readonly string[]? allowedSourceRoots;
    private readonly Action<string, string, string> buildIso;
    private readonly Func<Guid, Task<ApiResponse<List<VmStorageAttachment>>>> getStorage;
    private readonly Func<Guid, VmStorageAttachment, string, Task<ApiResponse>> modifyDvd;
    private readonly Func<Guid, VmStorageAddRequest, Task<ApiResponse<VmStorageSlot>>> addDrive;
    private readonly Func<Guid, VmStorageAttachment, Task<ApiResponse>> removeDrive;
    private readonly Func<Guid, CancellationToken, Task<(int Generation, bool IsRunning)>> getVmInfo;
    private readonly ConcurrentDictionary<Guid, SemaphoreSlim> vmMountLocks = new();
    private readonly object gate = new();

    public TempIsoDeliveries(ApiObjects objects, VmQueryService query, IReadOnlyList<string>? allowedSourceRoots = null)
        : this(
            objects,
            DefaultIsoDirectory(),
            IsoBuilderService.BuildUdfIso,
            VmStorageService.GetVmStorageItemsAsync,
            VmStorageService.ModifyDvdDrivePathAsync,
            VmStorageService.AddDriveAsync,
            VmStorageService.RemoveDriveAsync,
            async (vmId, ct) =>
            {
                var reply = await query.QueryAsync(new VmQueryRequest([VmIdentityFields.Generation, VmIdentityFields.State], [vmId]), ct);
                if (!reply.HasData || reply.Data.VirtualMachines.Count == 0)
                    throw new InvalidOperationException(reply.Error ?? L.Get("Iso_VmNotFound"));
                var vm = reply.Data.VirtualMachines[0];
                int gen = vm.Get(VmIdentityFields.Generation)?.Value ?? 2;
                var state = vm.Get(VmIdentityFields.State)?.Value;
                bool running = state is not (null or VmState.PoweredOff or VmState.Saved or VmState.FastSaved);
                return (gen, running);
            },
            allowedSourceRoots)
    { }

    internal TempIsoDeliveries(
        ApiObjects objects,
        string isoRootDirectory,
        Action<string, string, string> buildIso,
        Func<Guid, Task<ApiResponse<List<VmStorageAttachment>>>> getStorage,
        Func<Guid, VmStorageAttachment, string, Task<ApiResponse>> modifyDvd,
        Func<Guid, VmStorageAddRequest, Task<ApiResponse<VmStorageSlot>>> addDrive,
        Func<Guid, VmStorageAttachment, Task<ApiResponse>> removeDrive,
        Func<Guid, CancellationToken, Task<(int Generation, bool IsRunning)>> getVmInfo,
        IReadOnlyList<string>? allowedSourceRoots = null)
    {
        this.objects = objects;
        this.isoRootDirectory = isoRootDirectory;
        this.allowedSourceRoots = NormalizeAllowedRoots(allowedSourceRoots);
        this.buildIso = buildIso;
        this.getStorage = getStorage;
        this.modifyDvd = modifyDvd;
        this.addDrive = addDrive;
        this.removeDrive = removeDrive;
        this.getVmInfo = getVmInfo;
        CleanupOrphanTempFiles(isoRootDirectory);
    }

    private static string[]? NormalizeAllowedRoots(IReadOnlyList<string>? roots)
    {
        if (roots is null || roots.Count == 0) return null;
        var list = roots
            .Where(r => !string.IsNullOrWhiteSpace(r))
            .Select(r => Path.TrimEndingDirectorySeparator(Path.GetFullPath(r.Trim())) + Path.DirectorySeparatorChar)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        return list.Length == 0 ? null : list;
    }

    private void ValidateSourcePathAllowed(string rawPath, string fullPath)
    {
        string trimmedRaw = rawPath.Trim();
        if (trimmedRaw.StartsWith(@"\\", StringComparison.Ordinal)
            || trimmedRaw.StartsWith("//", StringComparison.Ordinal)
            || fullPath.StartsWith(@"\\", StringComparison.Ordinal)
            || fullPath.Length < 3
            || !char.IsAsciiLetter(fullPath[0])
            || fullPath[1] != ':'
            || fullPath.IndexOf(':', 2) >= 0)
        {
            throw new UnauthorizedAccessException(L.Format("Iso_PathNotAllowed", rawPath));
        }

        string normalized = Path.TrimEndingDirectorySeparator(fullPath);

        if (allowedSourceRoots is null)
        {
            EnsureNoAncestorReparsePoint(normalized, stopAtRoot: null);
            return;
        }

        string? matchedRoot = MatchAllowedRoot(normalized);
        if (matchedRoot is null)
            throw new UnauthorizedAccessException(L.Format("Iso_PathNotAllowed", fullPath));

        // Reject directory junctions or symbolic links anywhere along the path inside the allowed root.
        EnsureNoAncestorReparsePoint(normalized, stopAtRoot: matchedRoot);

        string? resolvedTarget = ResolveFinalTargetPath(normalized);
        if (resolvedTarget is not null && MatchAllowedRoot(resolvedTarget) is null)
            throw new UnauthorizedAccessException(L.Format("Iso_PathNotAllowed", fullPath));
    }

    private string? MatchAllowedRoot(string normalizedPath)
    {
        if (allowedSourceRoots is null) return null;
        string withSep = Path.TrimEndingDirectorySeparator(Path.GetFullPath(normalizedPath)) + Path.DirectorySeparatorChar;
        foreach (string root in allowedSourceRoots)
        {
            if (withSep.StartsWith(root, StringComparison.OrdinalIgnoreCase))
                return Path.TrimEndingDirectorySeparator(root);
        }
        return null;
    }

    private static void EnsureNoAncestorReparsePoint(string fullPath, string? stopAtRoot)
    {
        string? driveRoot = Path.GetPathRoot(fullPath);
        string? cursor = File.Exists(fullPath) ? Path.GetDirectoryName(fullPath) : fullPath;
        while (!string.IsNullOrEmpty(cursor) && !string.Equals(cursor, driveRoot, StringComparison.OrdinalIgnoreCase))
        {
            if (Directory.Exists(cursor))
            {
                var attrs = File.GetAttributes(cursor);
                if ((attrs & FileAttributes.ReparsePoint) != 0)
                    throw new UnauthorizedAccessException(L.Format("Iso_ReparseDirUnsupported", cursor));
            }
            if (stopAtRoot is not null && string.Equals(Path.TrimEndingDirectorySeparator(cursor), stopAtRoot, StringComparison.OrdinalIgnoreCase))
                break;
            string? parent = Path.GetDirectoryName(cursor);
            if (string.Equals(parent, cursor, StringComparison.OrdinalIgnoreCase)) break;
            cursor = parent;
        }
    }

    private static string? ResolveFinalTargetPath(string fullPath)
    {
        try
        {
            FileSystemInfo? info = File.Exists(fullPath)
                ? new FileInfo(fullPath)
                : Directory.Exists(fullPath)
                    ? new DirectoryInfo(fullPath)
                    : null;
            return info?.ResolveLinkTarget(returnFinalTarget: true)?.FullName;
        }
        catch
        {
            return null;
        }
    }

    private static string CurrentProcessSignature()
    {
        try
        {
            using var current = Process.GetCurrentProcess();
            return $"{Environment.ProcessId}:{current.StartTime.ToUniversalTime().Ticks}";
        }
        catch
        {
            return Environment.ProcessId.ToString();
        }
    }

    private static void CleanupOrphanTempFiles(string directory)
    {
        try
        {
            if (!Directory.Exists(directory)) return;
            foreach (string stageDir in Directory.EnumerateDirectories(directory, "stage-*"))
            {
                if (DateTime.UtcNow - Directory.GetCreationTimeUtc(stageDir) > TimeSpan.FromMinutes(10))
                    TryDeleteDirectory(stageDir);
            }
            foreach (string isoFile in Directory.EnumerateFiles(directory, "deliver-*.iso"))
            {
                string pidFile = isoFile + ".pid";
                if (File.Exists(pidFile))
                {
                    if (IsProcessSignatureAlive(File.ReadAllText(pidFile).Trim())) continue;
                }
                else if (DateTime.UtcNow - File.GetCreationTimeUtc(isoFile) < TimeSpan.FromMinutes(10))
                {
                    continue;
                }
                TryDeleteFile(isoFile);
                TryDeleteFile(pidFile);
            }
        }
        catch { }
    }

    private static bool IsProcessSignatureAlive(string content)
    {
        if (string.IsNullOrWhiteSpace(content)) return false;
        string[] parts = content.Split(':', 2);
        if (!int.TryParse(parts[0], out int pid)) return false;
        try
        {
            using var proc = Process.GetProcessById(pid);
            if (proc.HasExited) return false;
            if (parts.Length == 2 && long.TryParse(parts[1], out long expectedTicks))
                return proc.StartTime.ToUniversalTime().Ticks == expectedTicks;
            return true;
        }
        catch { return false; }
    }

    private static string DefaultIsoDirectory()
    {
        string? custom = Environment.GetEnvironmentVariable("EXHYPERV_MCP_STATE_DIRECTORY");
        string root = !string.IsNullOrWhiteSpace(custom)
            ? custom
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ExHyperV", "Mcp");
        return Path.Combine(root, "temp-iso");
    }

    public async Task<TempIsoDeliverySnapshot> MountFilesAsync(
        Guid vmId,
        IReadOnlyList<string> sourcePaths,
        string volumeLabel,
        CancellationToken cancellationToken)
    {
        if (vmId == Guid.Empty) throw new ArgumentException(L.Get("Err_InvalidVmGuid"));
        if (sourcePaths is null || sourcePaths.Count == 0) throw new ArgumentException(L.Get("Iso_EmptyPaths"));
        if (sourcePaths.Count > 64) throw new ArgumentException(L.Get("Iso_MaxPaths64"));

        lock (gate)
        {
            objects.RequireCapacity();
            if (objects.CountOf<ManagedTempIsoDelivery>() >= MaxDeliveries)
                throw new InvalidOperationException(L.Format("Iso_MaxDeliveries", MaxDeliveries));
        }

        string cleanLabel = string.IsNullOrWhiteSpace(volumeLabel) ? "EXHYPERV_AI" : volumeLabel.Trim();
        if (cleanLabel.Length > 32 || !cleanLabel.All(static c => char.IsAsciiLetterOrDigit(c) || c is '_' or '-'))
            throw new ArgumentException(L.Get("Iso_InvalidVolumeLabel"));
        Directory.CreateDirectory(isoRootDirectory);
        string stagingDir = Path.Combine(isoRootDirectory, $"stage-{Guid.NewGuid():N}");
        string isoPath = Path.Combine(isoRootDirectory, $"deliver-{Guid.NewGuid():N}.iso");
        int fileCount = 0;
        long totalBytes = 0;

        try
        {
            (fileCount, totalBytes) = await Task.Run(() =>
            {
                int count = 0;
                long bytes = 0;
                Directory.CreateDirectory(stagingDir);
                var usedRootNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

                foreach (string rawPath in sourcePaths)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (string.IsNullOrWhiteSpace(rawPath))
                        throw new ArgumentException(L.Get("Iso_BlankPath"));
                    string full = Path.GetFullPath(rawPath.Trim());
                    ValidateSourcePathAllowed(rawPath, full);

                    if (File.Exists(full))
                    {
                        var info = new FileInfo(full);
                        if ((info.Attributes & FileAttributes.ReparsePoint) != 0)
                            throw new ArgumentException(L.Format("Iso_ReparseFileUnsupported", full));
                        if (count + 1 > MaxFileCount)
                            throw new ArgumentException(L.Format("Iso_MaxFilesExceeded", MaxFileCount));
                        bytes += info.Length;
                        if (bytes > MaxTotalBytes)
                            throw new ArgumentException(L.Get("Iso_TotalSizeExceeded"));

                        string destPath;
                        if (usedRootNames.Add(info.Name))
                        {
                            destPath = Path.Combine(stagingDir, info.Name);
                        }
                        else
                        {
                            int suffix = 2;
                            string subDir;
                            do { subDir = Path.Combine(stagingDir, $"dup-{suffix++}"); } while (File.Exists(Path.Combine(subDir, info.Name)));
                            Directory.CreateDirectory(subDir);
                            destPath = Path.Combine(subDir, info.Name);
                        }
                        File.Copy(full, destPath);
                        count++;
                    }
                    else if (Directory.Exists(full))
                    {
                        var dirInfo = new DirectoryInfo(full);
                        if ((dirInfo.Attributes & FileAttributes.ReparsePoint) != 0)
                            throw new ArgumentException(L.Format("Iso_ReparseDirUnsupported", full));
                        string targetDirName = dirInfo.Name;
                        if (!usedRootNames.Add(targetDirName))
                        {
                            int suffix = 2;
                            while (!usedRootNames.Add($"{dirInfo.Name}_{suffix}")) suffix++;
                            targetDirName = $"{dirInfo.Name}_{suffix}";
                        }
                        CopyDirectoryBounded(dirInfo, Path.Combine(stagingDir, targetDirName), ref count, ref bytes, 0, cancellationToken);
                    }
                    else
                    {
                        throw new FileNotFoundException(L.Format("Iso_SourceNotFound", full), full);
                    }
                }

                if (count == 0)
                    throw new ArgumentException(L.Get("Iso_NoFilesFound"));

                buildIso(stagingDir, isoPath, cleanLabel);
                try { File.WriteAllText(isoPath + ".pid", CurrentProcessSignature()); } catch { }
                return (count, bytes);
            }, cancellationToken);
        }
        catch
        {
            TryDeleteFile(isoPath);
            TryDeleteFile(isoPath + ".pid");
            throw;
        }
        finally
        {
            TryDeleteDirectory(stagingDir);
        }

        // Mount into an existing empty DVD drive if available, otherwise add a new DVD drive on the best free slot.
        // Serialize DVD mount operations per VM to avoid concurrent callers colliding on the same Empty drive.
        bool addedDrive = false;
        string controllerType;
        int controllerNumber;
        int controllerLocation;

        var vmLock = vmMountLocks.GetOrAdd(vmId, _ => new SemaphoreSlim(1, 1));
        await vmLock.WaitAsync(cancellationToken);
        try
        {
            var itemsReply = await getStorage(vmId);
            if (!itemsReply.HasData)
                throw new InvalidOperationException(itemsReply.Error ?? L.Get("Iso_StorageReadFailed"));

            var emptyDvd = itemsReply.Data.FirstOrDefault(item =>
                string.Equals(item.DriveType, "DvdDrive", StringComparison.OrdinalIgnoreCase) &&
                string.Equals(item.DiskType, "Empty", StringComparison.OrdinalIgnoreCase));

            if (emptyDvd is not null)
            {
                var mountReply = await modifyDvd(vmId, emptyDvd, isoPath);
                if (!mountReply.Success)
                    throw new InvalidOperationException(mountReply.Error ?? L.Get("Iso_MountExistingDvdFailed"));
                controllerType = emptyDvd.ControllerType;
                controllerNumber = emptyDvd.ControllerNumber;
                controllerLocation = emptyDvd.ControllerLocation;
            }
            else
            {
                var (generation, isRunning) = await getVmInfo(vmId, cancellationToken);
                var plan = VmStorageService.GetBestSlot(generation, isRunning, "DvdDrive", itemsReply.Data);
                if (plan.Slot is not { } slot)
                    throw new InvalidOperationException(plan.Error ?? L.Get("Iso_NoFreeDvdSlot"));

                var request = new VmStorageAddRequest
                {
                    ControllerType = slot.ControllerType,
                    ControllerNumber = slot.ControllerNumber,
                    Location = slot.Location,
                    DriveType = "DvdDrive",
                    PathOrNumber = isoPath,
                    IsPhysical = false,
                    IsNew = false
                };
                var addReply = await addDrive(vmId, request);
                if (!addReply.Success)
                    throw new InvalidOperationException(addReply.Error ?? L.Get("Iso_AddDvdFailed"));
                addedDrive = true;
                controllerType = addReply.Data?.ControllerType ?? slot.ControllerType;
                controllerNumber = addReply.Data?.ControllerNumber ?? slot.ControllerNumber;
                controllerLocation = addReply.Data?.Location ?? slot.Location;
            }
        }
        catch
        {
            TryDeleteFile(isoPath);
            TryDeleteFile(isoPath + ".pid");
            throw;
        }
        finally
        {
            vmLock.Release();
        }

        var delivery = new ManagedTempIsoDelivery(
            vmId, isoPath, cleanLabel,
            controllerType, controllerNumber, controllerLocation,
            addedDrive, fileCount, totalBytes,
            CleanupDeliveryAsync);

        Guid id;
        lock (gate)
        {
            id = objects.Add(delivery);
            delivery.DeliveryId = id;
        }
        return delivery.Snapshot();
    }

    public async Task<bool> EjectAsync(Guid deliveryId)
    {
        if (objects.Get(deliveryId) is not ManagedTempIsoDelivery)
            throw new ArgumentException(L.Get("Iso_InvalidDeliveryId"));
        await objects.ReleaseAsync(deliveryId);
        return true;
    }

    public TempIsoDeliverySnapshot[] List() =>
        objects.ValuesOf<ManagedTempIsoDelivery>().Select(d => d.Snapshot()).OrderBy(d => d.CreatedAt).ToArray();

    private async Task CleanupDeliveryAsync(ManagedTempIsoDelivery delivery)
    {
        try
        {
            var itemsReply = await getStorage(delivery.VmId);
            if (itemsReply.HasData)
            {
                var match = itemsReply.Data.FirstOrDefault(item =>
                    string.Equals(item.DriveType, "DvdDrive", StringComparison.OrdinalIgnoreCase) &&
                    string.Equals(item.PathOrDiskNumber, delivery.IsoPath, StringComparison.OrdinalIgnoreCase));

                if (match is not null)
                {
                    if (delivery.AddedDrive)
                    {
                        var removed = await removeDrive(delivery.VmId, match);
                        if (!removed.Success)
                            await modifyDvd(delivery.VmId, match, string.Empty);
                    }
                    else
                    {
                        await modifyDvd(delivery.VmId, match, string.Empty);
                    }
                }
            }
        }
        finally
        {
            TryDeleteFile(delivery.IsoPath);
            TryDeleteFile(delivery.IsoPath + ".pid");
        }
    }

    private static void CopyDirectoryBounded(DirectoryInfo source, string destination, ref int fileCount, ref long totalBytes, int depth, CancellationToken ct)
    {
        if (depth > MaxDirectoryDepth)
            throw new ArgumentException(L.Format("Iso_MaxDepthExceeded", MaxDirectoryDepth));
        Directory.CreateDirectory(destination);
        foreach (var file in source.GetFiles())
        {
            ct.ThrowIfCancellationRequested();
            if ((file.Attributes & FileAttributes.ReparsePoint) != 0) continue;
            if (fileCount + 1 > MaxFileCount)
                throw new ArgumentException(L.Format("Iso_MaxFilesExceeded", MaxFileCount));
            totalBytes += file.Length;
            if (totalBytes > MaxTotalBytes)
                throw new ArgumentException(L.Get("Iso_TotalSizeExceeded"));
            File.Copy(file.FullName, Path.Combine(destination, file.Name));
            fileCount++;
        }
        foreach (var sub in source.GetDirectories())
        {
            ct.ThrowIfCancellationRequested();
            if ((sub.Attributes & FileAttributes.ReparsePoint) != 0) continue;
            CopyDirectoryBounded(sub, Path.Combine(destination, sub.Name), ref fileCount, ref totalBytes, depth + 1, ct);
        }
    }

    private static void TryDeleteFile(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); } catch { }
    }

    private static void TryDeleteDirectory(string path)
    {
        try { if (Directory.Exists(path)) Directory.Delete(path, recursive: true); } catch { }
    }
}
