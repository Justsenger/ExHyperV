using System.Collections.Concurrent;
using ExHyperV.Models;
using ExHyperV.Services;
using ExHyperV.Tools;

namespace ExHyperV.App.UI.Pages.VirtualMachines;

internal sealed class SettingsDomain<T>(Func<Guid, Task<T>> read)
{
    internal Task<T> ReadAsync(Guid id) => read(id);
}

internal sealed record DeviceSettings<T>(T Items, VmConfigurationState Context);
internal sealed record SerialSettings(IReadOnlyList<VmSerialPort> Ports, string? Name, VmConfigurationState Context);

internal sealed class VmSettingsCache(TimeProvider? timeProvider = null)
{
    private readonly ConcurrentDictionary<(Guid VmId, object Domain), IQueryCacheEntry> entries = new();
    private readonly TimeProvider clock = timeProvider ?? TimeProvider.System;

    internal static readonly SettingsDomain<IReadOnlyList<VmGpuAssignment>> GpuAssignments = new(async id =>
    {
        await using var query = new VmQueryService();
        return await CacheRead.DataAsync(new VmGpuService(query).GetVmGpuAssignmentsAsync(id));
    });
    internal static readonly SettingsDomain<DeviceSettings<List<VmStorageAttachment>>> StorageItems =
        new(id => WithContextAsync(id, VmStorageService.GetVmStorageItemsAsync(id)));
    internal static readonly SettingsDomain<DeviceSettings<List<VmNetworkAdapter>>> NetworkAdapters =
        new(id => WithContextAsync(id, VmNetworkService.GetNetworkAdaptersAsync(id, includeDynamicIps: false)));
    internal static readonly SettingsDomain<DeviceSettings<VmPcieSettings>> PcieSettings =
        new(id => WithContextAsync(id, VmPcieService.GetSettingsAsync(id)));
    internal static readonly SettingsDomain<SerialSettings> SerialPorts = new(async id =>
    {
        await using var query = new VmQueryService();
        var devices = WithContextAsync(id, VmSerialPortService.GetSerialPortsAsync(id));
        var identity = CacheRead.DataAsync(query.QueryAsync(new VmQueryRequest((VmQueryField[])[VmIdentityFields.Name], (Guid[])[id])));
        await Task.WhenAll(devices, identity);
        var name = identity.Result.VirtualMachines.First().Get(VmIdentityFields.Name).Value;
        return new(devices.Result.Items, name, devices.Result.Context);
    });
    internal static readonly SettingsDomain<DeviceSettings<VmVtpmInfo?>> VtpmState = new(async id =>
    {
        var context = await CacheRead.DataAsync(VmConfigurationState.ReadAsync(id));
        var info = context.Generation == 2 ? await CacheRead.DataAsync(VmSecurityService.GetVtpmStateAsync(id)) : null;
        return new(info, context);
    });

    private static async Task<DeviceSettings<T>> WithContextAsync<T>(Guid id, Task<ApiResponse<T>> devices)
    {
        var context = CacheRead.DataAsync(VmConfigurationState.ReadAsync(id));
        var items = CacheRead.DataAsync(devices);
        await Task.WhenAll(context, items);
        return new(items.Result, context.Result);
    }

    public CacheSnapshot<T>? TryGet<T>(Guid id, SettingsDomain<T> domain) =>
        entries.TryGetValue((id, domain), out var entry) ? ((QueryCacheEntry<T>)entry).TryGet() : null;

    public Task<T> LoadAsync<T>(Guid id, SettingsDomain<T> domain, CancellationToken token, bool forceRefresh = false)
    {
        var entry = (QueryCacheEntry<T>)entries.GetOrAdd((id, domain),
            _ => new QueryCacheEntry<T>(() => domain.ReadAsync(id), clock));
        return entry.GetAsync(forceRefresh, token);
    }

    public void Invalidate<T>(Guid id, SettingsDomain<T> domain) => Remove((id, domain));

    public void InvalidateVm(Guid vmId)
    {
        foreach (var key in entries.Keys)
            if (key.VmId == vmId) Remove(key);
    }

    public void Retain(IReadOnlySet<Guid> activeVmIds)
    {
        foreach (var key in entries.Keys)
            if (!activeVmIds.Contains(key.VmId)) Remove(key);
    }

    private void Remove((Guid VmId, object Domain) key)
    {
        if (entries.TryRemove(key, out var entry)) entry.Retire();
    }
}
