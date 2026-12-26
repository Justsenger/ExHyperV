using System.Globalization;
using System.Management;
using ExHyperV.Models;
using ExHyperV.Tools;

namespace ExHyperV.Services;

public static partial class VmStorageService
{
    internal static string? ValidateMove(VmConfigurationState vm, VmStorageAttachment drive,
        VmStorageSlot slot, IEnumerable<VmStorageAttachment> items)
    {
        if (!vm.IsPoweredOff) return SR.Storage_MoveSlotRequiresVmShutDown;
        if (vm.Generation is not (1 or 2)) return SR.Storage_VmGenerationUnconfirmed;
        if (drive.DiskType == "Physical" && drive.DriveType == "DvdDrive" && vm.Generation != 1)
            return SR.Storage_PhysicalOpticalGen1Only;
        if (drive.IsPassthroughStale) return SR.Storage_PassthroughReferenceInvalid;
        return GetAddSlotError(vm.Generation, false, new VmStorageAddRequest
        {
            ControllerType = slot.ControllerType, ControllerNumber = slot.ControllerNumber,
            Location = slot.Location, DriveType = drive.DriveType
        }, items.Where(item => item.SelectionToken != drive.SelectionToken));
    }

    /// <summary>在关机状态迁移同一驱动器，按需添加 SCSI 控制器，保留所选介质并核实新槽位。</summary>
    /// <param name="vmId">目标虚拟机的稳定 GUID。</param>
    /// <param name="drive">存储查询返回的挂接记录，使用原始选择令牌核验身份。</param>
    /// <param name="targetControllerType">目标控制器类型。</param>
    /// <param name="targetControllerNumber">目标控制器编号。</param>
    /// <param name="targetControllerLocation">目标控制器上的槽位。</param>
    /// <returns>槽位迁移及回读结果。</returns>
    public static Task<ApiResponse> ModifyDriveSlotAsync(Guid vmId, VmStorageAttachment drive, string targetControllerType,
        int targetControllerNumber, int targetControllerLocation)
        => WithMaintenance(vmId, drive, async t =>
        {
            var target = new VmStorageSlot(targetControllerType, targetControllerNumber, targetControllerLocation);
            var inventory = Require(await GetVmStorageItemsAsync(vmId));
            var state = Require(await VmConfigurationState.ReadAsync(vmId));
            string? error = ValidateMove(state, t.Drive, target, inventory);
            if (error != null) return Denied(error);
            if (AtSlot(t.Drive, target)) return ApiResponse.Ok();
            using var vm = WmiApi.GetVmComputerSystem(vmId);
            using var settings = vm == null ? null : WmiApi.GetVmSettings(vm);
            if (settings == null) return Conflict(SR.Storage_VmConfigurationChanged);
            var ownership = new VmStorageCreationOwnership();
            ApiResponse result;
            try { result = await MoveToController(); }
            catch (Exception ex) { result = Failure(ex); }
            if (result.Success || result.ErrorKind is ApiErrorKind.OutcomeUnknown or ApiErrorKind.CleanupRequired) return result;
            var rollback = await ownership.RollbackAsync(() => ReadCreatedStorageResourcesAsync(settings),
                path => WmiApi.InvokeAsync(VmManagement, "RemoveResourceSettings", p => p["ResourceSettings"] = new[] { path }),
                _ => throw new InvalidOperationException());
            return rollback.Success ? result : Partial(result.Error, rollback);

            async Task<ApiResponse> MoveToController()
            {
                int resourceType = target.ControllerType == "SCSI" ? 6 : 5;
                async Task<List<VmCreatedStorageResource>> Controllers() =>
                    Require(await ReadCreatedStorageResourcesAsync(settings)).Where(r => r.ResourceType == resourceType).ToList();
                var controllers = await Controllers();
                while (resourceType == 6 && target.ControllerNumber >= controllers.Count)
                {
                    using var cls = new ManagementClass(settings.Scope, new ManagementPath("Msvm_ResourceAllocationSettingData"), null);
                    using var ctrl = cls.CreateInstance();
                    ctrl["ResourceType"] = (ushort)6;
                    ctrl["ResourceSubType"] = "Microsoft:Hyper-V:Synthetic SCSI Controller";
                    ctrl["AutomaticAllocation"] = true;
                    string controllerXml = ctrl.GetText(TextFormat.CimDtd20);
                    var added = await WmiApi.InvokeCreationAsync(VmManagement, "AddResourceSettings", "Msvm_ResourceAllocationSettingData",
                        p => { p["AffectedConfiguration"] = settings.Path.Path; p["ResourceSettings"] = new[] { controllerXml }; });
                    var after = await ReadCreatedStorageResourcesAsync(settings);
                    var owned = ownership.RecordCreation(added, after.Data, 6);
                    if (ownership.IsUncertain) return ApiResponse.Fail(SR.Storage_NewControllerOwnershipPending, kind: ApiErrorKind.OutcomeUnknown);
                    if (!added.Response.Success) return added.Response;
                    var refreshed = Require(after).Where(r => r.ResourceType == 6).ToList();
                    if (owned == null || refreshed.Count != controllers.Count + 1)
                        return Conflict(SR.Storage_ControllerListChanged);
                    controllers = refreshed;
                }
                var controller = resourceType == 6 ? controllers.ElementAtOrDefault(target.ControllerNumber)
                    : controllers.SingleOrDefault(c => int.TryParse(c.InstanceId.Split('\\')[^1], out int n) && n == target.ControllerNumber);
                if (controller == null) return Conflict(SR.Storage_TargetControllerNotFound);
                var fresh = await GetVmStorageItemsAsync(vmId);
                var selected = Require(VmStorageRemoval.Select(vmId, t.Drive.SelectionToken, fresh));
                string? changed = ValidateMove(Require(await VmConfigurationState.ReadAsync(vmId)), selected, target, Require(fresh));
                if (changed != null) return Conflict(changed);
                if (selected is { DriveType: "HardDisk", DiskType: "Virtual" })
                    return await MoveVirtualDiskAsync(vmId, settings, selected, controller, target, ownership);
                using var slot = new ManagementObject(selected.Selection!.Slot.ObjectPath);
                slot.Get();
                slot["Parent"] = controller.Path;
                slot["AddressOnParent"] = target.Location.ToString(CultureInfo.InvariantCulture);
                string xml = slot.GetText(TextFormat.CimDtd20);
                var write = await WmiApi.InvokeAsync(VmManagement, "ModifyResourceSettings", p => p["ResourceSettings"] = new[] { xml });
                if (!write.Success) return StorageWriteResult(write);
                var readback = await GetVmStorageItemsAsync(vmId);
                bool confirmed = readback.HasData && readback.Data.Any(d => AtSlot(d, target)
                    && string.Equals(d.Selection?.Slot.InstanceId, selected.Selection.Slot.InstanceId, StringComparison.OrdinalIgnoreCase)
                    && string.Equals(d.Selection?.Controller.InstanceId, controller.InstanceId, StringComparison.OrdinalIgnoreCase)
                    && d.DriveType == selected.DriveType && d.DiskType == selected.DiskType
                    && string.Equals(d.PathOrDiskNumber, selected.PathOrDiskNumber, StringComparison.OrdinalIgnoreCase));
                return confirmed ? ApiResponse.Ok() : ApiResponse.Fail(SR.Storage_SlotMoveSubmittedVerify, kind: ApiErrorKind.CleanupRequired);
            }
        }, slotOnly: true);

