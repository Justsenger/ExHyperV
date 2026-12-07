using ExHyperV.Models;
using ExHyperV.Tools;

namespace ExHyperV.Services;

public static partial class VmStorageService
{
    /// <summary>评估整台虚拟机完整 SCSI 命令集开关的修改条件。</summary>
    /// <param name="available">当前宿主是否提供该设置属性。</param>
    /// <param name="generation">查询得到的虚拟机代数。</param>
    /// <param name="state">查询得到的虚拟机电源状态。</param>
    /// <param name="currentlyEnabled">当前是否已启用完整 SCSI 命令集。</param>
    /// <param name="shielded">第 2 代虚拟机的受防护模式标记，未读取或未知时为 null。</param>
    /// <param name="vbsOptOut">第 2 代虚拟机的禁用 VBS 标记，未读取或未知时为 null。</param>
    /// <returns>是否允许修改、原因及需要的电源状态。</returns>
    public static VmModificationCondition GetFullScsiModificationCondition(
        bool available,
        int generation,
        VmState state,
        bool currentlyEnabled,
        bool? shielded = null,
        bool? vbsOptOut = null)
    {
        if (!available)
            return VmModificationCondition.Unsupported();

        var power = VmModificationCondition.PoweredOff(state);
        if (!power.CanModify)
            return power;

        if (generation == 2 && !currentlyEnabled)
        {
            if (shielded == true)
                return VmModificationCondition.Denied(SR.Storage_FullScsiBlockedByShieldedMode);
            if (vbsOptOut == false)
                return VmModificationCondition.Denied(SR.Storage_FullScsiRequiresDisableVbs);
            if (shielded is null || vbsOptOut is null)
                return VmModificationCondition.Denied(SR.Security_HyperVConfigOrServiceNotFound);
        }

        return VmModificationCondition.Allowed;
    }

    /// <summary>设置整台虚拟机是否允许完整 SCSI 命令集，此开关不属于单个存储设备。</summary>
    /// <param name="vmId">目标虚拟机的稳定 GUID。</param>
    /// <param name="enabled">true 启用，false 关闭。</param>
    /// <returns>配置提交结果，属性不受支持、未关机或安全前置条件不满足时返回失败。</returns>
    public static Task<ApiResponse> SetFullScsiCommandSetEnabledAsync(Guid vmId, bool enabled)
    {
        if (vmId == Guid.Empty)
            return Task.FromResult(ApiResponse.Fail(SR.Common_VmGuidRequired, kind: ApiErrorKind.InvalidArgument));

        return VmSettingsWriteLock.RunAsync(vmId, async () =>
        {
            var vmState = await VmConfigurationState.ReadAsync(vmId).ConfigureAwait(false);
            if (!vmState.HasData)
                return vmState.Success
                    ? ApiResponse.Fail(Properties.Resources.Error_Net_VmNotFound, kind: ApiErrorKind.NotFound)
                    : ApiResponse.FromFailure(vmState);

            var currentSetting = await WmiApi.QueryFirstAsync(
                $"SELECT * FROM Msvm_VirtualSystemSettingData WHERE {VmIdentity.SettingsPredicate(vmId)}",
                obj => (
                    Available: obj.HasProperty("AllowFullSCSICommandSet"),
                    CurrentlyEnabled: obj.TryGet<bool>("AllowFullSCSICommandSet") == true)).ConfigureAwait(false);
            if (!currentSetting.HasData)
                return currentSetting.Success
                    ? ApiResponse.Fail(Properties.Resources.Error_Net_VmNotFound, kind: ApiErrorKind.NotFound)
                    : ApiResponse.FromFailure(currentSetting);

            bool available = currentSetting.Data.Available;
            bool currentlyEnabled = currentSetting.Data.CurrentlyEnabled;
            bool? shielded = null;
            bool? vbsOptOut = null;

            if (available && vmState.Data.State == VmState.PoweredOff && enabled == currentlyEnabled)
                return ApiResponse.Ok();

            if (available && vmState.Data.State == VmState.PoweredOff && vmState.Data.Generation == 2 && enabled && !currentlyEnabled)
            {
                var security = await WmiApi.QueryAsync(
                    $"SELECT * FROM Msvm_SecuritySettingData WHERE InstanceID LIKE 'Microsoft:{vmId:D}%'",
                    obj => (
                        Shielded: obj.TryGet<bool>("ShieldingRequested"),
                        VbsOptOut: obj.TryGet<bool>("VirtualizationBasedSecurityOptOut")),
                    WmiScope.HyperV).ConfigureAwait(false);
                if (!security.Success)
                    return ApiResponse.FromFailure(security);
                if (security.Data is { Count: 1 })
                {
                    shielded = security.Data[0].Shielded;
                    vbsOptOut = security.Data[0].VbsOptOut;
                }
            }

            var condition = GetFullScsiModificationCondition(
                available,
                vmState.Data.Generation,
                vmState.Data.State,
                enabled ? currentlyEnabled : true,
                shielded,
                vbsOptOut);
            if (!condition.CanModify)
                return condition.ToResponse();

            var result = await VmConfigurationSwitch.SetPropertyAsync(vmId, "AllowFullSCSICommandSet", enabled).ConfigureAwait(false);
            return MapFullScsiFailure(result);
        });
    }

    internal static ApiResponse MapFullScsiFailure(ApiResponse result)
    {
        if (result.Success) return result;
        string error = result.Error ?? string.Empty;
        if (error.Contains("VirtualizationBasedSecurityOptOut", StringComparison.OrdinalIgnoreCase))
            return ApiResponse.Fail(
                SR.Storage_FullScsiRequiresDisableVbs,
                result.Code, result.ErrorSource, result.Exception, ApiErrorKind.InvalidState);
        return result;
    }
}
