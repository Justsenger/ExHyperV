using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using ExHyperV.App.Backend;
using ExHyperV.Models;
using ExHyperV.Services;

namespace ExHyperV.App.UI.Pages.VirtualMachines;

internal sealed class SettingsDomain<T>(Func<IHyperVBackend, Guid, Task<T>> read)
{
    internal SettingsDomain(Func<Guid, Task<T>> read) : this((_, id) => read(id)) { }

    internal Task<T> ReadAsync(IHyperVBackend backend, Guid id) => read(backend, id);
}

internal sealed record DeviceSettings<T>(T Items, VmConfigurationState Context);
internal sealed record SerialSettings(IReadOnlyList<VmSerialPort> Ports, string? Name, VmConfigurationState Context);

internal sealed class VmSettingsCache(TimeProvider? timeProvider = null)
{
    private readonly ConditionalWeakTable<IHyperVBackend, ConcurrentDictionary<(Guid VmId, object Domain), IQueryCacheEntry>> entries = new();
    private readonly TimeProvider clock = timeProvider ?? TimeProvider.System;

    internal static readonly SettingsDomain<IReadOnlyList<VmGpuAssignment>> GpuAssignments = new(async (backend, id) =>
    {
        await using var query = backend.Query.CreateScope();
        return await CacheRead.DataAsync(backend.Settings.GetVmGpuAssignmentsAsync(query, id));
    });
    internal static readonly SettingsDomain<DeviceSettings<List<VmStorageAttachment>>> StorageItems =
        new((backend, id) => WithContextAsync(backend.Settings, id, backend.Settings.GetVmStorageItemsAsync(id)));
    internal static readonly SettingsDomain<DeviceSettings<List<VmNetworkAdapter>>> NetworkAdapters =
        new((backend, id) => WithContextAsync(backend.Settings, id, backend.Settings.GetNetworkAdaptersAsync(id, includeDynamicIps: false)));
    internal static readonly SettingsDomain<DeviceSettings<VmPcieSettings>> PcieSettings =
        new((backend, id) => WithContextAsync(backend.Settings, id, backend.Settings.GetPcieSettingsAsync(id)));
    internal static readonly SettingsDomain<SerialSettings> SerialPorts = new(async (backend, id) =>
    {
        await using var query = backend.Query.CreateScope();
        var devices = WithContextAsync(backend.Settings, id, backend.Settings.GetSerialPortsAsync(id));
        var identity = CacheRead.DataAsync(query.QueryAsync(new VmQueryRequest((VmQueryField[])[VmIdentityFields.Name], (Guid[])[id])));
        await Task.WhenAll(devices, identity);
        var name = identity.Result.VirtualMachines.First().Get(VmIdentityFields.Name).Value;
        return new(devices.Result.Items, name, devices.Result.Context);
    });
    internal static readonly SettingsDomain<DeviceSettings<VmVtpmInfo?>> VtpmState = new(async (backend, id) =>
    {
        var context = await CacheRead.DataAsync(backend.Settings.ReadConfigurationStateAsync(id));
        var info = context.Generation == 2 ? await CacheRead.DataAsync(backend.Settings.GetVtpmStateAsync(id)) : null;
        return new(info, context);
    });

    private static async Task<DeviceSettings<T>> WithContextAsync<T>(IVmSettingsBackend settings, Guid id, Task<BackendResult<T>> devices)
    {
        var context = CacheRead.DataAsync(settings.ReadConfigurationStateAsync(id));
        var items = CacheRead.DataAsync(devices);
        await Task.WhenAll(context, items);
        return new(items.Result, context.Result);
    }

    public CacheSnapshot<T>? TryGet<T>(Guid id, SettingsDomain<T> domain) =>
        entries.TryGetValue(AppBackend.Current, out var current) && current.TryGetValue((id, domain), out var entry)
            ? ((QueryCacheEntry<T>)entry).TryGet() : null;

    public Task<T> LoadAsync<T>(Guid id, SettingsDomain<T> domain, CancellationToken token, bool forceRefresh = false)
    {
        var backend = AppBackend.Current;
        var entry = (QueryCacheEntry<T>)entries.GetOrCreateValue(backend).GetOrAdd((id, domain),
            _ => new QueryCacheEntry<T>(() => domain.ReadAsync(backend, id), clock));
        return entry.GetAsync(forceRefresh, token);
    }

    public void Invalidate<T>(Guid id, SettingsDomain<T> domain)
    {
        if (entries.TryGetValue(AppBackend.Current, out var current)) Remove(current, (id, domain));
    }

    public void InvalidateVm(Guid vmId)
    {
        if (!entries.TryGetValue(AppBackend.Current, out var current)) return;
        foreach (var key in current.Keys)
            if (key.VmId == vmId) Remove(current, key);
    }

    public void Retain(IReadOnlySet<Guid> activeVmIds)
    {
        if (!entries.TryGetValue(AppBackend.Current, out var current)) return;
        foreach (var key in current.Keys)
            if (!activeVmIds.Contains(key.VmId)) Remove(current, key);
    }

    private static void Remove(ConcurrentDictionary<(Guid VmId, object Domain), IQueryCacheEntry> current, (Guid VmId, object Domain) key)
    {
        if (current.TryRemove(key, out var entry)) entry.Retire();
    }
}
