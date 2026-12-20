using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using ExHyperV.App.Backend;
using ExHyperV.App.Localization;
using ExHyperV.Models;
using ExHyperV.Services;

namespace ExHyperV.App.UI.Pages.VirtualMachines;

internal sealed record PcieInventory(PcieHostInfo Host, IReadOnlyDictionary<Guid, VmState> Owners,
    IReadOnlyDictionary<string, string?> BlockedControllers)
{
    internal const string SpecialDiskMarker = "\u200BSpecialDisk";
}

internal sealed class HostInventoryCache
{
    private sealed class Entries(TimeProvider clock, Func<Task<PcieInventory>> readPcie,
        Func<Task<IReadOnlyList<HostGpuInfo>>> readGpus, Func<Task<IReadOnlyDictionary<Guid, string>>> readSwitches,
        Func<Task<IReadOnlyDictionary<Guid, uint>>> readSwitchIovCapacities)
    {
        internal QueryCacheEntry<PcieInventory> Pcie { get; } = new(readPcie, clock);
        internal QueryCacheEntry<IReadOnlyList<HostGpuInfo>> Gpus { get; } = new(readGpus, clock);
        internal QueryCacheEntry<IReadOnlyDictionary<Guid, string>> Switches { get; } = new(readSwitches, clock);
        internal QueryCacheEntry<IReadOnlyDictionary<Guid, uint>> SwitchIovCapacities { get; } = new(readSwitchIovCapacities, clock);
    }

    private sealed class ComputeInventory(IHyperVBackend backend)
    {
        private static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(5);
        internal readonly QueryCacheEntry<VmProcessorService.HostCapabilities> Capabilities =
            new(() => CacheRead.DataAsync(backend.Settings.GetHostCapabilitiesAsync()), TimeProvider.System, Lifetime);
        internal readonly QueryCacheEntry<IReadOnlyList<HostAffinityProcessor>> Processors =
            new(() => CacheRead.DataAsync(backend.Host.GetAffinityProcessorsAsync()), TimeProvider.System, Lifetime);
    }

    private readonly ConditionalWeakTable<IHyperVBackend, ComputeInventory> compute = new();
    private ComputeInventory Compute => compute.GetValue(AppBackend.Current, static backend => new(backend));
    public Task<VmProcessorService.HostCapabilities> GetCapabilitiesAsync(CancellationToken token) =>
        Compute.Capabilities.GetAsync(false, token);
    public Task<IReadOnlyList<HostAffinityProcessor>> GetProcessorsAsync(CancellationToken token) =>
        Compute.Processors.GetAsync(false, token);

    private readonly ConditionalWeakTable<IHyperVBackend, Entries> entries = new();
    private readonly Entries? fixedEntries;

    private Entries Current => fixedEntries ?? entries.GetValue(AppBackend.Current, static backend => new(TimeProvider.System,
        () => ReadPcieAsync(backend),
        () => CacheRead.DataAsync(backend.Host.GetHostGpusAsync()),
        () => CacheRead.DataAsync(backend.Host.GetAvailableSwitchesAsync()),
        backend.Host.GetSwitchIovCapacitiesAsync));

    public HostInventoryCache() { }

    internal HostInventoryCache(TimeProvider clock,
        Func<Task<PcieInventory>> readPcie,
        Func<Task<IReadOnlyList<HostGpuInfo>>> readGpus,
        Func<Task<IReadOnlyDictionary<Guid, string>>> readSwitches,
        Func<Task<IReadOnlyDictionary<Guid, uint>>> readSwitchIovCapacities)
    {
        fixedEntries = new(clock, readPcie, readGpus, readSwitches, readSwitchIovCapacities);
    }

    public CacheSnapshot<PcieInventory>? TryGetPcie() => Current.Pcie.TryGet();
    public Task<PcieInventory> GetPcieAsync(bool forceRefresh, CancellationToken token) =>
        Current.Pcie.GetAsync(forceRefresh, token);
    public Task PreloadPcie(CancellationToken token = default) => GetPcieAsync(false, token);
    public void InvalidatePcie() => Current.Pcie.Invalidate();

    public CacheSnapshot<IReadOnlyList<HostGpuInfo>>? TryGetGpus() => Current.Gpus.TryGet();
    public Task<IReadOnlyList<HostGpuInfo>> GetGpusAsync(bool forceRefresh, CancellationToken token) =>
        Current.Gpus.GetAsync(forceRefresh, token);
    public Task PreloadGpus(CancellationToken token = default) => GetGpusAsync(false, token);
    public void InvalidateGpus() => Current.Gpus.Invalidate();

    public CacheSnapshot<IReadOnlyDictionary<Guid, string>>? TryGetSwitches() => Current.Switches.TryGet();
    public Task<IReadOnlyDictionary<Guid, string>> GetSwitchesAsync(bool forceRefresh, CancellationToken token) =>
        Current.Switches.GetAsync(forceRefresh, token);
    public Task PreloadSwitches(CancellationToken token = default) => GetSwitchesAsync(false, token);
    public void InvalidateSwitches() => Current.Switches.Invalidate();

    public CacheSnapshot<IReadOnlyDictionary<Guid, uint>>? TryGetSwitchIovCapacities() => Current.SwitchIovCapacities.TryGet();
    public Task<IReadOnlyDictionary<Guid, uint>> GetSwitchIovCapacitiesAsync(bool forceRefresh, CancellationToken token) =>
        Current.SwitchIovCapacities.GetAsync(forceRefresh, token);
    public Task PreloadSwitchIovCapacities(CancellationToken token = default) => GetSwitchIovCapacitiesAsync(false, token);
    public void InvalidateSwitchIovCapacities() => Current.SwitchIovCapacities.Invalidate();

    public void InvalidateAll()
    {
        var current = Current;
        current.Pcie.Invalidate();
        current.Gpus.Invalidate();
        current.Switches.Invalidate();
        current.SwitchIovCapacities.Invalidate();
    }

    private static async Task<PcieInventory> ReadPcieAsync(IHyperVBackend backend)
    {
        var host = await CacheRead.DataAsync(backend.Host.GetPCIeInfoAsync());
        var owners = new ConcurrentDictionary<Guid, VmState>();
        var options = new ParallelOptions { MaxDegreeOfParallelism = 4 };
        var ownerStates = Parallel.ForEachAsync(host.Devices.Select(d => d.Assignment.VirtualMachineId)
            .OfType<Guid>().Distinct(), options, async (id, _) =>
        {
            var state = await backend.Settings.ReadConfigurationStateAsync(id);
            owners[id] = state.HasData ? state.Data.State : VmState.Unknown;
        });
        // A System or vendor-class multifunction device can also own a boot disk.
        var disks = backend.Host.ReadControllerDisksAsync(host.Devices.Where(d => d.Assignment.Kind == PcieAssignmentKind.Host)
            .Select(d => d.InstanceId).ToArray());
        await Task.WhenAll(ownerStates, disks);
        var blocked = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        foreach (var (id, result) in await disks)
        {
            if (!result.HasData) blocked[id] = CoreMessageResolver.PresentError(result).Summary;
            else if (result.Data.Any(d => d.IsBoot || d.IsSystem)) blocked[id] = null;
            else if (result.Data.Any(d => d.HasSpecialFiles)) blocked[id] = PcieInventory.SpecialDiskMarker;
        }
        return new(host, owners, blocked);
    }
}