    // Hyper-V accepts changes to AddressOnParent and Parent without moving the disk.
    // Keep the original slot until the same medium has been verified on the new one.
    private static async Task<ApiResponse> MoveVirtualDiskAsync(Guid vmId, ManagementObject settings,
        VmStorageAttachment disk, VmCreatedStorageResource controller, VmStorageSlot target,
        VmStorageCreationOwnership ownership)
    {
        using var diagnosticScope = DiagnosticScope.Begin(vmId);
        var source = disk.Selection!;
        if (source.Media.Length != 1 || source.Media[0].HostResources.Length != 1)
            return Conflict(SR.Storage_OriginalAttachmentChanged);
        var media = source.Media[0];
        using var slot = new ManagementObject(source.Slot.ObjectPath);
        using var medium = new ManagementObject(media.ObjectPath);
        slot.Get();
        medium.Get();
        string location = target.Location.ToString(CultureInfo.InvariantCulture);
        slot["InstanceID"] = "";
        slot["Parent"] = controller.Path;
        slot["AddressOnParent"] = location;
        medium["InstanceID"] = "";
        string originalXml = medium.GetText(TextFormat.CimDtd20);
        string slotXml = slot.GetText(TextFormat.CimDtd20);
        var added = await WmiApi.InvokeCreationAsync(VmManagement, "AddResourceSettings",
            "Msvm_ResourceAllocationSettingData", p => Configure(p, slotXml));
        var slots = await ReadCreatedStorageResourcesAsync(settings);
        var dest = ownership.RecordCreation(added, slots.Data, 17);
        if (ownership.IsUncertain) return Unconfirmed();
        if (!added.Response.Success) return StorageWriteResult(added.Response);
        if (dest == null || !VmStorageCreationOwnership.MatchesConfiguration(dest, dest with
            { Parent = controller.Path, AddressOnParent = location, ResourceSubType = source.Slot.ResourceSubType, HostResources = [] }))
            return Unconfirmed();

        medium["Parent"] = dest.Path;
        string targetXml = medium.GetText(TextFormat.CimDtd20);
        var before = Require(await GetVmStorageItemsAsync(vmId));
        if (!Require(await VmConfigurationState.ReadAsync(vmId)).IsPoweredOff ||
            !before.Any(d => d.SelectionToken == disk.SelectionToken) ||
            !before.Any(d => AtSlot(d, target) && d.Selection?.Slot.InstanceId == dest.InstanceId &&
                d.Selection.Media.Length == 0))
            return Conflict(SR.Storage_VmConfigurationChanged);

        // After detaching, never let generic rollback remove the only remaining attachment.
        try
        {
            var detach = await Remove(media.ObjectPath);
            if (!detach.Success) return detach;
            var attach = await AddMedium(targetXml);
            if (!attach.Success)
            {
                if (attach.ErrorKind is ApiErrorKind.OutcomeUnknown or ApiErrorKind.CleanupRequired)
                    return attach;
                var current = Require(await GetVmStorageItemsAsync(vmId));
                if (!current.Any(EmptySource) || current.Any(d =>
                    string.Equals(d.PathOrDiskNumber, disk.PathOrDiskNumber, StringComparison.OrdinalIgnoreCase)) ||
                    !Require(await VmConfigurationState.ReadAsync(vmId)).IsPoweredOff)
                    return Unconfirmed();
                var restore = await AddMedium(originalXml);
                if (!restore.Success || !Require(await GetVmStorageItemsAsync(vmId))
                    .Any(d => d.SelectionToken == disk.SelectionToken)) return Unconfirmed();
                return attach;
            }
            var moved = Require(await GetVmStorageItemsAsync(vmId));
            if (!moved.Any(EmptySource) || !moved.Any(MatchesTarget) ||
                !Require(await VmConfigurationState.ReadAsync(vmId)).IsPoweredOff) return Unconfirmed();
            var release = await Remove(source.Slot.ObjectPath);
            if (!release.Success) return Unconfirmed();
            var final = Require(await GetVmStorageItemsAsync(vmId));
            return final.Any(MatchesTarget) && !final.Any(d => d.ControllerType == disk.ControllerType &&
                d.ControllerNumber == disk.ControllerNumber && d.ControllerLocation == disk.ControllerLocation)
                ? ApiResponse.Ok() : Unconfirmed();
        }
        catch (Exception ex)
        {
            return ApiResponse.Fail(SR.Storage_SlotMoveSubmittedVerify, exception: ex, kind: ApiErrorKind.OutcomeUnknown);
        }

        bool EmptySource(VmStorageAttachment item) => item.Selection is { } selection &&
            source.Matches(selection, mediaRemoved: true);
        bool MatchesTarget(VmStorageAttachment item) => AtSlot(item, target) &&
            item.Selection is { } selection && selection.Slot.InstanceId == dest.InstanceId &&
            selection.Controller.InstanceId == controller.InstanceId && selection.Media.Length == 1 &&
            selection.Media[0].ResourceSubType == media.ResourceSubType &&
            selection.Media[0].HostResources.SequenceEqual(media.HostResources, StringComparer.OrdinalIgnoreCase);
        void Configure(ManagementBaseObject p, string xml)
        {
            p["AffectedConfiguration"] = settings.Path.Path;
            p["ResourceSettings"] = new[] { xml };
        }
        async Task<ApiResponse> AddMedium(string xml) => StorageWriteResult(await WmiApi.InvokeAsync(
            VmManagement, "AddResourceSettings", p => Configure(p, xml)));
        static async Task<ApiResponse> Remove(string path) => StorageWriteResult(await WmiApi.InvokeAsync(
            VmManagement, "RemoveResourceSettings", p => p["ResourceSettings"] = new[] { path }));
        static ApiResponse Unconfirmed() => ApiResponse.Fail(SR.Storage_SlotMoveSubmittedVerify, kind: ApiErrorKind.CleanupRequired);
    }

