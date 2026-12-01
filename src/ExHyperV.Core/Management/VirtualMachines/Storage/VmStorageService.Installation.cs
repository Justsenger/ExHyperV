using ExHyperV.Models;
using ExHyperV.Tools;

namespace ExHyperV.Services;

internal sealed record InstallDvd(string Path, string FileId, string Device, string Selection, string EmptySelection)
{
    internal static InstallDvd Capture(VmStorageAttachment drive)
    {
        if (drive is not { DriveType: "DvdDrive", DiskType: "Virtual", Selection.IsValid: true, MediaFileToken: not null })
            throw new InvalidOperationException("Unverified installation DVD.");
        var s = drive.Selection;
        return new(drive.PathOrDiskNumber, drive.MediaFileToken, s.DeviceToken, s.Token,
            new VmStorageSelection(s.VmId, s.Controller, s.Slot, []).Token);
    }

    internal bool Matches(VmStorageAttachment drive) =>
        drive.DeviceToken == Device && drive.SelectionToken == Selection && drive.MediaFileToken == FileId &&
        drive.DriveType == "DvdDrive" && string.Equals(Path, drive.PathOrDiskNumber, StringComparison.OrdinalIgnoreCase);
}

public static partial class VmStorageService
{
    internal static Task<string> CleanupInstallDvdAsync(Guid vm, InstallDvd expected, bool removeSlot) =>
        HostResourceLock.RunAsync(StorageConfigurationLock, () => CleanupDvdAsync(expected, removeSlot,
            async () => Require(await GetVmStorageItemsAsync(vm)).SingleOrDefault(i => i.DeviceToken == expected.Device),
            async current =>
            {
                using var pin = HostDiskResource.PinImage(expected.Path);
                if (HostDiskResource.Image(pin) != expected.FileId) return Conflict("DVD file changed.");
                var selection = current.Selection!;
                if (selection.Media.Length != 1) return Conflict("DVD attachment changed.");
                var state = Require(await VmConfigurationState.ReadAsync(vm));
                var condition = GetMediaModificationCondition(current, state.State);
                if (!condition.CanModify) return condition.ToResponse();
                return await WmiApi.InvokeAsync(VmManagement, "RemoveResourceSettings",
                    p => p["ResourceSettings"] = new[] { selection.Media[0].ObjectPath });
            }, async current =>
            {
                var latest = Require(await VmConfigurationState.ReadAsync(vm));
                if (!GetRemovalCondition(current, latest.State).CanModify) return false;
                return (await RemoveSelectedDriveAsync(vm, current)).Success;
            }));

    internal static async Task<string> CleanupDvdAsync(InstallDvd expected, bool removeSlot,
        Func<Task<VmStorageAttachment?>> read, Func<VmStorageAttachment, Task<ApiResponse>> eject,
        Func<VmStorageAttachment, Task<bool>> remove)
    {
        var current = await read();
        if (current == null) return "Detached";
        bool Empty(VmStorageAttachment d) => d.DeviceToken == expected.Device && d.DriveType == "DvdDrive" &&
            d.DiskType == "Empty" && d.SelectionToken == expected.EmptySelection;
        if (!Empty(current))
        {
            if (!expected.Matches(current)) return "Conflict";
            var result = await eject(current);
            if (!result.Success) return result.ErrorKind == ApiErrorKind.Conflict ? "Conflict" : "Pending";
            current = await read();
            if (current == null) return "Detached";
            if (!Empty(current)) return "Conflict";
        }
        if (!removeSlot) return "Ejected";
        return await remove(current) ? "Detached" : "EmptySlot";
    }

    internal static Task<bool> DeleteInstallIsoAsync(string path, string id) => HostResourceLock.RunAsync(StorageConfigurationLock,
        async () =>
        {
            if ((await RegisteredMedia()).Any(r => string.Equals(r.Path, path, StringComparison.OrdinalIgnoreCase))) return false;
            try { OwnedFileOperations.MoveOrDelete(path, id, null); }
            catch (FileNotFoundException) { }
            catch (DirectoryNotFoundException) { }
            catch (System.ComponentModel.Win32Exception ex) when (ex.NativeErrorCode is 2 or 3) { }
            return true;
        });

    internal static Task<T> WithInstallTargetAsync<T>(InstallDiskReceipt target, Func<List<VmStorageAttachment>, Task<T>> action)
        => HostResourceLock.RunAsync([target.FileId, VmSettingsWriteLock.Resource(target.VmId), StorageConfigurationLock], async () =>
        {
            var vm = target.VmId;
            var state = Require(await VmConfigurationState.ReadAsync(vm));
            if (!state.IsPoweredOff || state.Generation != target.Generation ||
                Require(await VmCheckpointService.GetCheckpointNodesAsync(vm)).Any(n => !n.IsLogicalNode))
                throw new InvalidOperationException("VM state or snapshots changed.");
            var drives = Require(await GetVmStorageItemsAsync(vm));
            var disk = drives.Single(d => d.DriveType == "HardDisk");
            if (disk.DiskType != "Virtual" || disk.VhdType is not ("Fixed" or "Dynamic") ||
                disk.MediaFileToken != target.FileId || !string.Equals(target.Path, disk.PathOrDiskNumber, StringComparison.OrdinalIgnoreCase)
                || target != InstallDiskReceipt.TryCapture(vm, state.Generation, target.Path) ||
                (await InspectCurrent(vm, disk)).Kind != VmDiskAccessKind.Normal)
                throw new InvalidOperationException("Target disk changed.");
            using var pin = HostDiskResource.PinImage(target.Path);
            if (HostDiskResource.Image(pin) != target.FileId) throw new InvalidOperationException("Disk identity changed.");
            var layout = VirtualDiskPartitionProbe.Read(target.Path, disk.VirtualCapacityBytes ?? 0);
            if (layout.Mode != VmPartitionLayoutMode.Empty || layout.LastEnd != null)
                throw new InvalidOperationException("Target disk is initialized.");
            return await action(drives);
        });
}
