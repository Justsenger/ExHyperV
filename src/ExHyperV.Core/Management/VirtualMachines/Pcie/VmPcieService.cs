using System.Text.RegularExpressions;
using ExHyperV.Models;
using ExHyperV.Tools;

namespace ExHyperV.Services;

/// <summary>
/// 单台虚拟机的 PCIe 设置。
/// 所有可选属性均从实际 WMI 对象探测，旧版主机缺少属性时将对应设置标记为不可用。
/// </summary>
public static class VmPcieService
{
    private const string VsmsWql = "SELECT * FROM Msvm_VirtualSystemManagementService";

    /// <summary>评估 PCIe 启动配置的修改条件。</summary>
    /// <param name="settings">查询得到的 PCIe 配置。</param>
    /// <param name="propertyName">BootPciExpress。</param>
    /// <param name="state">查询得到的虚拟机电源状态。</param>
    /// <param name="generation">查询得到的虚拟机代数，默认 2。</param>
    /// <returns>是否允许修改及原因，不用于设备分配或取消分配。</returns>
    public static VmModificationCondition GetModificationCondition(VmPcieSettings settings, string propertyName, VmState state, int generation = 2)
    {
        if (propertyName != nameof(VmPcieSettings.BootPciExpress))
            return VmModificationCondition.Denied(SR.Pcie_SettingUnknown, ApiErrorKind.InvalidArgument);
        if (generation != 2)
            return VmModificationCondition.RequiresGeneration2();
        return settings.BootPciExpressAvailable ? VmModificationCondition.PoweredOff(state)
            : VmModificationCondition.Unsupported(SR.Pcie_SettingUnavailableForVm);
    }

    private static async Task<ApiResponse> CheckPoweredOffAsync(Guid vmId)
    {
        var current = await VmConfigurationState.ReadAsync(vmId).ConfigureAwait(false);
        if (!current.HasData) return current.Success
            ? ApiResponse.Fail(SR.Common_VmNotLocated, kind: ApiErrorKind.NotFound)
            : ApiResponse.FromFailure(current);
        if (current.Data.Generation != 2)
            return VmModificationCondition.RequiresGeneration2().ToResponse();
        return VmModificationCondition.PoweredOff(current.Data.State).ToResponse();
    }

