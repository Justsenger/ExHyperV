using System.Management;
using ExHyperV.Models;
using ExHyperV.Tools;
namespace ExHyperV.Services;

// 仅供领域服务提交已知的虚拟机布尔配置，不向调用方开放任意 WMI 属性。
internal static class VmConfigurationSwitch
{
    internal static Task<ApiResponse> SetAsync(
        Guid vmId,
        string propertyName,
        bool enabled,
        Func<bool, VmState, VmModificationCondition> evaluateCondition)
    {
        if (vmId == Guid.Empty)
            return Task.FromResult(ApiResponse.Fail(SR.Common_VmGuidRequired, kind: ApiErrorKind.InvalidArgument));

        return VmSettingsWriteLock.RunAsync(vmId, async () =>
        {
            var state = await VmConfigurationState.ReadAsync(vmId).ConfigureAwait(false);
            if (!state.HasData)
                return state.Success
                    ? ApiResponse.Fail(Properties.Resources.Error_Net_VmNotFound, kind: ApiErrorKind.NotFound)
                    : ApiResponse.FromFailure(state);

            var xmlResponse = await WmiApi.QueryFirstAsync(
                $"SELECT * FROM Msvm_VirtualSystemSettingData WHERE {VmIdentity.SettingsPredicate(vmId)}",
                obj =>
                {
                    bool available = obj.HasProperty(propertyName);
                    var condition = evaluateCondition(available, state.Data.State);
                    if (!condition.CanModify)
                        return (Condition: condition, Xml: (string?)null);

                    obj[propertyName] = enabled;
                    return (Condition: condition, Xml: (string?)obj.GetText(TextFormat.CimDtd20));
                }).ConfigureAwait(false);

            if (!xmlResponse.HasData)
                return xmlResponse.Success
                    ? ApiResponse.Fail(Properties.Resources.Error_Net_VmNotFound, kind: ApiErrorKind.NotFound)
                    : ApiResponse.FromFailure(xmlResponse);

            if (!xmlResponse.Data.Condition.CanModify)
                return xmlResponse.Data.Condition.ToResponse();

            return await WmiApi.InvokeAsync(
                "SELECT * FROM Msvm_VirtualSystemManagementService",
                "ModifySystemSettings",
                p => p["SystemSettings"] = xmlResponse.Data.Xml!).ConfigureAwait(false);
        });
    }

    internal static async Task<ApiResponse> SetPropertyAsync(Guid vmId, string propertyName, bool enabled)
    {
        var xmlResponse = await WmiApi.QueryFirstAsync(
            $"SELECT * FROM Msvm_VirtualSystemSettingData WHERE {VmIdentity.SettingsPredicate(vmId)}",
            obj =>
            {
                if (!obj.HasProperty(propertyName))
                    return (Available: false, Xml: (string?)null);

                obj[propertyName] = enabled;
                return (Available: true, Xml: (string?)obj.GetText(TextFormat.CimDtd20));
            }).ConfigureAwait(false);

        if (!xmlResponse.HasData)
            return xmlResponse.Success
                ? ApiResponse.Fail(Properties.Resources.Error_Net_VmNotFound, kind: ApiErrorKind.NotFound)
                : ApiResponse.FromFailure(xmlResponse);

        if (!xmlResponse.Data.Available)
            return ApiResponse.Fail(Properties.Resources.Error_VerNotSupport, kind: ApiErrorKind.Unsupported);

        return await WmiApi.InvokeAsync(
            "SELECT * FROM Msvm_VirtualSystemManagementService",
            "ModifySystemSettings",
            p => p["SystemSettings"] = xmlResponse.Data.Xml!).ConfigureAwait(false);
    }
}
