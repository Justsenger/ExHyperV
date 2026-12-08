using ExHyperV.Models;
using ExHyperV.Tools;

namespace ExHyperV.Services;

internal static class GpuDiskRecovery
{
    private static ApiResponse<bool> Fail(ApiResponse result) => ApiResponse<bool>.Fail(result.Error, result.Code, result.ErrorSource, result.Exception, result.ErrorKind);
    private static ApiResponse Failure<T>(ApiResponse<T> result) => ApiResponse.Fail(result.Error, result.Code, result.ErrorSource, result.Exception, result.ErrorKind);
    private static ApiResponse Conflict(string text) => ApiResponse.Fail(text, kind: ApiErrorKind.Conflict);

    internal static void DiskState(Guid vmId, HostDiskSnapshot original)
    {
        GpuRecoveryJournal.Current?.SetScope(action => HostDiskService.WithDiskLockAsync(original.Number, action));
        GpuRecoveryJournal.Current?.Register("DiskState", original.UniqueId + "/" + original.SerialNumber,
            new Dictionary<string, string> { ["DiskNumber"] = original.Number.ToString(), ["IsOffline"] = original.IsOffline.ToString(), ["IsReadOnly"] = original.IsReadOnly.ToString() },
            async () =>
            {
                var read = await HostDiskService.ReadDiskSnapshotAsync(original.Number);
                if (!read.HasData) return Fail(Failure(read));
                if (!original.SameDevice(read.Data)) return Fail(Conflict(SR.Gpu_OriginalDiskIdentityChanged));
                return ApiResponse<bool>.Ok(read.Data.IsOffline == original.IsOffline && read.Data.IsReadOnly == original.IsReadOnly);
            }, async () =>
            {
                var off = await EnsureOffAsync(vmId);
                return off.Success ? await HostDiskService.RestoreDiskCoreAsync(original) : off;
            });
    }

    internal static void Attachment(Guid vmId, HostDiskSnapshot disk, VmStorageSlot slot, string controllerId)
    {
        async Task<ApiResponse<bool>> Inspect()
        {
            var current = await HostDiskService.ReadDiskSnapshotAsync(disk.Number);
            if (!current.HasData) return Fail(Failure(current));
            if (!disk.SameDevice(current.Data)) return Fail(Conflict(SR.Gpu_PhysicalDiskIdentityChangedNotReattached));
            var storage = await VmStorageService.GetVmStorageItemsAsync(vmId);
            if (!storage.HasData) return Fail(Failure(storage));
            var occupying = storage.Data.Where(i => i.ControllerType == slot.ControllerType && i.ControllerNumber == slot.ControllerNumber && i.ControllerLocation == slot.Location).ToArray();
            if (occupying.Length == 0)
            {
                if (storage.Data.Any(i => i.DiskType == "Physical" && i.DiskNumber == disk.Number))
                    return Fail(Conflict(SR.Gpu_PhysicalDiskAttachedElsewhere));
                return ApiResponse<bool>.Ok(false);
            }
            if (occupying.Length == 1 && occupying[0].DiskType == "Physical" && occupying[0].DiskNumber == disk.Number
                && string.Equals(occupying[0].Selection?.Controller.InstanceId, controllerId, StringComparison.OrdinalIgnoreCase))
                return ApiResponse<bool>.Ok(true);
            return Fail(Conflict(SR.Gpu_OriginalControllerOrSlotChanged));
        }
        GpuRecoveryJournal.Current?.Register("PhysicalAttachment", disk.UniqueId + "/" + disk.SerialNumber,
            new Dictionary<string, string> { ["VmId"] = vmId.ToString("D"), ["ControllerId"] = controllerId,
                ["ControllerType"] = slot.ControllerType, ["ControllerNumber"] = slot.ControllerNumber.ToString(), ["Location"] = slot.Location.ToString() },
            Inspect, async () =>
            {
                var off = await EnsureOffAsync(vmId);
                if (!off.Success) return off;
                var check = await Inspect();
                if (!check.HasData) return Failure(check);
                if (check.Data) return ApiResponse.Ok();
                var add = await VmStorageService.AddDriveUnderLockAsync(vmId, new()
                {
                    ControllerType = slot.ControllerType, ControllerNumber = slot.ControllerNumber, Location = slot.Location,
                    ExpectedControllerId = controllerId, DriveType = "HardDisk", IsPhysical = true, PathOrNumber = disk.Number.ToString(),
                    PhysicalDisk = new() { Number = disk.Number, UniqueId = disk.UniqueId, SerialNumber = disk.SerialNumber, SizeBytes = disk.SizeBytes }
                });
                return add.Success ? ApiResponse.Ok() : Failure(add);
            });
    }

