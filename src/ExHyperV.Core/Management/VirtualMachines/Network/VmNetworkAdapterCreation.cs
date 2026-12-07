using ExHyperV.Tools;
using System.Management;

namespace ExHyperV.Services;

internal sealed record VmCreatedNetworkResource(
    string Path, string InstanceId, string ClassName, string Configuration, string[] Children);

// 原生对象只在适配器内部使用。工作流仅接受本次创建收据与当前配置副本。
internal static class VmNetworkAdapterCreation
{
    internal const string PortClass = "Msvm_SyntheticEthernetPortSettingData";
    internal const string EmulatedPortClass = "Msvm_EmulatedEthernetPortSettingData";
    internal const string AllocationClass = "Msvm_EthernetPortAllocationSettingData";

    internal static bool IsPortClass(string className) =>
        className is PortClass or EmulatedPortClass;

    internal static bool TryParsePortDeviceId(string instanceId, string className, out Guid deviceId)
    {
        deviceId = Guid.Empty;
        var parts = (instanceId ?? string.Empty).Split('\\');
        if (className == PortClass && parts.Length == 2 && Guid.TryParse(parts[1], out var synId) && synId != Guid.Empty)
        {
            deviceId = synId;
            return true;
        }
        if (className == EmulatedPortClass && parts.Length == 3 && parts[2] == "0" && Guid.TryParse(parts[1], out var emuId) && emuId != Guid.Empty)
        {
            deviceId = emuId;
            return true;
        }
        return false;
    }

