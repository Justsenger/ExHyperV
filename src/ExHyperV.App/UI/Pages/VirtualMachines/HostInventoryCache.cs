using System.Collections.Concurrent;
using ExHyperV.Models;
using ExHyperV.Services;
using ExHyperV.Tools;

namespace ExHyperV.App.UI.Pages.VirtualMachines;

internal sealed record PcieInventory(PcieHostInfo Host, IReadOnlyDictionary<Guid, VmState> Owners,
    IReadOnlyDictionary<string, string?> BlockedControllers);

internal sealed class HostInventoryCache
{
    private readonly QueryCacheEntry<PcieInventory> pcie;
    private readonly QueryCacheEntry<IReadOnlyList<HostGpuInfo>> gpus;
    private readonly QueryCacheEntry<IReadOnlyDictionary<Guid, string>> switches;
    private readonly QueryCacheEntry<IReadOnlyDictionary<Guid, uint>> switchIovCapacities;

    public HostInventoryCache() : this(TimeProvider.System,
        ReadPcieAsync,
        () => CacheRead.DataAsync(HostGpuService.GetHostGpusAsync()),
        () => CacheRead.DataAsync(VmNetworkService.GetAvailableSwitchesAsync()),
        VmNetworkService.GetSwitchIovCapacitiesAsync) { }

    internal HostInventoryCache(TimeProvider clock,
        Func<Task<PcieInventory>> readPcie,
        Func<Task<IReadOnlyList<HostGpuInfo>>> readGpus,
        Func<Task<IReadOnlyDictionary<Guid, string>>> readSwitches,
        Func<Task<IReadOnlyDictionary<Guid, uint>>> readSwitchIovCapacities)
    {
        pcie = new(readPcie, clock);
        gpus = new(readGpus, clock);
        switches = new(readSwitches, clock);
        switchIovCapacities = new(readSwitchIovCapacities, clock);
    }

    public CacheSnapshot<PcieInventory>? TryGetPcie() => pcie.TryGet();
    public Task<PcieInventory> GetPcieAsync(bool forceRefresh, CancellationToken token) =>
        pcie.GetAsync(forceRefresh, token);
    public Task PreloadPcie(CancellationToken token = default) => GetPcieAsync(false, token);
    public void InvalidatePcie() => pcie.Invalidate();

    public CacheSnapshot<IReadOnlyList<HostGpuInfo>>? TryGetGpus() => gpus.TryGet();
    public Task<IReadOnlyList<HostGpuInfo>> GetGpusAsync(bool forceRefresh, CancellationToken token) =>
        gpus.GetAsync(forceRefresh, token);
    public Task PreloadGpus(CancellationToken token = default) => GetGpusAsync(false, token);
    public void InvalidateGpus() => gpus.Invalidate();

    public CacheSnapshot<IReadOnlyDictionary<Guid, string>>? TryGetSwitches() => switches.TryGet();
    public Task<IReadOnlyDictionary<Guid, string>> GetSwitchesAsync(bool forceRefresh, CancellationToken token) =>
        switches.GetAsync(forceRefresh, token);
    public Task PreloadSwitches(CancellationToken token = default) => GetSwitchesAsync(false, token);
    public void InvalidateSwitches() => switches.Invalidate();

    public CacheSnapshot<IReadOnlyDictionary<Guid, uint>>? TryGetSwitchIovCapacities() => switchIovCapacities.TryGet();
    public Task<IReadOnlyDictionary<Guid, uint>> GetSwitchIovCapacitiesAsync(bool forceRefresh, CancellationToken token) =>
        switchIovCapacities.GetAsync(forceRefresh, token);
    public Task PreloadSwitchIovCapacities(CancellationToken token = default) => GetSwitchIovCapacitiesAsync(false, token);
    public void InvalidateSwitchIovCapacities() => switchIovCapacities.Invalidate();

    private static async Task<PcieInventory> ReadPcieAsync()
    {
        var host = await CacheRead.DataAsync(HostPcieService.GetPCIeInfoAsync());
        var owners = new ConcurrentDictionary<Guid, VmState>();
        var options = new ParallelOptions { MaxDegreeOfParallelism = 4 };
        var ownerStates = Parallel.ForEachAsync(host.Devices.Select(d => d.Assignment.VirtualMachineId)
            .OfType<Guid>().Distinct(), options, async (id, _) =>
        {
            var state = await VmConfigurationState.ReadAsync(id);
            owners[id] = state.HasData ? state.Data.State : VmState.Unknown;
        });
        // A System or vendor-class multifunction device can also own a boot disk.
        var disks = HostPcieService.ReadControllerDisksAsync(host.Devices.Where(d => d.Assignment.Kind == PcieAssignmentKind.Host)
            .Select(d => d.InstanceId).ToArray());
        await Task.WhenAll(ownerStates, disks);
        var blocked = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        foreach (var (id, result) in await disks)
        {
            if (!result.HasData) blocked[id] = CoreErrorMessageResolver.ResolveError(result);
            else if (result.Data.Any(d => d.IsBoot || d.IsSystem)) blocked[id] = null;
        }
        return new(host, owners, blocked);
    }
}