    private static bool AtSlot(VmStorageAttachment drive, VmStorageSlot slot) => drive.ControllerType == slot.ControllerType &&
        drive.ControllerNumber == slot.ControllerNumber && drive.ControllerLocation == slot.Location;

    /// <summary>结合宿主清单与已实现的 VM 挂接，返回带归属和排序的物理硬盘及光驱。</summary>
    /// <param name="vmId">目标虚拟机的稳定 GUID。</param>
    /// <returns>物理磁盘和光驱的可用性及已确认的归属。</returns>
    public static Task<ApiResponse<IReadOnlyList<VmPassthroughCandidate>>> GetPassthroughCandidatesAsync(Guid vmId)
        => InspectAsync<IReadOnlyList<VmPassthroughCandidate>>(async () =>
        {
            var currentTask = VmConfigurationState.ReadAsync(vmId);
            var disksTask = HostDiskService.GetHostDisksAsync();
            var opticalTask = HostDiskService.GetHostOpticalDrivesAsync();
            var ownersTask = WmiApi.QueryAsync(
                "SELECT VirtualSystemIdentifier FROM Msvm_VirtualSystemSettingData WHERE VirtualSystemType = 'Microsoft:Hyper-V:System:Realized'",
                obj => obj["VirtualSystemIdentifier"] as string ?? "");
            await Task.WhenAll(currentTask, disksTask, opticalTask, ownersTask);
            var current = Require(await currentTask);
            var disks = Require(await disksTask);
            var optical = Require(await opticalTask);
            var owners = Require(await ownersTask);
            var vmIds = owners
                .Select(raw => Guid.TryParse(raw, out var g) ? g : Guid.Empty)
                .Where(g => g != Guid.Empty)
                .Distinct()
                .ToArray();
            var inventories = await Task.WhenAll(vmIds.Select(async id =>
            {
                var resp = await GetVmStorageItemsAsync(id, readMetadata: false);
                return (Id: id, Data: resp.HasData ? resp.Data! : []);
            }));
            var assignments = new List<(Guid VmId, VmStorageAttachment Drive)>();
            foreach (var entry in inventories)
                assignments.AddRange(entry.Data.Where(d => d.DiskType == "Physical").Select(d => (entry.Id, d)));
            return RankCandidates(vmId, current.Generation, disks, optical, assignments);
        });

