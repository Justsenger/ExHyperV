using System.Runtime.InteropServices;
using ExHyperV.Models;
using ExHyperV.Services;

namespace ExHyperV.App.UI.Pages.Host;

internal enum HostOverviewSection
{
    Env,
    Cpu,
    Memory,
    Gpu,
    Npu,
    Storage,
    Network
}

internal readonly record struct HostTelemetryScope(
    bool IncludeProcessor,
    bool IncludeDevices,
    bool IncludeVmMemory,
    bool IncludeVmGpu,
    bool IncludeVmStorage,
    bool IncludeVmNetwork,
    bool IncludeNetworkRates = false,
    bool IncludeVmList = false)
{
    public bool RequiresVmQuery => IncludeVmList || IncludeVmMemory || IncludeVmGpu || IncludeVmStorage || IncludeVmNetwork;
}

internal sealed record HostRunningVmEntry(Guid VmId, string Name);

internal sealed record VmMemoryAllocationEntry(
    Guid VmId,
    string Name,
    double AllocatedGiB,
    bool? IsDynamic,
    int? PreferredNumaNode = null,
    long RemotePhysicalPages = 0,
    int? PressurePercent = null,
    long SmartPagingMiB = 0);

internal sealed record HostVmSummary(int Total, int Running, IReadOnlyList<VmMemoryAllocationEntry>? Allocations);

internal sealed record VmGpuAdapterTelemetry(
    string HostDeviceInstanceId,
    double? Gpu3dPct,
    double? GpuCopyPct,
    double? GpuEncPct,
    double? GpuDecPct,
    ulong? DedicatedMemoryUsedBytes,
    ulong? SharedMemoryUsedBytes,
    ulong? LocalMemoryUsedBytes,
    ulong? CommittedMemoryBytes,
    double? GpuComputePct = null,
    IReadOnlyDictionary<int, double>? NodePercentages = null);

internal sealed record VmGpuUsageEntry(
    Guid VmId,
    string Name,
    bool IsRunning,
    IReadOnlyList<string> AssignedDeviceInstanceIds,
    double? Gpu3dPct,
    double? GpuCopyPct,
    double? GpuEncPct,
    double? GpuDecPct,
    bool HasEngineInstance,
    ulong? DedicatedMemoryUsedBytes = null,
    ulong? SharedMemoryUsedBytes = null,
    ulong? LocalMemoryUsedBytes = null,
    ulong? CommittedMemoryBytes = null,
    IReadOnlyList<VmGpuAdapterTelemetry>? Adapters = null,
    double? GpuComputePct = null);

internal sealed record VmPassthroughDiskEntry(
    Guid VmId,
    string Name,
    int DiskNumber,
    double? ReadBytesPerSec,
    double? WriteBytesPerSec,
    long? ReadOpsPerSec,
    long? WriteOpsPerSec,
    long? QueueLength);

internal sealed record VmStorageDiskEntry(
    Guid VmId,
    string Name,
    bool IsRunning,
    bool IsPhysical,
    int? DiskNumber,
    string Path,
    long? ActualSizeBytes,
    double? ReadBytesPerSec,
    double? WriteBytesPerSec,
    long? ReadOpsPerSec,
    long? WriteOpsPerSec,
    long? QueueLength);

internal sealed record VmNetworkAdapterUsage(
    Guid DeviceId, string Name, Guid? SwitchId, string? SwitchName, bool? IsConnected, bool? IsLegacy,
    VlanOperationMode? VlanMode, int? AccessVlanId, int? NativeVlanId, IReadOnlyList<int> TrunkAllowedVlanIds,
    int? PvlanPrimaryId, PvlanMode? PvlanMode, IReadOnlyList<string> IpAddresses, string? IpAddressSource,
    ulong? SendBytesPerSec, ulong? ReceiveBytesPerSec);

internal sealed record VmNetworkUsageEntry(Guid VmId, string Name, VmState? State,
    IReadOnlyDictionary<Guid, VmNetworkAdapterUsage> Adapters, string? PortError);

internal sealed record HostNetworkReadings(IReadOnlyDictionary<Guid, NetworkThroughputReading> Adapters,
    IReadOnlyDictionary<Guid, NetworkThroughputReading> Switches);