    internal static async Task<VmNetworkAdapterCreationResult> ExecuteAsync(
        Guid vmId,
        Func<Task<WmiCreationResult>> createPort,
        Func<string, Task<WmiCreationResult>> initialize,
        Func<Task<ApiResponse<List<VmCreatedNetworkResource>>>> readCurrent,
        Func<string, Task<ApiResponse>> remove,
        string portClass = PortClass)
    {
        var owned = new List<VmCreatedNetworkResource>();
        var retained = new HashSet<Guid>();
        Guid? deviceId = null;
        var initialization = VmNetworkAdapterInitializationState.NotStarted;
        bool uncertain = false;
        bool nativeCallPending = false;

        VmNetworkAdapterCreationResult Result(ApiResponse? failure, string? cleanup = null,
            VmNetworkAdapterCreationState? state = null) => new(failure is null, deviceId,
                state ?? (uncertain ? VmNetworkAdapterCreationState.Unknown :
                    retained.Count > 0 ? VmNetworkAdapterCreationState.Present :
                    deviceId.HasValue ? VmNetworkAdapterCreationState.Removed : VmNetworkAdapterCreationState.NotCreated),
                initialization, failure is null ? Array.Empty<Guid>() : retained.Order().ToArray(),
                failure?.Error, cleanup, failure?.ErrorKind ?? ApiErrorKind.None);

        async Task<bool> RecordAsync(WmiCreationResult attempt, string expectedClass, string? expectedParent = null)
        {
            if (attempt.OutcomeUnknown || attempt.Response.ErrorKind == ApiErrorKind.OutcomeUnknown)
            {
                uncertain = true;
                return false;
            }
            if (attempt.CreatedPaths.Length == 0 && !attempt.Response.Success) return true;
            uncertain = true; // 查询或映射异常也不能把已提交的创建当成没有发生。
            var snapshot = await readCurrent();
            if (!snapshot.HasData) { uncertain = true; return false; }
            var matches = snapshot.Data.Where(item => attempt.CreatedPaths.Any(path => SamePath(path, item.Path))).ToArray();
            if (attempt.CreatedPaths.Length != 1 || matches.Length != 1 || matches[0].ClassName != expectedClass ||
                !matches[0].InstanceId.StartsWith($"Microsoft:{vmId:D}\\", StringComparison.OrdinalIgnoreCase))
            {
                uncertain = true;
                return false;
            }
            var item = matches[0];
            if (expectedParent is not null && !snapshot.Data.Any(parent => SamePath(parent.Path, expectedParent) &&
                parent.Children.Any(child => SamePath(child, item.Path))))
            {
                uncertain = true;
                return false;
            }
            owned.Add(item);
            if (IsPortClass(expectedClass))
            {
                if (!TryParsePortDeviceId(item.InstanceId, expectedClass, out var id))
                { uncertain = true; return false; }
                deviceId = id;
                retained.Add(id);
            }
            uncertain = false;
            return true;
        }

        async Task<VmNetworkAdapterCreationResult> FailAsync(ApiResponse failure)
        {
            var cleanupErrors = new List<string>();
            VmNetworkAdapterCreationResult CleanupFailure(string error)
            {
                cleanupErrors.Add(error);
                return Result(failure, string.Join(" ", cleanupErrors));
            }
            if (uncertain)
                return CleanupFailure(SR.Network_CreationUnconfirmedRollbackSkipped);
            foreach (var resource in owned.AsEnumerable().Reverse())
            {
                try
                {
                    var before = await readCurrent();
                    if (!before.HasData)
                    {
                        uncertain = true;
                        return CleanupFailure(SR.Network_PreRollbackStateVerifyFailed + before.Error);
                    }
                    var matches = before.Data.Where(item => SamePath(item.Path, resource.Path)).ToArray();
                    if (matches.Length == 0)
                    {
                        if (IsPortClass(resource.ClassName) && deviceId.HasValue) retained.Remove(deviceId.Value);
                        continue;
                    }
                    if (matches.Length != 1 || !SameConfiguration(matches[0], resource))
                    {
                        uncertain = true;
                        return CleanupFailure(SR.Network_ResourceChangedRollbackSkipped);
                    }
                    if (matches[0].Children.Length != 0)
                        return CleanupFailure(SR.Network_DependentSettingsPreventRollback);

                    var removed = await remove(resource.Path);
                    if (removed.ErrorKind == ApiErrorKind.OutcomeUnknown)
                    {
                        uncertain = true;
                        return CleanupFailure(SR.Network_RollbackResultUnconfirmed + removed.Error);
                    }
                    var after = await readCurrent();
                    if (!after.HasData)
                    {
                        uncertain = true;
                        return CleanupFailure(SR.Network_PostRollbackStateUnconfirmed + after.Error);
                    }
                    if (after.Data.Any(item => SamePath(item.Path, resource.Path)))
                        return CleanupFailure(SR.Network_ResourceRemainsAfterRollback + (removed.Success ? SR.Network_UnderlyingRemovalIncomplete : removed.Error));
                    if (IsPortClass(resource.ClassName) && deviceId.HasValue) retained.Remove(deviceId.Value);
                    // 移除报告失败但重查已消失，仍保留清理错误，不假称完全成功。
                    if (!removed.Success) cleanupErrors.Add(SR.Network_RollbackFailedResourceGone + removed.Error);
                }
                catch (Exception ex)
                {
                    uncertain = true;
                    return CleanupFailure(SR.Network_RollbackStatusUnconfirmed + ex.Message);
                }
            }
            return Result(failure, cleanupErrors.Count == 0 ? null : string.Join(" ", cleanupErrors));
        }

        try
        {
            nativeCallPending = true;
            var port = await createPort();
            nativeCallPending = false;
            if (!await RecordAsync(port, portClass))
                return await FailAsync(port.Response.Success ? ApiResponse.Fail(SR.Network_NewAdapterIdentityUnconfirmed, kind: ApiErrorKind.OutcomeUnknown) : port.Response);
            if (!port.Response.Success) return await FailAsync(port.Response);
            // 创建收据只证明归属；第二步提交前还需确认该网卡仍是原配置且没有被其他操作使用。
            uncertain = true;
            var beforeInitialization = await readCurrent();
            if (!beforeInitialization.HasData)
            {
                uncertain = true;
                return await FailAsync(ApiResponse.Fail(SR.Network_PreInitAdapterStateVerifyFailed + beforeInitialization.Error, kind: ApiErrorKind.OutcomeUnknown));
            }
            var currentPorts = beforeInitialization.Data.Where(item => SamePath(item.Path, owned[0].Path)).ToArray();
            if (currentPorts.Length != 1 || !SameConfiguration(currentPorts[0], owned[0]))
            {
                uncertain = true;
                return await FailAsync(ApiResponse.Fail(SR.Network_AdapterMissingOrChangedBeforeInit, kind: ApiErrorKind.Conflict));
            }
            uncertain = false;
            if (currentPorts[0].Children.Length != 0)
                return await FailAsync(ApiResponse.Fail(SR.Network_AdapterHasDependentResources, kind: ApiErrorKind.Conflict));
            nativeCallPending = true;
            initialization = VmNetworkAdapterInitializationState.Unknown;
            var connection = await initialize(owned[0].Path);
            nativeCallPending = false;
            initialization = connection.OutcomeUnknown || connection.Response.ErrorKind == ApiErrorKind.OutcomeUnknown
                ? VmNetworkAdapterInitializationState.Unknown : connection.Response.Success
                ? VmNetworkAdapterInitializationState.Completed : VmNetworkAdapterInitializationState.Failed;
            if (!await RecordAsync(connection, AllocationClass, owned[0].Path))
                return await FailAsync(connection.Response.Success ? ApiResponse.Fail(SR.Network_ConnectionIdentityUnconfirmed, kind: ApiErrorKind.OutcomeUnknown) : connection.Response);
            if (!connection.Response.Success) return await FailAsync(connection.Response);
            return Result(null, state: VmNetworkAdapterCreationState.Present);
        }
        catch (Exception ex)
        {
            uncertain |= nativeCallPending;
            return await FailAsync(ApiResponse.Fail(ex.Message, exception: ex,
                kind: uncertain ? ApiErrorKind.OutcomeUnknown : ApiErrorKind.OperationFailed));
        }
    }

    private static bool SameConfiguration(VmCreatedNetworkResource current, VmCreatedNetworkResource original) =>
        string.Equals(current.InstanceId, original.InstanceId, StringComparison.OrdinalIgnoreCase) &&
        current.ClassName == original.ClassName && current.Configuration == original.Configuration;

    internal static bool SamePath(string left, string right)
    {
        try
        {
            return !string.IsNullOrWhiteSpace(left) && !string.IsNullOrWhiteSpace(right) &&
                string.Equals(new ManagementPath(left).RelativePath, new ManagementPath(right).RelativePath, StringComparison.OrdinalIgnoreCase);
        }
        catch (ArgumentException) { return false; }
        catch (ManagementException) { return false; }
    }
}