    internal static IReadOnlyList<VmPassthroughCandidate> RankCandidates(Guid vmId, int generation,
        IEnumerable<HostDiskInfo> disks, IEnumerable<HostOpticalDriveInfo> optical,
        IReadOnlyList<(Guid VmId, VmStorageAttachment Drive)> assignments)
    {
        var result = new List<VmPassthroughCandidate>();
        foreach (var disk in disks)
        {
            var owner = assignments.FirstOrDefault(a => a.Drive.DriveType == "HardDisk" && a.Drive.DiskNumber == disk.Number);
            Add(disk, null, owner.VmId, disk.CanPassthrough, disk.Status);
        }
        foreach (var device in optical)
        {
            var owner = assignments.FirstOrDefault(a => a.Drive.DriveType == "DvdDrive" &&
                string.Equals(a.Drive.PathOrDiskNumber, device.PnpDeviceId, StringComparison.OrdinalIgnoreCase));
            Add(null, device, owner.VmId, generation == 1, generation == 1 ? SR.Storage_AvailableForPassthrough : SR.Storage_PhysicalOpticalGen1Only);
        }
        return result.OrderBy(r => r.Availability).ThenByDescending(r => r.OwnerVmId == vmId)
            .ThenBy(r => r.Disk?.Number ?? int.MaxValue).ThenBy(r => r.OpticalDrive?.PnpDeviceId, StringComparer.OrdinalIgnoreCase).ToArray();

        void Add(HostDiskInfo? disk, HostOpticalDriveInfo? dvd, Guid owner, bool available, string message)
        {
            if (owner != Guid.Empty)
                result.Add(new(disk, dvd, VmPassthroughAvailability.Assigned, owner, owner == vmId ? SR.Storage_AssignedToCurrentVm : SR.Storage_AssignedToVm(owner)));
            else result.Add(new(disk, dvd, available ? VmPassthroughAvailability.Available : VmPassthroughAvailability.Unavailable, null, message));
        }
    }
}
