using System.Management;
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

    /// <summary>评估 PCIe 呈现配置或启动配置的修改条件。</summary>
    /// <param name="settings">查询得到的 PCIe 配置。</param>
    /// <param name="propertyName">EmulationEnabled、Topology 或 BootPciExpress。</param>
    /// <param name="state">查询得到的虚拟机电源状态。</param>
    /// <param name="generation">查询得到的虚拟机代数，默认 2。</param>
    /// <returns>是否允许修改及原因，不用于设备分配或取消分配。</returns>
    public static VmModificationCondition GetModificationCondition(VmPcieSettings settings, string propertyName, VmState state, int generation = 2)
    {
        if (propertyName is not (nameof(VmPcieSettings.EmulationEnabled) or nameof(VmPcieSettings.Topology) or nameof(VmPcieSettings.BootPciExpress)))
            return VmModificationCondition.Denied(SR.Pcie_SettingUnknown, ApiErrorKind.InvalidArgument);
        if (generation != 2)
            return VmModificationCondition.RequiresGeneration2();
        bool available;
        switch (propertyName)
        {
            case nameof(VmPcieSettings.EmulationEnabled):
                if (settings.EmulationEnabled)
                    return VmModificationCondition.Unsupported(SR.Pcie_EmulationCannotBeDisabled);
                available = settings.SystemSettingsAvailable;
                break;
            case nameof(VmPcieSettings.Topology): available = settings.SystemSettingsAvailable; break;
            default: available = settings.BootPciExpressAvailable; break;
        }
        return available ? VmModificationCondition.PoweredOff(state)
            : VmModificationCondition.Unsupported(SR.Pcie_SettingUnavailableForVm);
    }

    /// <summary>评估已分配设备的来宾呈现模式能否修改。</summary>
    /// <param name="device">查询得到的 PCIe 设备配置。</param>
    /// <param name="state">查询得到的虚拟机电源状态。</param>
    /// <param name="generation">查询得到的虚拟机代数，默认 2。</param>
    /// <returns>是否允许修改及原因。</returns>
    public static VmModificationCondition GetDeviceModeModificationCondition(VmPcieDeviceSetting device, VmState state, int generation = 2)
        => generation != 2 ? VmModificationCondition.RequiresGeneration2()
            : device.GuestModeAvailable ? VmModificationCondition.PoweredOff(state)
                : VmModificationCondition.Unsupported(SR.Pcie_GuestModeModifyUnsupported);

    internal static ApiResponse ValidateTopology(ushort topology, ushort effectiveEmulation, int hostBuild)
        => topology > 2 || topology == 1 && effectiveEmulation != 1 || topology == 2 && hostBuild < 29683
            ? ApiResponse.Fail(SR.Pcie_SettingUnavailableForVm, kind: ApiErrorKind.Unsupported)
            : ApiResponse.Ok();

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

    /// <summary>读取虚拟机 PCIe 模拟、拓扑和设备来宾模式等设置。</summary>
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

        var systemTask = WmiApi.QueryFirstAsync(
            $"SELECT * FROM Msvm_VirtualSystemPciExpressSettingData " +
            $"WHERE InstanceID LIKE '{escapedSettingId}\\\\%'",
            obj => new
            {
                Available = obj.HasProperty("EmulationMode") && obj.HasProperty("Topology"),
                Emulation = obj.TryGet<ushort>("EmulationMode") ?? 0,
                Topology = obj.TryGet<ushort>("Topology") ?? 0,
            });

        var deviceTask = WmiApi.QueryAsync(
            $"SELECT * FROM Msvm_PciExpressSettingData " +
            $"WHERE InstanceID LIKE '{escapedSettingId}\\\\%'",
            obj =>
            {
                string[] resources = obj["HostResource"] as string[] ?? [];
                return new
                {
                    Path = obj.Path.Path,
                    InstanceId = WmiApi.PropStr(obj, "InstanceID"),
                    HostResource = resources.FirstOrDefault() ?? string.Empty,
                    ModeAvailable = obj.HasProperty("GuestPciExpressMode"),
                    Mode = obj.TryGetByte("GuestPciExpressMode") ?? 0,
                };
            });

        await Task.WhenAll(systemTask, deviceTask);
        var systemResponse = await systemTask;
        var deviceResponse = await deviceTask;

        // 旧版主机缺少可选类属于正常情况；类存在但查询失败时才向上返回错误。
        if (!systemResponse.Success && systemResponse.Code != (int)ManagementStatus.InvalidClass)
            return ApiResponse<VmPcieSettings>.Fail(
                systemResponse.Error, systemResponse.Code, systemResponse.ErrorSource, systemResponse.Exception, systemResponse.ErrorKind);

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

            foreach (var device in deviceRows)
            {
                string resourceDeviceId = ExtractPhysicalDeviceId(device.HostResource);
                string key = NormalizePhysicalDeviceId(resourceDeviceId);
                assignedDevices.TryGetValue(key, out var mainDevice);

                string name = mainDevice?.FriendlyName ?? SR.Pcie_DeviceLabel;
                string classType = mainDevice?.ClassType ?? string.Empty;

                devices.Add(new VmPcieDeviceSetting
                {
                    WmiPath = device.Path,
                    WmiInstanceId = device.InstanceId,
                    Name = name,
                    HostResource = device.HostResource,
                    GuestModeAvailable = device.ModeAvailable,
                    ClassType = classType,
                    DeviceInstanceId = mainDevice?.InstanceId ?? string.Empty,
                    Path = mainDevice?.Path ?? string.Empty,
                    Vendor = mainDevice?.Vendor ?? string.Empty,
                    IncludedDevices = mainDevice?.IncludedDevices ?? [],
                    GuestMode = (VmPcieGuestMode)device.Mode,
                    AppliedGuestMode = (VmPcieGuestMode)device.Mode,
                });
            }
        }

        var system = systemResponse.HasData ? systemResponse.Data : null;
        return ApiResponse<VmPcieSettings>.Ok(new VmPcieSettings
        {
            SystemSettingsAvailable = system?.Available == true,
            EmulationEnabled = system?.Emulation == 1,
            Topology = system?.Topology ?? 0,
            BootPciExpressAvailable = vssdResponse.Data.BootAvailable,
            BootPciExpress = vssdResponse.Data.BootEnabled,
            Devices = devices,
        });
    }

    /// <summary>修改虚拟机的 PCIe 模拟与拓扑；开启模拟可能需要临时修改宿主功能开关。</summary>
    /// <param name="vmId">目标虚拟机的稳定 GUID。</param>
    /// <param name="enableEmulation">true 开启模拟模式；false 保留现有模式。两者均写入 topology。</param>
    /// <param name="topology">Hyper-V 原始 PCIe 拓扑编码，由宿主校验。</param>
    /// <returns>配置结果；模拟开启具有持久副作用，调用者应先完成必要确认。</returns>
    public static async Task<ApiResponse> SetSystemSettingsAsync(
        Guid vmId, bool enableEmulation, ushort topology)
    {
        using var diagnosticScope = DiagnosticScope.Begin(vmId);
        if (vmId == Guid.Empty) return ApiResponse.Fail(SR.Common_VmGuidRequired, kind: ApiErrorKind.InvalidArgument);
        var preflight = await CheckPoweredOffAsync(vmId).ConfigureAwait(false);
        if (!preflight.Success) return preflight;
        Task<ApiResponse> ApplyAsync() => VmSettingsWriteLock.RunAsync(vmId, async () =>
        {
            // VMMS 的呈现配置 setter 拒绝活动 worker 和保存状态；这不是 DDA 分配的限制。
            var condition = await CheckPoweredOffAsync(vmId);
            if (!condition.Success) return condition;
            var id = await GetVssdInstanceIdAsync(vmId);
            if (!id.Success || !id.HasData)
                return ApiResponse.Fail(
                    id.Error.Length > 0
                        ? id.Error
                        : SR.VmPcie_SettingsNotFound, id.Code, id.ErrorSource, id.Exception,
                    id.Success ? ApiErrorKind.NotFound : id.ErrorKind);

            string escapedId = WmiApi.Escape(id.Data!);
            return await WmiApi.WithObjectAsync(
                $"SELECT * FROM Msvm_VirtualSystemPciExpressSettingData " +
                $"WHERE InstanceID LIKE '{escapedId}\\\\%'",
                obj =>
                {
                    ushort effectiveEmulation = enableEmulation ? (ushort)1 : obj.TryGet<ushort>("EmulationMode") ?? 0;
                    var validation = ValidateTopology(topology, effectiveEmulation, VmFeatureDiagnostics.GetCurrentHostBuild());
                    if (!validation.Success) throw new CoreOperationException(validation);
                    if (enableEmulation) obj["EmulationMode"] = (ushort)1;
                    obj["Topology"] = topology;
                },
                submitMethod: "ModifySystemComponentSettings",
                submitParamName: "ComponentSettings",
                wrapInArray: true,
                serviceWql: VsmsWql);
        });

        return await HostAzureFeatureSetService.RunTemporarilyEnabledAsync(ApplyAsync);
    }

    /// <summary>修改指定虚拟机中已查询设备的来宾模式，执行前重新核对设备归属和能力。</summary>
    /// <param name="vmId">目标虚拟机的稳定 GUID。</param>
    /// <param name="device">GetSettingsAsync 返回的设备；不接受自行构造的底层对象标识。</param>
    /// <param name="mode">要配置的来宾设备模式。</param>
    /// <returns>修改结果；设备已移除、归属不符或不支持此设置时失败。</returns>
    public static async Task<ApiResponse> SetDeviceModeAsync(
        Guid vmId, VmPcieDeviceSetting device, VmPcieGuestMode mode)
    {
        using var diagnosticScope = DiagnosticScope.Begin(vmId);
        if (vmId == Guid.Empty || device == null || !Enum.IsDefined(mode)) return ApiResponse.Fail(SR.Pcie_VmDeviceOrGuestModeInvalid, kind: ApiErrorKind.InvalidArgument);
        if (string.IsNullOrEmpty(device.WmiInstanceId))
            return ApiResponse.Fail(SR.Pcie_QueriedDeviceRequired, kind: ApiErrorKind.InvalidArgument);
        string requestedId = device.WmiInstanceId;

        Task<ApiResponse> ApplyAsync() => VmSettingsWriteLock.RunAsync(vmId, async () =>
        {
            var current = await GetSettingsAsync(vmId);
            if (!current.Success) return ApiResponse.FromFailure(current);
            var target = current.Data?.Devices.FirstOrDefault(item =>
                string.Equals(item.WmiInstanceId, requestedId, StringComparison.OrdinalIgnoreCase));
            if (target is null) return ApiResponse.Fail(SR.Pcie_DeviceNotOwnedByVm, kind: ApiErrorKind.Conflict);
            if (!target.GuestModeAvailable) return ApiResponse.Fail(SR.Pcie_GuestModeModifyUnsupported, kind: ApiErrorKind.Unsupported);
            var state = await VmConfigurationState.ReadAsync(vmId).ConfigureAwait(false);
            if (!state.HasData) return state.Success ? ApiResponse.Fail(SR.Common_VmNotLocated, kind: ApiErrorKind.NotFound)
                : ApiResponse.FromFailure(state);
            var condition = GetDeviceModeModificationCondition(target, state.Data.State, state.Data.Generation);
            if (!condition.CanModify) return condition.ToResponse();
            return await ModifyDeviceModeCoreAsync(target.WmiInstanceId, mode);
        });

        // 半虚拟化不依赖 AzureFeatureSet；只有标准 PCIe 仿真需要（先取宿主锁，再取 VM 写锁）。
        return mode == VmPcieGuestMode.Emulated
            ? await HostAzureFeatureSetService.RunTemporarilyEnabledAsync(ApplyAsync)
            : await ApplyAsync();
    }

    internal static Task<ApiResponse> SetDeviceModeAsync(
        string instanceId, VmPcieGuestMode mode)
    {
        Task<ApiResponse> ApplyAsync() => ModifyDeviceModeCoreAsync(instanceId, mode);
        return mode == VmPcieGuestMode.Emulated
            ? HostAzureFeatureSetService.RunTemporarilyEnabledAsync(ApplyAsync)
            : ApplyAsync();
    }

    private static Task<ApiResponse> ModifyDeviceModeCoreAsync(
        string instanceId, VmPcieGuestMode mode)
    {
        string escapedId = WmiApi.Escape(instanceId);
        return WmiApi.WithObjectAsync(
            $"SELECT * FROM Msvm_PciExpressSettingData WHERE InstanceID = '{escapedId}'",
            obj => obj["GuestPciExpressMode"] = (byte)mode,
            submitMethod: "ModifyResourceSettings",
            submitParamName: "ResourceSettings",
            wrapInArray: true,
            serviceWql: VsmsWql);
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

    private static Task<ApiResponse<string>> GetVssdInstanceIdAsync(Guid vmId)
        => WmiApi.QueryFirstAsync(
            $"SELECT InstanceID FROM Msvm_VirtualSystemSettingData " +
            $"WHERE {VmIdentity.SettingsPredicate(vmId)}",
            obj => WmiApi.PropStr(obj, "InstanceID"));

    internal static async Task<ApiResponse<VmPcieSettings>> GetSettingsAsync(string vmName)
    {
        var identity = await VmIdentity.ResolveAsync(vmName);
        return identity.HasData ? await GetSettingsAsync(identity.Data)
            : ApiResponse<VmPcieSettings>.FromFailure(identity);
    }

    internal static async Task<ApiResponse> SetSystemSettingsAsync(string vmName, bool enabled, ushort topology)
    {
        var identity = await VmIdentity.ResolveAsync(vmName);
        return identity.HasData ? await SetSystemSettingsAsync(identity.Data, enabled, topology)
            : ApiResponse.FromFailure(identity);
    }

    internal static async Task<ApiResponse> SetDeviceModeAsync(string vmName, VmPcieDeviceSetting device, VmPcieGuestMode mode)
    {
        var identity = await VmIdentity.ResolveAsync(vmName);
        return identity.HasData ? await SetDeviceModeAsync(identity.Data, device, mode)
            : ApiResponse.FromFailure(identity);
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