internal sealed class NetworkRateHistory
{
    internal NetworkThroughputReading? Latest { get; private set; }
    internal Queue<NetworkThroughputSample?> Points { get; } = new();
    internal bool Observe(NetworkThroughputReading? reading)
    {
        if (reading == null || Latest != null && reading.Sample.ObservedAtUtc <= Latest.Sample.ObservedAtUtc) return false;
        Latest = reading;
        Points.Enqueue(reading.Sample.IsValid ? reading.Throughput : null);
        if (Points.Count > 60) Points.Dequeue();
        return true;
    }
    internal double Ceiling(ulong? linkSpeed) => Math.Max(Math.Max(125_000d, (linkSpeed ?? 0) / 8d),
        Points.Select(p => Math.Max(p?.BytesReceivedPerSec ?? 0, p?.BytesSentPerSec ?? 0)).DefaultIfEmpty().Max());
}

internal sealed class HostNetworkInventory(IReadOnlyList<SwitchInfo> switches, IReadOnlyList<SwitchUpstreamAdapter> physical,
    IReadOnlyDictionary<Guid, VmNetworkUsageEntry> vms, string? error, string? vmError)
{
    internal IReadOnlyList<SwitchInfo> Switches { get; } = switches;
    internal IReadOnlyDictionary<Guid, VmNetworkUsageEntry> Vms { get; } = vms;
    internal string? Error { get; } = error;
    internal string? VmError { get; } = vmError;
    internal IReadOnlyList<SwitchUpstreamAdapter> Interfaces { get; } = switches.SelectMany(s => s.HostPorts)
        .Concat(physical).Concat(switches.SelectMany(s => s.Uplinks)).DistinctBy(n => n.ConnectionId)
        .OrderBy(n => n.InterfaceIndex).ThenBy(n => n.ConnectionId).ToArray();

    internal IEnumerable<(VmNetworkUsageEntry Vm, VmNetworkAdapterUsage Port)> ConnectedPorts(Guid switchId) =>
        Vms.Values.SelectMany(vm => vm.Adapters.Values.Where(p => p.IsConnected == true && p.SwitchId == switchId)
            .Select(p => (vm, p)));

    internal bool Ready => Error == null && VmError == null && Vms.Values.All(vm => vm.PortError == null);
    internal bool EndpointsKnown => VmError == null && Vms.Values.All(v => v.PortError == null &&
        v.Adapters.Values.All(p => p.IsConnected.HasValue && (p.IsConnected == false || p.SwitchId.HasValue)));

    // Compare the facts used by the three views. Rates have their own update path.
    internal bool SameStructure(HostNetworkInventory? other) => other != null && Facts().SequenceEqual(other.Facts());

    private IEnumerable<object?> Facts()
    {
        yield return Error;
        yield return VmError;
        foreach (var n in Interfaces)
        {
            yield return (n.ConnectionId, n.Name, n.Description, n.IsManagementPort, n.InterfaceIndex, n.MediaKind, n.CanBridge);
            yield return (n.LinkUp, n.LinkSpeed, n.InterfaceMetric, n.HasDefaultRoute, n.DefaultRouteNextHop, n.EffectiveRouteMetric, n.IsPrimaryExit);
            yield return (n.ConnectionProfileName, n.InternetAccessKnown, n.HasInternetAccess, n.MacAddress, n.HasApipa);
            yield return string.Join(",", n.Ipv4Addresses);
            yield return string.Join(",", n.Ipv6Addresses);
        }
        foreach (var sw in Switches.OrderBy(s => s.Id))
        {
            yield return (sw.Id, sw.SwitchName, sw.SwitchKind, sw.SwitchType, sw.NatEngine, sw.StateError, sw.SubnetPrefix);
            yield return (sw.AllowManagementOS, sw.Upstream?.ConnectionId);
            yield return string.Join(",", sw.Uplinks.Select(n => n.ConnectionId).Order());
            yield return string.Join(",", sw.HostPorts.Select(n => n.ConnectionId).Order());
            yield return string.Join(",", sw.NatHostPortIds.Order());
        }
        foreach (var vm in Vms.Values.OrderBy(v => v.VmId))
        {
            yield return (vm.VmId, vm.Name, vm.State, vm.PortError);
            foreach (var p in vm.Adapters.Values.OrderBy(p => p.DeviceId))
            {
                yield return (p.DeviceId, p.Name, p.SwitchId, p.SwitchName, p.IsConnected, p.IsLegacy);
                yield return (p.VlanMode, p.AccessVlanId, p.NativeVlanId, p.PvlanPrimaryId, p.PvlanMode);
                yield return string.Join(",", p.TrunkAllowedVlanIds);
                yield return (p.IpAddressSource, string.Join(",", p.IpAddresses));
            }
        }
    }
}