    internal static async Task<GpuRecoveryWork?> DriveLetterAsync(Guid vmId, int diskNumber, int partitionNumber, char letter, string? imagePath)
    {
        var journal = GpuRecoveryJournal.Current;
        if (journal is null) return null;
        var disk = await HostDiskService.GetDiskReferenceAsync(diskNumber);
        if (!disk.HasData) throw new CoreOperationException(Failure(disk));
        var partition = await HostDiskService.GetPartitionReferenceCoreAsync(disk.Data, partitionNumber);
        if (!partition.HasData) throw new CoreOperationException(Failure(partition));
        string accessPath = $"{char.ToUpperInvariant(letter)}:\\";
        string? imageIdentity = imagePath is null ? null : HostDiskResource.Image(imagePath);
        async Task<ApiResponse<bool>> Inspect()
        {
            if (imagePath != null)
            {
                if (HostDiskResource.Image(imagePath) != imageIdentity) return Fail(Conflict(SR.Gpu_TemporaryDriveImageReplaced));
                var image = await HostDiskService.ReadImageAsync(imagePath);
                if (!image.Success) return Fail(Failure(image));
                if (!image.HasData || !image.Data.Attached) return ApiResponse<bool>.Ok(true);
                if (image.Data.Number != diskNumber) return Fail(Conflict(SR.Gpu_MountedImageIdentityChanged));
            }
            var now = await HostDiskService.GetPartitionReferenceCoreAsync(disk.Data, partitionNumber);
            if (!now.HasData) return Fail(Failure(now));
            if (!partition.Data.Matches(now.Data)) return Fail(Conflict(SR.Gpu_TemporaryDrivePartitionIdentityChanged));
            var paths = await WmiApi.QueryFirstCimAsync($"SELECT ObjectId, AccessPaths FROM MSFT_Partition WHERE DiskNumber = {diskNumber} AND PartitionNumber = {partitionNumber}",
                row => (Id: row["ObjectId"]?.ToString(), Paths: row["AccessPaths"] as string[] ?? []));
            if (!paths.HasData) return Fail(Failure(paths));
            if (!string.Equals(paths.Data.Id, partition.Data.ObjectId, StringComparison.OrdinalIgnoreCase)) return Fail(Conflict(SR.Gpu_PartitionIdentityChanged));
            return ApiResponse<bool>.Ok(!paths.Data.Paths.Contains(accessPath, StringComparer.OrdinalIgnoreCase));
        }
        var before = await Inspect();
        if (!before.HasData) throw new CoreOperationException(Failure(before));
        if (!before.Data) throw new CoreOperationException(Conflict(SR.Gpu_TemporaryDriveLetterAlreadyExists));
        return journal.Register("DriveLetter", partition.Data.ObjectId, new Dictionary<string, string> { ["AccessPath"] = accessPath, ["OriginallyPresent"] = "False" }, Inspect,
            async () =>
            {
                var off = await EnsureOffAsync(vmId);
                if (!off.Success) return off;
                var check = await Inspect();
                if (!check.HasData) return Failure(check);
                return check.Data ? ApiResponse.Ok() : await HostDiskService.ModifyPartitionAccessPathAsync(partition.Data, letter, false);
            });
    }

