using ExHyperV.Models;
using ExHyperV.Services;

namespace ExHyperV.App.Backend.Local;

internal sealed class LocalHostBackend : IHostBackend
{
    public Task<IHostCpuThreadMonitor> CreateCpuThreadMonitorAsync() =>
        BackendMapping.RunAsync<IHostCpuThreadMonitor>(async () =>
            new LocalHostCpuThreadMonitor(await HostCpuThreadMonitorService.CreateAsync().ConfigureAwait(false)));

    public IHostDeviceTelemetry CreateDeviceTelemetry() =>
        BackendMapping.Run(() => new LocalHostDeviceTelemetry(new HostDeviceTelemetryService()));

    public Task<BackendResult> DismountVhdxAsync(string imagePath) =>
        BackendMapping.MapAsync(() => HostDiskService.DismountVhdxAsync(imagePath));

    public Task<BackendResult<List<HostDiskInfo>>> GetHostDisksAsync() =>
        BackendMapping.MapAsync(() => HostDiskService.GetHostDisksAsync());

    public Task<BackendResult<List<HostOpticalDriveInfo>>> GetHostOpticalDrivesAsync() =>
        BackendMapping.MapAsync(() => HostDiskService.GetHostOpticalDrivesAsync());

    public Task<BackendResult> SetDefaultVirtualHardDiskPathAsync(string path) =>
        BackendMapping.MapAsync(() => HostDiskService.SetDefaultVirtualHardDiskPathAsync(path));

    public BackendResult<bool> GetAssignmentRestrictionsRelaxed() =>
        BackendMapping.Map(() => HostGpuService.GetAssignmentRestrictionsRelaxed());

    public Task<BackendResult<IReadOnlyList<HostGpuInfo>>> GetHostGpusAsync() =>
        BackendMapping.MapAsync(() => HostGpuService.GetHostGpusAsync());

    public bool IsGpuPartitioningVersionSupported(int? buildNumber = null) =>
        BackendMapping.Run(() => HostGpuService.IsGpuPartitioningVersionSupported(buildNumber));

    public BackendResult SetAssignmentRestrictionsRelaxed(bool relaxed) =>
        BackendMapping.Map(() => HostGpuService.SetAssignmentRestrictionsRelaxed(relaxed));

    public BackendResult<bool> IsMultiPlaneOverlayEnabled() =>
        BackendMapping.Map(() => HostGpuService.IsMultiPlaneOverlayEnabled());

    public BackendResult SetMultiPlaneOverlayEnabled(bool enabled) =>
        BackendMapping.Map(() => HostGpuService.SetMultiPlaneOverlayEnabled(enabled));

    public bool IsHardwareGpuSchedulingSupported(int? buildNumber = null) =>
        BackendMapping.Run(() => HostGpuService.IsHardwareGpuSchedulingSupported(buildNumber));

    public BackendResult<bool> IsHardwareGpuSchedulingEnabled() =>
        BackendMapping.Map(() => HostGpuService.IsHardwareGpuSchedulingEnabled());

    public BackendResult SetHardwareGpuSchedulingEnabled(bool enabled) =>
        BackendMapping.Map(() => HostGpuService.SetHardwareGpuSchedulingEnabled(enabled));

    public Task<BackendResult> SetDynamicMacAddressRangeAsync(string minimum, string maximum) =>
        BackendMapping.MapAsync(() => HostNetworkService.SetDynamicMacAddressRangeAsync(minimum, maximum));

    public IHostNetworkTelemetry CreateNetworkTelemetry() =>
        BackendMapping.Run(() => new LocalHostNetworkTelemetry(new HostNetworkTelemetryService()));

    public bool IsFirmwareLoadFromFileEnabled() =>
        BackendMapping.Run(() => HostOpenHclService.IsFirmwareLoadFromFileEnabled());

    public (bool Success, string Error) SetFirmwareLoadFromFileEnabled(bool enabled) =>
        BackendMapping.Run(() => HostOpenHclService.SetFirmwareLoadFromFileEnabled(enabled));

    public Task<BackendResult<PcieHostInfo>> GetPCIeInfoAsync() =>
        BackendMapping.MapAsync(() => HostPcieService.GetPCIeInfoAsync());

    public async Task<Dictionary<string, BackendResult<List<ControllerDisk>>>> ReadControllerDisksAsync(IReadOnlyCollection<string> controllerIds) =>
        (await BackendMapping.RunAsync(() => HostPcieService.ReadControllerDisksAsync(controllerIds)).ConfigureAwait(false))
            .ToDictionary(pair => pair.Key, pair => pair.Value.FromCore(), StringComparer.OrdinalIgnoreCase);

