using ExHyperV.Models;
using ExHyperV.Services;

namespace ExHyperV.App.Backend;

internal interface IHostBackend
{
    Task<IHostCpuThreadMonitor> CreateCpuThreadMonitorAsync();
    IHostDeviceTelemetry CreateDeviceTelemetry();
    Task<BackendResult> DismountVhdxAsync(string imagePath);
    Task<BackendResult<List<HostDiskInfo>>> GetHostDisksAsync();
    Task<BackendResult<List<HostOpticalDriveInfo>>> GetHostOpticalDrivesAsync();
    Task<BackendResult> SetDefaultVirtualHardDiskPathAsync(string path);
    BackendResult<bool> GetAssignmentRestrictionsRelaxed();
    Task<BackendResult<IReadOnlyList<HostGpuInfo>>> GetHostGpusAsync();
    bool IsGpuPartitioningVersionSupported(int? buildNumber = null);
    BackendResult SetAssignmentRestrictionsRelaxed(bool relaxed);
    BackendResult<bool> IsMultiPlaneOverlayEnabled();
    BackendResult SetMultiPlaneOverlayEnabled(bool enabled);
    bool IsHardwareGpuSchedulingSupported(int? buildNumber = null);
    BackendResult<bool> IsHardwareGpuSchedulingEnabled();
    BackendResult SetHardwareGpuSchedulingEnabled(bool enabled);
    Task<BackendResult> SetDynamicMacAddressRangeAsync(string minimum, string maximum);
    IHostNetworkTelemetry CreateNetworkTelemetry();
    BackendResult<bool> IsNativeNvmeEnabled();
    bool IsNativeNvmeSupported(int? buildNumber = null);
    BackendResult SetNativeNvmeEnabled(bool enabled);
    bool IsFirmwareLoadFromFileEnabled();
    (bool Success, string Error) SetFirmwareLoadFromFileEnabled(bool enabled);
    Task<BackendResult<PcieHostInfo>> GetPCIeInfoAsync();
    Task<Dictionary<string, BackendResult<List<ControllerDisk>>>> ReadControllerDisksAsync(IReadOnlyCollection<string> controllerIds);
    System.Runtime.InteropServices.Architecture GetArchitecture();
    Task<BackendResult<IReadOnlyList<HostAffinityProcessor>>> GetAffinityProcessorsAsync();

    Task<BackendResult<IReadOnlyList<HostCpuGroupInfo>>> GetCpuGroupsAsync(CancellationToken cancellationToken = default);
    Task<BackendResult<HostCpuGroupInfo>> GetCpuGroupAsync(Guid groupId, CancellationToken cancellationToken = default);
    Task<BackendResult<HostCpuGroupInfo>> SetCpuGroupCapAsync(Guid groupId, uint cpuCap, string expectedRevision,
        CancellationToken cancellationToken = default);
    Task<BackendResult<HostCpuGroupInfo>> SetCpuGroupPriorityAsync(Guid groupId, uint priority, string expectedRevision,
        CancellationToken cancellationToken = default);
    Task<BackendResult<HostCpuGroupInfo>> SetCpuGroupIdleProcessorReserveAsync(Guid groupId, uint count, string expectedRevision,
        CancellationToken cancellationToken = default);
    Task<BackendResult<HostCpuGroupInfo>> SetCpuGroupRelativeWeightAsync(Guid groupId, uint weight, string expectedRevision,
        CancellationToken cancellationToken = default);

    BackendResult<HostIovState> GetIovState();
    BackendResult SetIovEnabled(bool enabled);
    bool IovRestartPending { get; }
    Task<string> GetMemoryDisplaySpecAsync();
    Task<string> GetProcessorDisplayNameAsync();
    Task<HostSystemInfoService.SystemInfo> GetSystemInfoAsync();
    (long AvailableMiB, long TotalMiB)? TryReadHostMemoryMiB();
    IReadOnlyList<HostSystemInfoService.HostMemoryNodeUsage> TryReadHostMemoryNodes();
    IReadOnlyDictionary<string, HostSystemInfoService.VmMemoryNodePlacement> TryReadVmMemoryNodePlacements();
    BackendResult<bool> GetVolumeAutoMountState();
    Task<BackendResult> SetVolumeAutoMountEnabledAsync(bool enabled);
    CpuCoreType GetCoreType(int coreId);
    Task<HyperVEnvironmentStatus> GetHyperVDiagnosticsAsync();
    Task<bool> IsIommuEnabledAsync();
    Task<bool> IsVirtualizationEnabledAsync();
    Task<BackendResult> SetHyperVEnabledAsync(bool enabled);
    Task<HyperVHostSettings?> GetHostSettingsAsync();
    Task<BackendResult> SetDefaultVirtualMachinePathAsync(string path);
    Task<BackendResult<bool>> GetNumaSpanningEnabledAsync();
    Task<BackendResult> SetNumaSpanningEnabledAsync(bool enabled);
    HyperVSchedulerType GetConfiguredSchedulerType();
    Task<HyperVSchedulerType> GetSchedulerTypeAsync();
    Task<BackendResult> SetSchedulerTypeAsync(HyperVSchedulerType type);
    Task CreateSwitchAsync(string name, SwitchMode mode, SwitchUpstreamAdapter? upstream);
    Task DeleteSwitchAsync(Guid switchId);
    Task<(List<SwitchInfo> Switches, List<SwitchUpstreamAdapter> PhysicalAdapters)> GetNetworkInfoAsync();
    Task RenameSwitchAsync(Guid switchId, string newName);
    Task UpdateSwitchConfigurationAsync(
        Guid switchId,
        SwitchMode mode,
        SwitchUpstreamAdapter? upstream,
        bool allowManagementOS);
    bool IsDefaultSwitch(string id);
    Task<BackendResult<IReadOnlyDictionary<Guid, string>>> GetAvailableSwitchesAsync();
    Task<IReadOnlyDictionary<Guid, uint>> GetSwitchIovCapacitiesAsync();
}