    internal static async Task<Action<HostDiskMountResult>> ImageAsync(Guid vmId, string path)
    {
        var journal = GpuRecoveryJournal.Current;
        if (journal is null) return _ => { };
        string identity = HostDiskResource.Image(path);
        journal.SetScope(action => HostDiskService.WithImageLockAsync(path, async () =>
        {
            if (HostDiskResource.Image(path) != identity) return Conflict(SR.Gpu_OriginalImageReplaced);
            var now = await HostDiskService.ReadImageAsync(path);
            if (!now.Success) return Failure(now);
            return now.HasData && now.Data.Attached && now.Data.Number is int number
                ? await HostDiskService.WithDiskLockAsync(number, action) : await action();
        }));
        var original = await HostDiskService.ReadImageAsync(path);
        if (!original.Success) throw new CoreOperationException(Failure(original));
        if (original.HasData && original.Data.Attached) return _ => { };

        Task<ApiResponse<HostDiskService.ImageState>> ReadVerifiedImageAsync() => HostDiskResource.Image(path) == identity
            ? HostDiskService.ReadImageAsync(path)
            : Task.FromResult(ApiResponse<HostDiskService.ImageState>.Fail(SR.Gpu_ImageFileIdentityChanged, kind: ApiErrorKind.Conflict));
        return RegisterImageMount(journal, path, identity, ReadVerifiedImageAsync, () => EnsureOffAsync(vmId),
            number => HostDiskService.DismountVhdxCoreAsync(path, number));
    }

    internal static Action<HostDiskMountResult> RegisterImageMount(GpuRecoveryJournal journal, string path, string identity,
        Func<Task<ApiResponse<HostDiskService.ImageState>>> readImage, Func<Task<ApiResponse>> ensureOff,
        Func<int, Task<ApiResponse>> dismount)
    {
        HostDiskMountResult? mounted = null;
        async Task<ApiResponse<bool>> Inspect()
        {
            var now = await readImage();
            if (!now.Success) return Fail(Failure(now));
            if (!now.HasData || !now.Data.Attached) return ApiResponse<bool>.Ok(true);
            if (mounted is not { CreatedByCall: true, IsMounted: true })
                return Fail(Conflict(SR.Gpu_MountUnconfirmedCannotClaim));
            if (!mounted.DiskNumber.HasValue || !now.Data.Number.HasValue)
                return Fail(Conflict(SR.Gpu_MountedDiskIdentityMissing));
            if (now.Data.Number != mounted.DiskNumber)
                return Fail(Conflict(SR.Gpu_MountedImageIdentityChanged));
            return ApiResponse<bool>.Ok(false);
        }
        journal.Register("ImageMount", identity, new Dictionary<string, string> { ["ImagePath"] = path, ["OriginallyMounted"] = "False" }, Inspect,
            async () =>
            {
                var off = await ensureOff();
                if (!off.Success) return off;
                var check = await Inspect();
                if (!check.HasData) return Failure(check);
                if (check.Data) return ApiResponse.Ok();
                return await dismount(mounted!.DiskNumber!.Value);
            });
        return result => mounted = result;
    }

    internal static GpuRecoveryWork? OfflineHive(
        string mountKey,
        string hivePath,
        GpuRecoveryJournal? explicitJournal = null)
    {
        var journal = explicitJournal ?? GpuRecoveryJournal.Current;
        if (journal is null) return null;

        Task<ApiResponse<bool>> Inspect()
        {
            using var existing = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(mountKey, writable: false);
            return Task.FromResult(ApiResponse<bool>.Ok(existing is null));
        }

        return journal.Register(
            "OfflineRegistryHive",
            mountKey,
            new Dictionary<string, string>
            {
                ["MountKey"] = $"HKLM\\{mountKey}",
                ["HivePath"] = hivePath
            },
            Inspect,
            async () =>
            {
                var check = await Inspect();
                if (!check.HasData) return Failure(check);
                if (check.Data) return ApiResponse.Ok();

                ApiResponse unload = default!;
                TemporaryPrivileges.Run(["SeBackupPrivilege", "SeRestorePrivilege"], () =>
                {
                    GC.Collect();
                    GC.WaitForPendingFinalizers();
                    unload = Win32Api.UnloadHive(mountKey);
                    return 0;
                });
                return unload.Success ? ApiResponse.Ok() : unload;
            });
    }

    private static async Task<ApiResponse> EnsureOffAsync(Guid vmId)
    {
        var state = await VmConfigurationState.ReadAsync(vmId);
        if (!state.HasData) return Failure(state);
        return state.Data.IsPoweredOff ? ApiResponse.Ok() : ApiResponse.Fail(SR.Gpu_VmMustBeOffForDiskRestore, kind: ApiErrorKind.InvalidState);
    }
}
