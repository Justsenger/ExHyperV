using System.Collections.Concurrent;
using System.Text;
using ExHyperV.Mcp.Api;
using ExHyperV.Mcp.Hosting;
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
    private readonly SemaphoreSlim disposeGate = new(1, 1);
    private bool cleaned;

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
        await disposeGate.WaitAsync();
        try
        {
            if (cleaned) return;
            await cleanup(this);
            cleaned = true;
        }
        finally
        {
            disposeGate.Release();
        }
    }
}

public sealed class TempIsoDeliveries
{
    public const int MaxDeliveries = 32;
    public const int MaxFileCount = 4096;
    public const int MaxDirectoryDepth = 32;
    public const long MaxTotalBytes = 2L * 1024 * 1024 * 1024; // 2 GiB safety limit
    public const long MaxDiskBudgetBytes = 4L * 1024 * 1024 * 1024; // 4 GiB active + in-flight safety limit
    private const string OutcomeMarker = ".outcome-unknown";

    private sealed class DiskBudgetReservation
    {
        public long Bytes;
    }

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
    private int inFlightDeliveries;
    private long inFlightBytes;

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
                return ExtractVmGenerationAndRunning(reply.Data.VirtualMachines[0]);
            },
            allowedSourceRoots,
            ct => query.QueryAsync(new VmQueryRequest([VmStorageFields.DriveType, VmStorageFields.Path]), ct))
    { }

    internal static (int Generation, bool IsRunning) ExtractVmGenerationAndRunning(VmQueryRow vm)
    {
        var genCell = vm.Get(VmIdentityFields.Generation);
        int gen = genCell is { HasValue: true } ? genCell.Value : 2;
        var stateCell = vm.Get(VmIdentityFields.State);
        VmState? state = stateCell is { HasValue: true } ? stateCell.Value : null;
        bool running = state is not (null or VmState.PoweredOff or VmState.Saved or VmState.FastSaved);
        return (gen, running);
    }

    internal TempIsoDeliveries(
        ApiObjects objects,
        string isoRootDirectory,
        Action<string, string, string> buildIso,
        Func<Guid, Task<ApiResponse<List<VmStorageAttachment>>>> getStorage,
        Func<Guid, VmStorageAttachment, string, Task<ApiResponse>> modifyDvd,
        Func<Guid, VmStorageAddRequest, Task<ApiResponse<VmStorageSlot>>> addDrive,
        Func<Guid, VmStorageAttachment, Task<ApiResponse>> removeDrive,
        Func<Guid, CancellationToken, Task<(int Generation, bool IsRunning)>> getVmInfo,
        IReadOnlyList<string>? allowedSourceRoots = null,
        Func<CancellationToken, Task<ApiResponse<VmQueryResult>>>? getHostStorage = null)
    {
        this.objects = objects;
        this.isoRootDirectory = Path.GetFullPath(isoRootDirectory);
        this.allowedSourceRoots = NormalizeAllowedRoots(allowedSourceRoots);
        this.buildIso = buildIso;
        this.getStorage = getStorage;
        this.modifyDvd = modifyDvd;
        this.addDrive = addDrive;
        this.removeDrive = removeDrive;
        this.getVmInfo = getVmInfo;
        LocalFilePaths.EnsurePrivateDirectory(this.isoRootDirectory);
        CleanupOrphanTempFiles(this.isoRootDirectory, getHostStorage);
    }

    private static string[]? NormalizeAllowedRoots(IReadOnlyList<string>? roots)
    {
        if (roots is null || roots.Count == 0) return null;
        var list = roots
            .Where(r => !string.IsNullOrWhiteSpace(r))
            .Select(r => Path.TrimEndingDirectorySeparator(Path.GetFullPath(r.Trim())))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        return list.Length == 0 ? null : list;
    }

    private static void CleanupOrphanTempFiles(string directory, Func<CancellationToken, Task<ApiResponse<VmQueryResult>>>? getHostStorage)
    {
        try
        {
            if (!Directory.Exists(directory) || IsReparsePoint(directory)) return;
            foreach (string stageDir in Directory.EnumerateDirectories(directory, "stage-*"))
            {
                if (IsReparsePoint(stageDir)) continue;
                if (DateTime.UtcNow - Directory.GetCreationTimeUtc(stageDir) > TimeSpan.FromMinutes(10))
                    TryDeleteDirectory(stageDir);
            }
            var mountedPaths = new Lazy<HashSet<string>?>(() => ReadMountedIsoPaths(getHostStorage));
            foreach (string isoFile in Directory.EnumerateFiles(directory, "deliver-*.iso"))
            {
                if (IsReparsePoint(isoFile) || HasOutcomeMarker(isoFile)) continue;
                string pidFile = isoFile + ".pid";
                if (File.Exists(pidFile))
                {
                    if (IsReparsePoint(pidFile)) continue;
                    if (IsProcessSignatureAlive(File.ReadAllText(pidFile).Trim())) continue;
                }
                else if (DateTime.UtcNow - File.GetCreationTimeUtc(isoFile) < TimeSpan.FromMinutes(10))
                {
                    continue;
                }
                if (mountedPaths.Value is not { } verifiedPaths || verifiedPaths.Contains(isoFile)) continue;
                // Recheck the marker after the inventory read, which can take time.
                if (!HasOutcomeMarker(isoFile)) DeleteDeliveryFiles(isoFile);
            }
            foreach (string pidFile in Directory.EnumerateFiles(directory, "deliver-*.iso.pid"))
            {
                string isoFile = pidFile[..^4];
                if (IsReparsePoint(pidFile) || Path.Exists(isoFile) || HasOutcomeMarker(isoFile)) continue;
                if (!IsProcessSignatureAlive(File.ReadAllText(pidFile).Trim()))
                    TryDeleteFile(pidFile);
            }
        }
        catch { }
    }

    private static HashSet<string>? ReadMountedIsoPaths(Func<CancellationToken, Task<ApiResponse<VmQueryResult>>>? getHostStorage)
    {
        if (getHostStorage == null) return null;
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var response = getHostStorage(timeout.Token).WaitAsync(timeout.Token).GetAwaiter().GetResult();
        if (!response.HasData) return null;

        var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var vm in response.Data.VirtualMachines)
        {
            var storage = vm.GetCollection(VmQueryCollection.Storage);
            if (storage.State != VmQueryValueState.Available) return null;
            foreach (var drive in storage.Rows)
            {
                var type = drive.Get(VmStorageFields.DriveType);
                if (!type.HasValue || string.IsNullOrEmpty(type.Value)) return null;
                if (!string.Equals(type.Value, "DvdDrive", StringComparison.OrdinalIgnoreCase)) continue;
                var path = drive.Get(VmStorageFields.Path);
                if (!path.HasValue || path.Value == null) return null;
                if (path.Value.Length != 0)
                {
                    if (!Path.IsPathFullyQualified(path.Value)) return null;
                    paths.Add(Path.GetFullPath(path.Value));
                }
            }
        }
        return paths;
    }

    private static bool HasOutcomeMarker(string isoPath)
    {
        try
        {
            // Even an unreadable or partially written marker calls for reconciliation.
            _ = File.GetAttributes(isoPath + OutcomeMarker);
            return true;
        }
        catch (FileNotFoundException) { return false; }
        catch (DirectoryNotFoundException) { return false; }
    }

    private static void MarkUnconfirmed(string isoPath, Guid vmId)
    {
        if (HasOutcomeMarker(isoPath)) return;
        using var marker = new FileStream(isoPath + OutcomeMarker, FileMode.CreateNew, FileAccess.Write, FileShare.Read);
        marker.Write(Encoding.UTF8.GetBytes(vmId.ToString("D")));
        marker.Flush(flushToDisk: true);
    }

    private static void DeleteDeliveryFiles(string isoPath)
    {
        File.Delete(isoPath);
        File.Delete(isoPath + ".pid");
        File.Delete(isoPath + OutcomeMarker);
    }

    internal static bool IsProcessSignatureAlive(string content) => ProcessSignature.IsAlive(content);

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

        string cleanLabel = string.IsNullOrWhiteSpace(volumeLabel) ? "EXHYPERV_AI" : volumeLabel.Trim();
        if (cleanLabel.Length > 32 || !cleanLabel.All(static c => char.IsAsciiLetterOrDigit(c) || c is '_' or '-'))
            throw new ArgumentException(L.Get("Iso_InvalidVolumeLabel"));

        LocalFilePaths.EnsurePrivateDirectory(isoRootDirectory);

        var reservation = new DiskBudgetReservation();
        bool slotReserved = false;
        lock (gate)
        {
            objects.RequireCapacity();
            if (objects.CountOf<ManagedTempIsoDelivery>() + inFlightDeliveries >= MaxDeliveries)
                throw new InvalidOperationException(L.Format("Iso_MaxDeliveries", MaxDeliveries));
            long activeBytes = objects.ValuesOf<ManagedTempIsoDelivery>().Sum(d => d.TotalBytes);
            if (activeBytes + inFlightBytes >= MaxDiskBudgetBytes)
                throw new InvalidOperationException(L.Get("Iso_DiskBudgetExceeded"));
            inFlightDeliveries++;
            slotReserved = true;
        }

        try
        {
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
                        string full = LocalFilePaths.ValidateIsoSource(rawPath.Trim(), allowedSourceRoots);

                        if (File.Exists(full))
                        {
                            var info = new FileInfo(full);
                            if ((info.Attributes & FileAttributes.ReparsePoint) != 0)
                                throw new ArgumentException(L.Format("Iso_ReparseFileUnsupported", full));
                            if (count + 1 > MaxFileCount)
                                throw new ArgumentException(L.Format("Iso_MaxFilesExceeded", MaxFileCount));
                            if (bytes + info.Length > MaxTotalBytes)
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
                            CopyFileBounded(full, destPath, ref bytes, reservation, cancellationToken);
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
                            CopyDirectoryBounded(dirInfo, Path.Combine(stagingDir, targetDirName), ref count, ref bytes, reservation, 0, cancellationToken);
                        }
                        else
                        {
                            throw new FileNotFoundException(L.Format("Iso_SourceNotFound", full), full);
                        }
                    }

                    if (count == 0)
                        throw new ArgumentException(L.Get("Iso_NoFilesFound"));

                    string pidPath = isoPath + ".pid";
                    string tempPidPath = $"{pidPath}.{Guid.NewGuid():N}.tmp";
                    try
                    {
                        File.WriteAllText(tempPidPath, ProcessSignature.Current);
                        File.Move(tempPidPath, pidPath, overwrite: true);
                    }
                    finally
                    {
                        TryDeleteFile(tempPidPath);
                    }
                    buildIso(stagingDir, isoPath, cleanLabel);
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
            bool lockAcquired = false;
            bool preserveIso = false;
            try
            {
                await vmLock.WaitAsync(cancellationToken);
                lockAcquired = true;

                var itemsReply = await getStorage(vmId);
                if (!itemsReply.Success)
                    throw new CoreOperationException(ToFailureResponse(itemsReply, L.Get("Iso_StorageReadFailed")));
                if (itemsReply.Data is null)
                    throw new InvalidOperationException(L.Get("Iso_StorageReadFailed"));

                var emptyDvd = itemsReply.Data.FirstOrDefault(item =>
                    string.Equals(item.DriveType, "DvdDrive", StringComparison.OrdinalIgnoreCase) &&
                    string.Equals(item.DiskType, "Empty", StringComparison.OrdinalIgnoreCase));

                if (emptyDvd is not null)
                {
                    MarkUnconfirmed(isoPath, vmId);
                    preserveIso = true;
                    var mountReply = await modifyDvd(vmId, emptyDvd, isoPath);
                    if (!mountReply.Success)
                    {
                        preserveIso = mountReply.ErrorKind is ApiErrorKind.OutcomeUnknown or ApiErrorKind.CleanupRequired;
                        throw new CoreOperationException(NormalizeFailure(mountReply, L.Get("Iso_MountExistingDvdFailed")));
                    }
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
                    MarkUnconfirmed(isoPath, vmId);
                    preserveIso = true;
                    var addReply = await addDrive(vmId, request);
                    if (!addReply.Success)
                    {
                        preserveIso = addReply.ErrorKind is ApiErrorKind.OutcomeUnknown or ApiErrorKind.CleanupRequired;
                        throw new CoreOperationException(ToFailureResponse(addReply, L.Get("Iso_AddDvdFailed")));
                    }
                    addedDrive = true;
                    controllerType = addReply.Data?.ControllerType ?? slot.ControllerType;
                    controllerNumber = addReply.Data?.ControllerNumber ?? slot.ControllerNumber;
                    controllerLocation = addReply.Data?.Location ?? slot.Location;
                }
                TryDeleteFile(isoPath + OutcomeMarker);
            }
            catch
            {
                if (!preserveIso)
                {
                    try { DeleteDeliveryFiles(isoPath); } catch { }
                }
                throw;
            }
            finally
            {
                if (lockAcquired)
                    vmLock.Release();
            }

            var delivery = new ManagedTempIsoDelivery(
                vmId, isoPath, cleanLabel,
                controllerType, controllerNumber, controllerLocation,
                addedDrive, fileCount, totalBytes,
                CleanupDeliveryAsync);

            try
            {
                lock (gate)
                {
                    if (objects.IsStopping)
                        throw new InvalidOperationException(L.Get("Exec_Stopping"));
                    Guid id = objects.Add(delivery);
                    delivery.DeliveryId = id;
                    inFlightDeliveries--;
                    inFlightBytes -= reservation.Bytes;
                    reservation.Bytes = 0;
                    slotReserved = false;
                }
            }
            catch
            {
                try { await delivery.DisposeAsync(); } catch { }
                throw;
            }

            return delivery.Snapshot();
        }
        finally
        {
            if (slotReserved)
            {
                lock (gate)
                {
                    inFlightDeliveries--;
                    inFlightBytes -= reservation.Bytes;
                    reservation.Bytes = 0;
                }
            }
        }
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
        var vmLock = vmMountLocks.GetOrAdd(delivery.VmId, _ => new SemaphoreSlim(1, 1));
        await vmLock.WaitAsync();
        try
        {
            MarkUnconfirmed(delivery.IsoPath, delivery.VmId);
            var itemsReply = await getStorage(delivery.VmId);
            if (!itemsReply.Success)
                throw new CoreOperationException(ToFailureResponse(itemsReply, L.Get("Iso_StorageReadFailed")));
            if (itemsReply.Data is null)
                throw new InvalidOperationException(L.Get("Iso_StorageReadFailed"));

            var match = itemsReply.Data.FirstOrDefault(item =>
                string.Equals(item.DriveType, "DvdDrive", StringComparison.OrdinalIgnoreCase) &&
                string.Equals(item.PathOrDiskNumber, delivery.IsoPath, StringComparison.OrdinalIgnoreCase));
            if (match is not null)
            {
                var removeReply = delivery.AddedDrive ? await removeDrive(delivery.VmId, match) : null;
                if (removeReply is { Success: false, ErrorKind: ApiErrorKind.OutcomeUnknown })
                    throw new CoreOperationException(removeReply);
                if (removeReply is not { Success: true })
                {
                    var ejectReply = await modifyDvd(delivery.VmId, match, string.Empty);
                    if (!ejectReply.Success)
                        throw new CoreOperationException(ejectReply);
                }
            }

            DeleteDeliveryFiles(delivery.IsoPath);
        }
        finally
        {
            vmLock.Release();
        }
    }

    private void ReserveDiskBudget(long deltaBytes, DiskBudgetReservation reservation)
    {
        if (deltaBytes <= 0) return;
        lock (gate)
        {
            long activeBytes = objects.ValuesOf<ManagedTempIsoDelivery>().Sum(d => d.TotalBytes);
            if (activeBytes + inFlightBytes + deltaBytes > MaxDiskBudgetBytes)
                throw new InvalidOperationException(L.Get("Iso_DiskBudgetExceeded"));
            inFlightBytes += deltaBytes;
            reservation.Bytes += deltaBytes;
        }
    }

    private void CopyFileBounded(
        string sourcePath,
        string destinationPath,
        ref long totalBytes,
        DiskBudgetReservation reservation,
        CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if ((File.GetAttributes(sourcePath) & FileAttributes.ReparsePoint) != 0)
            throw new ArgumentException(L.Format("Iso_ReparseFileUnsupported", sourcePath));

        using var input = new FileStream(sourcePath, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, FileOptions.SequentialScan);
        using var output = new FileStream(destinationPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920);
        byte[] buffer = new byte[81920];
        int read;
        while ((read = input.Read(buffer, 0, buffer.Length)) > 0)
        {
            ct.ThrowIfCancellationRequested();
            if (totalBytes + read > MaxTotalBytes)
                throw new ArgumentException(L.Get("Iso_TotalSizeExceeded"));
            ReserveDiskBudget(read, reservation);
            totalBytes += read;
            output.Write(buffer, 0, read);
        }
    }

    private void CopyDirectoryBounded(
        DirectoryInfo source,
        string destination,
        ref int fileCount,
        ref long totalBytes,
        DiskBudgetReservation reservation,
        int depth,
        CancellationToken ct)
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
            if (totalBytes + file.Length > MaxTotalBytes)
                throw new ArgumentException(L.Get("Iso_TotalSizeExceeded"));
            CopyFileBounded(file.FullName, Path.Combine(destination, file.Name), ref totalBytes, reservation, ct);
            fileCount++;
        }
        foreach (var sub in source.GetDirectories())
        {
            ct.ThrowIfCancellationRequested();
            if ((sub.Attributes & FileAttributes.ReparsePoint) != 0) continue;
            CopyDirectoryBounded(sub, Path.Combine(destination, sub.Name), ref fileCount, ref totalBytes, reservation, depth + 1, ct);
        }
    }

    private static ApiResponse ToFailureResponse<T>(ApiResponse<T> reply, string fallbackError)
    {
        var failure = ApiResponse.FromFailure(reply);
        return string.IsNullOrWhiteSpace(failure.Error) ? failure.WithError(fallbackError) : failure;
    }

    private static ApiResponse NormalizeFailure(ApiResponse reply, string fallbackError)
        => string.IsNullOrWhiteSpace(reply.Error) ? reply.WithError(fallbackError) : reply;

    private static bool IsReparsePoint(string path)
    {
        try { return (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0; }
        catch { return false; }
    }

    private static void TryDeleteFile(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); } catch { }
    }

    private static void TryDeleteDirectory(string path)
    {
        try { if (Directory.Exists(path) && !IsReparsePoint(path)) Directory.Delete(path, recursive: true); } catch { }
    }
}