internal sealed record HostMemoryUsage(double UsedGiB, double TotalGiB, double AvailableGiB, int Percent);

[Flags]
internal enum HostInventorySlices
{
    None = 0,
    Environment = 1 << 0,
    Compute = 1 << 1,
    Gpu = 1 << 2,
    Storage = 1 << 3,
    Network = 1 << 4,
    Settings = 1 << 5
}

internal sealed record HostInventorySnapshot
{
    public HostInventorySlices LoadedSlices { get; init; }
    public bool HasSlices(HostInventorySlices slices) => (LoadedSlices & slices) == slices;
    public string HostName { get; init; } = Environment.MachineName;
    public string OsCaption { get; init; } = string.Empty;
    public string CpuModel { get; init; } = string.Empty;
    public Architecture Arch { get; init; }
    public int LogicalProcessorCount { get; init; } = Math.Max(1, Environment.ProcessorCount);
    public double? TotalMemoryGiB { get; init; }
    public HostMemoryUsage? InitialMemory { get; init; }
    public IReadOnlyList<HostSystemInfoService.HostMemoryNodeUsage>? InitialMemoryNodes { get; init; }
    public string MemoryDisplaySpec { get; init; } = string.Empty;
    public bool CpuVirtOk { get; init; }
    public bool GpuPvSupported { get; init; }
    public bool IommuOk { get; init; }
    public HostIommuReason IommuReason { get; init; }
    public HostIovState? IovState { get; init; }
    public string? IovReadError { get; init; }
    public HostIovPendingKind IovPending { get; init; }
    public HyperVEnvironmentStatus? Diagnostics { get; init; }
    public HyperVSchedulerType RunningScheduler { get; init; } = HyperVSchedulerType.NotRunning;
    public HyperVSchedulerType ConfiguredScheduler { get; init; } = HyperVSchedulerType.Unreadable;
    public HyperVHostSettings? HostSettings { get; init; }
    public bool? NumaSpanningEnabled { get; init; }
    public bool? GpuRestrictionsRelaxed { get; init; }
    public bool? MultiPlaneOverlayEnabled { get; init; }
    public bool HardwareGpuSchedulingSupported { get; init; }
    public bool? HardwareGpuSchedulingEnabled { get; init; }
    public bool? OpenHclFromFileEnabled { get; init; }
    public HostVmSummary? VmSummary { get; init; }
    public IReadOnlyList<HostGpuInfo> Gpus { get; init; } = [];
    public IReadOnlyList<HostDiskInfo> Disks { get; init; } = [];
    public HostNetworkInventory? Network { get; init; }
}

internal sealed class HostLiveSample
{
    public bool HasDeviceTelemetry { get; init; }
    public double? CpuPercent { get; init; }
    public double? CpuFreqGHz { get; init; }
    public HostCpuThreadReport? CpuReport { get; init; }
    public HostMemoryUsage? Memory { get; init; }
    public IReadOnlyList<HostSystemInfoService.HostMemoryNodeUsage>? MemoryNodes { get; init; }
    public HostVmSummary? VmSummary { get; init; }
    public IReadOnlyList<HostRunningVmEntry>? RunningVms { get; init; }
    public IReadOnlyDictionary<int, HostDiskActivity> Disks { get; init; } = new Dictionary<int, HostDiskActivity>();
    public HostNetworkReadings? Network { get; init; }
    public IReadOnlyDictionary<string, HostGpuActivity> Gpus { get; init; } = new Dictionary<string, HostGpuActivity>();
    public IReadOnlyList<VmGpuUsageEntry>? VmGpus { get; init; }
    public IReadOnlyList<VmPassthroughDiskEntry>? VmStorage { get; init; }
    public IReadOnlyList<VmStorageDiskEntry>? VmStorageDisks { get; init; }
}
