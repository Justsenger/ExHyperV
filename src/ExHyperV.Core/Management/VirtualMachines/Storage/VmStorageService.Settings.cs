using ExHyperV.Models;
using ExHyperV.Tools;

namespace ExHyperV.Services;

public static partial class VmStorageService
{
    /// <summary>设置整台虚拟机是否允许完整 SCSI 命令集；此开关不属于单个存储设备。</summary>
    /// <param name="vmId">目标虚拟机的稳定 GUID。</param>
    /// <param name="enabled">true 启用，false 关闭。</param>
    /// <returns>配置提交结果；属性不受支持或执行条件不满足时返回失败。</returns>
    public static async Task<ApiResponse> SetFullScsiCommandSetEnabledAsync(Guid vmId, bool enabled)
    {
        if (vmId == Guid.Empty)
            return ApiResponse.Fail(SR.Common_VmGuidRequired, kind: ApiErrorKind.InvalidArgument);
        if (enabled)
        {
            var security = await WmiApi.QueryAsync(
                $"SELECT * FROM Msvm_SecuritySettingData WHERE InstanceID LIKE 'Microsoft:{vmId:D}%'",
                obj => (
                    Shielded: obj.TryGet<bool>("ShieldingRequested"),
                    VbsOptOut: obj.TryGet<bool>("VirtualizationBasedSecurityOptOut")),
                WmiScope.HyperV);
            if (security.Success && security.Data is { Count: 1 })
            {
                var row = security.Data[0];
                if (row.Shielded == true)
                    return ApiResponse.Fail(
                        SR.Storage_FullScsiBlockedByShieldedMode,
                        kind: ApiErrorKind.InvalidState);
                if (row.VbsOptOut == false)
                    return ApiResponse.Fail(
                        SR.Storage_FullScsiRequiresDisableVbs,
                        kind: ApiErrorKind.InvalidState);
            }
        }

        var result = await VmConfigurationSwitch.SetAsync(vmId, "AllowFullSCSICommandSet", enabled);
        return MapFullScsiFailure(result);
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