    /// <summary>读取虚拟机 PCIe 启动配置及已分配的直通设备。</summary>
    /// <param name="vmId">目标虚拟机的稳定 GUID。</param>
    /// <returns>当前配置和支持情况；读取失败通过响应返回。</returns>
    public static async Task<ApiResponse<VmPcieSettings>> GetSettingsAsync(Guid vmId)
    {
        using var diagnosticScope = DiagnosticScope.Begin(vmId, detail: true);
        if (vmId == Guid.Empty) return ApiResponse<VmPcieSettings>.Fail(SR.Common_VmGuidRequired, kind: ApiErrorKind.InvalidArgument);
        var vssdResponse = await WmiApi.QueryFirstAsync(
            $"SELECT * FROM Msvm_VirtualSystemSettingData " +
            $"WHERE {VmIdentity.SettingsPredicate(vmId)}",
            obj => new
            {
                InstanceId = WmiApi.PropStr(obj, "InstanceID"),
                BootAvailable = obj.HasProperty("BootPciExpress"),
                BootEnabled = obj.TryGet<bool>("BootPciExpress") ?? false,
            });

        if (!vssdResponse.Success)
            return ApiResponse<VmPcieSettings>.Fail(
                vssdResponse.Error, vssdResponse.Code, vssdResponse.ErrorSource, vssdResponse.Exception, vssdResponse.ErrorKind);
        if (!vssdResponse.HasData)
            return ApiResponse<VmPcieSettings>.Fail(SR.VmPcie_SettingsNotFound, kind: ApiErrorKind.NotFound);

        string settingId = vssdResponse.Data!.InstanceId;
        string escapedSettingId = WmiApi.Escape(settingId);

        var deviceResponse = await WmiApi.QueryAsync(
            $"SELECT * FROM Msvm_PciExpressSettingData " +
            $"WHERE InstanceID LIKE '{escapedSettingId}\\\\%'",
            obj => (obj["HostResource"] as string[])?.FirstOrDefault() ?? string.Empty);
        if (!deviceResponse.Success)
            return ApiResponse<VmPcieSettings>.Fail(
                deviceResponse.Error, deviceResponse.Code, deviceResponse.ErrorSource, deviceResponse.Exception, deviceResponse.ErrorKind);

        var devices = new List<VmPcieDeviceSetting>();
        var deviceRows = deviceResponse.Data;
        if (deviceRows is { Count: > 0 })
        {
            // 归属由当前 GUID 的配置资源确定，仅存在已分配设备时才拉取宿主清单补充物理设备资料。
            var host = await HostPcieService.GetPCIeInfoAsync();
            if (!host.HasData) return ApiResponse<VmPcieSettings>.FromFailure(host);
            var assignedDevices = host.Data.Devices
                .Select(device => new
                {
                    Key = NormalizePhysicalDeviceId(device.InstanceId),
                    Device = device,
                })
                .Where(item => !string.IsNullOrEmpty(item.Key))
                .GroupBy(item => item.Key, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(
                    group => group.Key,
                    group => group.First().Device,
                    StringComparer.OrdinalIgnoreCase);

            foreach (var hostResource in deviceRows)
            {
                string resourceDeviceId = ExtractPhysicalDeviceId(hostResource);
                string key = NormalizePhysicalDeviceId(resourceDeviceId);
                assignedDevices.TryGetValue(key, out var mainDevice);

                string name = mainDevice?.FriendlyName ?? SR.Pcie_DeviceLabel;
                string classType = mainDevice?.ClassType ?? string.Empty;

                devices.Add(new VmPcieDeviceSetting
                {
                    Name = name,
                    ClassType = classType,
                    DeviceInstanceId = mainDevice?.InstanceId ?? string.Empty,
                    Path = mainDevice?.Path ?? string.Empty,
                    Vendor = mainDevice?.Vendor ?? string.Empty,
                    IncludedDevices = mainDevice?.IncludedDevices ?? [],
                });
            }
        }

        return ApiResponse<VmPcieSettings>.Ok(new VmPcieSettings
        {
            BootPciExpressAvailable = vssdResponse.Data.BootAvailable,
            BootPciExpress = vssdResponse.Data.BootEnabled,
            Devices = devices,
        });
    }

    /// <summary>在引导配置中设置指定虚拟机是否启用 PCI Express。</summary>
    /// <param name="vmId">目标虚拟机的稳定 GUID。</param>
    /// <param name="enabled">true 请求启用该功能，false 请求关闭；互锁限制由对应操作执行。</param>
    /// <returns>启动阶段 vPCI 开关的配置提交结果，不证明已发现可启动磁盘或已成功引导。</returns>
    /// <remarks>
    /// <para>已研究的 NVMe 引导路径使用 PCI 类码 01/08/02。</para>
    /// <para>ARM64 vmfirmware.dll 10.0.26100.4202、10.0.28000.1 的已核对样本会将非零且小于 4 KiB 的有效 64 位内存 BAR 算成零页，使设备初始化失败；10.0.28000.1450 样本修正了此算法，但仍拒绝 I/O BAR 和 32 位内存 BAR。按实际固件组件版本核对。</para>
    ///
    /// <para>证据：Hyper-V WMI 研究的 nvme-boot 组件对照；微软固件修复 <see href="https://github.com/microsoft/mu_msvm/commit/3fe19d067b3eacd5e3991e5e02e476a810c94f6b">3fe19d0</see>。首次修复版本、未采样维护分支和其他架构不据此推定。</para>
    /// </remarks>
    public static async Task<ApiResponse> SetBootPciExpressAsync(Guid vmId, bool enabled)
    {
        using var diagnosticScope = DiagnosticScope.Begin(vmId);
        if (vmId == Guid.Empty) return ApiResponse.Fail(SR.Common_VmGuidRequired, kind: ApiErrorKind.InvalidArgument);
        return await VmSettingsWriteLock.RunAsync(vmId, async () =>
        {
            var condition = await CheckPoweredOffAsync(vmId);
            if (!condition.Success) return condition;
            return await WmiApi.WithObjectAsync(
                $"SELECT * FROM Msvm_VirtualSystemSettingData " +
                $"WHERE {VmIdentity.SettingsPredicate(vmId)}",
                obj => obj["BootPciExpress"] = enabled,
                submitMethod: "ModifySystemSettings",
                submitParamName: "SystemSettings",
                serviceWql: VsmsWql);
        });
    }

    internal static async Task<ApiResponse<VmPcieSettings>> GetSettingsAsync(string vmName)
    {
        var identity = await VmIdentity.ResolveAsync(vmName);
        return identity.HasData ? await GetSettingsAsync(identity.Data)
            : ApiResponse<VmPcieSettings>.FromFailure(identity);
    }

    internal static async Task<ApiResponse> SetBootPciExpressAsync(string vmName, bool enabled)
    {
        var identity = await VmIdentity.ResolveAsync(vmName);
        return identity.HasData ? await SetBootPciExpressAsync(identity.Data, enabled)
            : ApiResponse.FromFailure(identity);
    }

    internal static string ExtractPhysicalDeviceId(string hostResource)
    {
        var match = Regex.Match(
            hostResource,
            "DeviceID=\"Microsoft:[^\\\\]+\\\\\\\\(.+?)\"",
            RegexOptions.IgnoreCase);
        string id = match.Success
            ? match.Groups[1].Value.Replace("\\\\", "\\")
            : hostResource;
        return id;
    }

    internal static string NormalizePhysicalDeviceId(string? instanceId)
    {
        if (string.IsNullOrWhiteSpace(instanceId)) return string.Empty;
        int index = instanceId.IndexOf(@"\VEN_", StringComparison.OrdinalIgnoreCase);
        return index >= 0 ? instanceId[index..] : instanceId;
    }

}