    public System.Runtime.InteropServices.Architecture GetArchitecture() =>
        BackendMapping.Run(() => HostProcessorPlatformService.GetArchitecture());

    public Task<BackendResult<IReadOnlyList<HostAffinityProcessor>>> GetAffinityProcessorsAsync() =>
        BackendMapping.MapAsync(() => HostProcessorService.GetAffinityProcessorsAsync());

    public Task<BackendResult<IReadOnlyList<HostCpuGroupInfo>>> GetCpuGroupsAsync(CancellationToken cancellationToken = default) =>
        BackendMapping.MapAsync(() => HostCpuGroupService.GetAllAsync(cancellationToken));

    public Task<BackendResult<HostCpuGroupInfo>> GetCpuGroupAsync(Guid groupId, CancellationToken cancellationToken = default) =>
        BackendMapping.MapAsync(() => HostCpuGroupService.GetAsync(groupId, cancellationToken));

    public Task<BackendResult<HostCpuGroupInfo>> SetCpuGroupCapAsync(Guid groupId, uint cpuCap, string expectedRevision,
        CancellationToken cancellationToken = default) =>
        BackendMapping.MapAsync(() => HostCpuGroupService.SetCpuCapAsync(groupId, cpuCap, expectedRevision, cancellationToken));

    public Task<BackendResult<HostCpuGroupInfo>> SetCpuGroupPriorityAsync(Guid groupId, uint priority, string expectedRevision,
        CancellationToken cancellationToken = default) =>
        BackendMapping.MapAsync(() => HostCpuGroupService.SetPriorityAsync(groupId, priority, expectedRevision, cancellationToken));

    public Task<BackendResult<HostCpuGroupInfo>> SetCpuGroupIdleProcessorReserveAsync(Guid groupId, uint count, string expectedRevision,
        CancellationToken cancellationToken = default) =>
        BackendMapping.MapAsync(() => HostCpuGroupService.SetIdleProcessorReserveAsync(groupId, count, expectedRevision, cancellationToken));

    public Task<BackendResult<HostCpuGroupInfo>> SetCpuGroupRelativeWeightAsync(Guid groupId, uint weight, string expectedRevision,
        CancellationToken cancellationToken = default) =>
        BackendMapping.MapAsync(() => HostCpuGroupService.SetRelativeWeightAsync(groupId, weight, expectedRevision, cancellationToken));

    private int initialIovState = -1;
    private volatile int iovPendingKind;

    public BackendResult<HostIovState> GetIovState()
    {
        var result = BackendMapping.Map(HostProductTypeService.GetIovState);
        if (result.HasData && result.Data is HostIovState.Disabled or HostIovState.EnabledViaRegistry or HostIovState.EnabledViaBcd)
            Interlocked.CompareExchange(ref initialIovState, result.Data == HostIovState.Disabled ? 0 : 1, -1);
        return result;
    }

    public BackendResult SetIovEnabled(bool enabled)
    {
        var result = BackendMapping.Map(() => HostProductTypeService.SetIovEnabled(enabled));
        if (result.Success)
        {
            int initial = Volatile.Read(ref initialIovState);
            iovPendingKind = initial >= 0 && (enabled ? 1 : 0) == initial
                ? (int)HostIovPendingKind.None
                : (int)(enabled ? HostIovPendingKind.Enable : HostIovPendingKind.Disable);
        }
        return result;
    }

    public HostIovPendingKind ResolveIovPending(HostIovState? state, bool iommuAvailable) =>
        BackendMapping.Run(() => HostProductTypeService.ResolveIovPending(
            state,
            HostProductTypeService.TryGetIovRuntimeActive(iommuAvailable),
            (HostIovPendingKind)iovPendingKind));

    public Task<string> GetMemoryDisplaySpecAsync() =>
        BackendMapping.RunAsync(() => HostSystemInfoService.GetMemoryDisplaySpecAsync());

    public Task<string> GetProcessorDisplayNameAsync() =>
        BackendMapping.RunAsync(() => HostSystemInfoService.GetProcessorDisplayNameAsync());

    public Task<HostSystemInfoService.SystemInfo> GetSystemInfoAsync() =>
        BackendMapping.RunAsync(() => HostSystemInfoService.GetSystemInfoAsync());

    public (long AvailableMiB, long TotalMiB)? TryReadHostMemoryMiB() =>
        BackendMapping.Run(() => HostSystemInfoService.TryReadHostMemoryMiB());

