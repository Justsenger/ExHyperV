using System.Security.Cryptography;
using ExHyperV.Extensions;
using ExHyperV.Models;
using ExHyperV.Tools;

namespace ExHyperV.Services;

/// <summary>某台虚拟机当前配套来宾组件光盘（ISO）的可用性与挂载状态。</summary>
internal sealed record ConsoleGuestToolsStatus(bool Available, bool Mounted, string? IsoPath);

/// <summary>基于中立扩展槽位注册，安全校验并一键挂载/弹出配套来宾驱动光盘（ISO）。</summary>
internal static class ExtensionGuestToolsService
{
    /// <summary>校验扩展登记的只读来宾光盘 ISO 位于受保护目录、非重解析点且 SHA-256 完整匹配。</summary>
    internal static bool VerifyIsoOnDisk(ExtensionGuestToolsIso iso, bool allowUnprotectedPathForTests = false)
    {
        if (iso is null || string.IsNullOrWhiteSpace(iso.Path) ||
            iso.Sha256 is not { Length: 64 } || !iso.Sha256.All(char.IsAsciiHexDigit))
            return false;
        if (!allowUnprotectedPathForTests && !ExtensionTrust.IsProtectedGuestIsoPath(iso.Path))
            return false;
        if (!File.Exists(iso.Path))
            return false;
        try
        {
            using var stream = new FileStream(iso.Path, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (!allowUnprotectedPathForTests && !ExtensionTrust.VerifyProtectedFileFinalPath(stream.SafeFileHandle, iso.Path))
                return false;
            if (stream.Length <= 0)
                return false;
            string actual = Convert.ToHexString(SHA256.HashData(stream));
            return actual.Equals(iso.Sha256, StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception)
        {
            return false;
        }
    }

    /// <summary>查询目标虚拟机当前是否可挂载以及是否已挂载配套来宾驱动光盘。</summary>
    internal static Task<ApiResponse<ConsoleGuestToolsStatus>> GetStatusAsync(Guid vmId) =>
        GetStatusAsync(vmId, null);

    internal static async Task<ApiResponse<ConsoleGuestToolsStatus>> GetStatusAsync(Guid vmId, ExtensionSlotDiscovery? discovery)
    {
        if (vmId == Guid.Empty)
            return ApiResponse<ConsoleGuestToolsStatus>.Fail(SR.Common_VmGuidRequired, kind: ApiErrorKind.InvalidArgument);

        var iso = (discovery ?? new ExtensionSlotDiscovery()).FindGuestToolsIso(ExtensionFeatures.ConsoleSlot);
        if (iso is null || !File.Exists(iso.Path))
            return ApiResponse<ConsoleGuestToolsStatus>.Ok(new(false, false, null));

        var storage = await VmStorageService.GetVmStorageItemsAsync(vmId).ConfigureAwait(false);
        if (!storage.HasData)
            return ApiResponse<ConsoleGuestToolsStatus>.Fail(storage.Error, storage.Code, storage.ErrorSource, storage.Exception, storage.ErrorKind);

        bool mounted = storage.Data.Any(d =>
            d.DriveType == "DvdDrive" &&
            d.DiskType == "Virtual" &&
            string.Equals(d.PathOrDiskNumber, iso.Path, StringComparison.OrdinalIgnoreCase));

        return ApiResponse<ConsoleGuestToolsStatus>.Ok(new(true, mounted, iso.Path));
    }

    /// <summary>将当前控制台扩展附带的同版本来宾驱动光盘（ISO）安全挂载至指定虚拟机。</summary>
    internal static Task<ApiResponse> MountAsync(Guid vmId) => MountAsync(vmId, null);

    internal static async Task<ApiResponse> MountAsync(Guid vmId, ExtensionSlotDiscovery? discovery)
    {
        if (vmId == Guid.Empty)
            return ApiResponse.Fail(SR.Common_VmGuidRequired, kind: ApiErrorKind.InvalidArgument);

        var iso = (discovery ?? new ExtensionSlotDiscovery()).FindGuestToolsIso(ExtensionFeatures.ConsoleSlot);
        if (iso is null)
            return ApiResponse.Fail("未检测到已登记的来宾驱动光盘镜像，请先通过扩展管理安装或修复控制台扩展。", kind: ApiErrorKind.NotFound);

        bool verified = await Task.Run(() => VerifyIsoOnDisk(iso)).ConfigureAwait(false);
        if (!verified)
            return ApiResponse.Fail("来宾驱动光盘镜像完整性校验未通过或文件缺失，请在扩展管理中修复扩展。", kind: ApiErrorKind.InvalidState);

        var storage = await VmStorageService.GetVmStorageItemsAsync(vmId).ConfigureAwait(false);
        if (!storage.HasData)
            return ApiResponse.FromFailure(storage);

        if (storage.Data.Any(d =>
                d.DriveType == "DvdDrive" &&
                d.DiskType == "Virtual" &&
                string.Equals(d.PathOrDiskNumber, iso.Path, StringComparison.OrdinalIgnoreCase)))
        {
            return ApiResponse.Ok();
        }

        // 1. Prefer reusing an existing empty virtual DVD drive (works even on running Gen1/Gen2 VMs).
        var emptyDvd = storage.Data.FirstOrDefault(d => d.DriveType == "DvdDrive" && d.DiskType == "Empty");
        if (emptyDvd is not null)
            return await VmStorageService.ModifyDvdDrivePathAsync(vmId, emptyDvd, iso.Path).ConfigureAwait(false);

        // 2. Otherwise add a new virtual DVD drive via the standard storage planner (hot-adds SCSI DVD on running Gen2).
        var vmState = await VmConfigurationState.ReadAsync(vmId).ConfigureAwait(false);
        if (!vmState.HasData)
            return ApiResponse.FromFailure(vmState);

        var slotPlan = VmStorageService.GetBestSlot(vmState.Data.Generation, vmState.Data.IsRunning, "DvdDrive", storage.Data);
        if (slotPlan.Slot is null)
            return ApiResponse.Fail(slotPlan.Error ?? Properties.Resources.Error_Storage_Gen1Dvd, kind: ApiErrorKind.InvalidState);

        var prep = VmStorageService.PrepareAddRequest(
            new VmStorageAddRequest
            {
                ControllerType = slotPlan.Slot.ControllerType,
                ControllerNumber = slotPlan.Slot.ControllerNumber,
                Location = slotPlan.Slot.Location,
                DriveType = "DvdDrive",
                PathOrNumber = iso.Path,
                IsPhysical = false,
                IsNew = false
            },
            vmState.Data.Generation,
            vmState.Data.IsRunning,
            storage.Data);
        if (!prep.Success || prep.Request is null)
            return ApiResponse.Fail(prep.Error ?? Properties.Resources.Error_Storage_Gen1Dvd, kind: ApiErrorKind.InvalidState);

        var addResult = await VmStorageService.AddDriveAsync(vmId, prep.Request).ConfigureAwait(false);
        return addResult.Success ? ApiResponse.Ok() : ApiResponse.FromFailure(addResult);
    }

    /// <summary>仅弹出当前虚拟机中挂载的配套来宾驱动光盘，不影响用户的其他 ISO 镜像。</summary>
    internal static Task<ApiResponse> EjectAsync(Guid vmId) => EjectAsync(vmId, null);

    internal static async Task<ApiResponse> EjectAsync(Guid vmId, ExtensionSlotDiscovery? discovery)
    {
        if (vmId == Guid.Empty)
            return ApiResponse.Fail(SR.Common_VmGuidRequired, kind: ApiErrorKind.InvalidArgument);

        var iso = (discovery ?? new ExtensionSlotDiscovery()).FindGuestToolsIso(ExtensionFeatures.ConsoleSlot);
        if (iso is null)
            return ApiResponse.Ok();

        var storage = await VmStorageService.GetVmStorageItemsAsync(vmId).ConfigureAwait(false);
        if (!storage.HasData)
            return ApiResponse.FromFailure(storage);

        var mountedDvd = storage.Data.FirstOrDefault(d =>
            d.DriveType == "DvdDrive" &&
            d.DiskType == "Virtual" &&
            string.Equals(d.PathOrDiskNumber, iso.Path, StringComparison.OrdinalIgnoreCase));
        if (mountedDvd is null)
            return ApiResponse.Ok();

        return await VmStorageService.ModifyDvdDrivePathAsync(vmId, mountedDvd, string.Empty).ConfigureAwait(false);
    }
}