    public IReadOnlyList<HostSystemInfoService.HostMemoryNodeUsage> TryReadHostMemoryNodes() =>
        BackendMapping.Run(() => HostSystemInfoService.TryReadHostMemoryNodes());

    public IReadOnlyDictionary<string, HostSystemInfoService.VmMemoryNodePlacement> TryReadVmMemoryNodePlacements() =>
        BackendMapping.Run(() => HostSystemInfoService.TryReadVmMemoryNodePlacements());

    public CpuCoreType GetCoreType(int coreId) =>
        BackendMapping.Run(() => HyperVCpuMonitorService.GetCoreType(coreId));

    public Task<HyperVEnvironmentStatus> GetHyperVDiagnosticsAsync() =>
        BackendMapping.RunAsync(() => HyperVHostService.GetHyperVDiagnosticsAsync());

    public Task<HostIommuStatus> GetIommuStatusAsync() =>
        BackendMapping.RunAsync(() => HyperVHostService.GetIommuStatusAsync());

    public Task<bool> IsIommuEnabledAsync() =>
        BackendMapping.RunAsync(() => HyperVHostService.IsIommuEnabledAsync());

    public Task<bool> IsVirtualizationEnabledAsync() =>
        BackendMapping.RunAsync(() => HyperVHostService.IsVirtualizationEnabledAsync());

    public Task<BackendResult> SetHyperVEnabledAsync(bool enabled) =>
        BackendMapping.MapAsync(() => HyperVHostService.SetHyperVEnabledAsync(enabled));

    public Task<HyperVHostSettings?> GetHostSettingsAsync() =>
        BackendMapping.RunAsync(() => HyperVHostSettingsService.GetAsync());

    public Task<BackendResult> SetDefaultVirtualMachinePathAsync(string path) =>
        BackendMapping.MapAsync(() => HyperVHostSettingsService.SetDefaultVirtualMachinePathAsync(path));

    public Task<BackendResult<bool>> GetNumaSpanningEnabledAsync() =>
        BackendMapping.MapAsync(() => HyperVNumaService.GetNumaSpanningEnabledAsync());

    public Task<BackendResult> SetNumaSpanningEnabledAsync(bool enabled) =>
        BackendMapping.MapAsync(() => HyperVNumaService.SetNumaSpanningEnabledAsync(enabled));

    public HyperVSchedulerType GetConfiguredSchedulerType() =>
        BackendMapping.Run(() => HyperVSchedulerService.GetConfiguredSchedulerType());

    public Task<HyperVSchedulerType> GetSchedulerTypeAsync() =>
        BackendMapping.RunAsync(() => HyperVSchedulerService.GetSchedulerTypeAsync());

    public Task<BackendResult> SetSchedulerTypeAsync(HyperVSchedulerType type) =>
        BackendMapping.MapAsync(() => HyperVSchedulerService.SetSchedulerTypeAsync(type));

    public Task CreateSwitchAsync(string name, SwitchMode mode, SwitchUpstreamAdapter? upstream) =>
        BackendMapping.RunAsync(() => HyperVSwitchService.CreateSwitchAsync(name, mode, upstream));

    public Task DeleteSwitchAsync(Guid switchId) =>
        BackendMapping.RunAsync(() => HyperVSwitchService.DeleteSwitchAsync(switchId));

    public Task<(List<SwitchInfo> Switches, List<SwitchUpstreamAdapter> PhysicalAdapters)> GetNetworkInfoAsync() =>
        BackendMapping.RunAsync(() => HyperVSwitchService.GetNetworkInfoAsync());

    public Task RenameSwitchAsync(Guid switchId, string newName) =>
        BackendMapping.RunAsync(() => HyperVSwitchService.RenameSwitchAsync(switchId, newName));

    public Task UpdateSwitchConfigurationAsync(
        Guid switchId,
        SwitchMode mode,
        SwitchUpstreamAdapter? upstream,
        bool allowManagementOS) =>
        BackendMapping.RunAsync(() => HyperVSwitchService.UpdateSwitchConfigurationAsync(switchId, mode, upstream, allowManagementOS));

    public bool IsDefaultSwitch(string id) =>
        BackendMapping.Run(() => SwitchConfigurationRules.IsDefaultSwitch(id));

    public Task<BackendResult<IReadOnlyDictionary<Guid, string>>> GetAvailableSwitchesAsync() =>
        BackendMapping.MapAsync(() => VmNetworkService.GetAvailableSwitchesAsync());

    public Task<IReadOnlyDictionary<Guid, uint>> GetSwitchIovCapacitiesAsync() =>
        BackendMapping.RunAsync(() => VmNetworkService.GetSwitchIovCapacitiesAsync());
}
