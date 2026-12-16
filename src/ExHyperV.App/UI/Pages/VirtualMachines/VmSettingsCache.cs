using System.Runtime.CompilerServices;
using ExHyperV.App.Backend;
using ExHyperV.Models;
using ExHyperV.Services;

namespace ExHyperV.App.UI.Pages.VirtualMachines;

internal sealed class SettingsDomain<T>(Func<IHyperVBackend, Guid, Task<T>> read, TimeSpan? freshness = null)
{
    internal TimeSpan? Freshness => freshness;
    internal SettingsDomain(Func<Guid, Task<T>> read) : this((_, id) => read(id)) { }

    internal Task<T> ReadAsync(IHyperVBackend backend, Guid id) => read(backend, id);
}

internal sealed record DeviceSettings<T>(T Items, VmConfigurationState Context);
internal sealed record SerialSettings(IReadOnlyList<VmSerialPort> Ports, string? Name, VmConfigurationState Context);

internal sealed class VmSettingsCache(TimeProvider? timeProvider = null)
{
    private sealed class Bucket
    {
        internal readonly Dictionary<(Guid VmId, object Domain), IQueryCacheEntry> Entries = [];
        internal readonly Dictionary<Guid, long> Access = [];
        internal readonly Dictionary<(Guid VmId, object Domain), long> Costs = [];
        internal readonly SemaphoreSlim Readers = new(4);
    }

    private readonly ConditionalWeakTable<IHyperVBackend, Bucket> entries = new();
    private static readonly TimeSpan IdleLimit = TimeSpan.FromMinutes(10);
    private const int MaxMachines = 8;
    private const long MaxBytes = 16 * 1024 * 1024;

    internal static readonly SettingsDomain<VmSettingsSnapshot<VmProcessorSettings>> Processor =
        new((backend, id) => CacheRead.DataAsync(backend.Settings.GetVmProcessorAsync(id, includePreviewSettings: true)));
    internal static readonly SettingsDomain<VmSettingsSnapshot<VmMemorySettings>> Memory =
        new((backend, id) => CacheRead.DataAsync(backend.Settings.GetVmMemorySettingsAsync(id)));
    internal static readonly SettingsDomain<VmMmioSettings> Mmio =
        new((backend, id) => CacheRead.DataAsync(backend.Settings.GetMmioSettingsAsync(id)));
    internal static readonly SettingsDomain<int?> MaxProcessors =
        new((backend, id) => backend.Settings.GetHostMaxVirtualCpuCountAsync(id));
    internal static readonly SettingsDomain<VmConfigurationState> Context =
        new((backend, id) => CacheRead.DataAsync(backend.Settings.ReadConfigurationStateAsync(id)));
    internal static readonly SettingsDomain<CpuAffinityService.AffinityState> Affinity =
        new((backend, id) => CacheRead.DataAsync(backend.Settings.ReadCpuAffinityAsync(id)), TimeSpan.FromSeconds(15));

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

    public CacheSnapshot<T>? TryGet<T>(Guid id, SettingsDomain<T> domain)
    {
        if (!entries.TryGetValue(AppBackend.Current, out var bucket)) return null;
        lock (bucket)
        {
            Trim(bucket, id);
            if (!bucket.Entries.TryGetValue((id, domain), out var entry)) return null;
            return ((QueryCacheEntry<T>)entry).TryGet();
        }
    }

    public void Touch(Guid id)
    {
        if (!entries.TryGetValue(AppBackend.Current, out var bucket)) return;
        lock (bucket)
        {
            Trim(bucket);
            if (bucket.Access.ContainsKey(id)) bucket.Access[id] = clock.GetTimestamp();
        }
    }

    public Task<T> LoadAsync<T>(Guid id, SettingsDomain<T> domain, CancellationToken token, bool forceRefresh = false)
    {
        token.ThrowIfCancellationRequested();
        var backend = AppBackend.Current;
        var bucket = entries.GetValue(backend, static _ => new());
        var key = (id, (object)domain);
        lock (bucket)
        {
            Trim(bucket);
            if (!forceRefresh || !bucket.Access.ContainsKey(id)) bucket.Access[id] = clock.GetTimestamp();
            if (!bucket.Entries.TryGetValue(key, out var entry))
            {
                entry = new QueryCacheEntry<T>(ReadAsync, clock, domain.Freshness);
                bucket.Entries.Add(key, entry);
                Trim(bucket, id);
            }
            return ((QueryCacheEntry<T>)entry).GetAsync(forceRefresh, token);

            async Task<T> ReadAsync()
            {
                await bucket.Readers.WaitAsync().ConfigureAwait(false);
                try
                {
                    lock (bucket) CheckCurrent();
                    var value = await domain.ReadAsync(backend, id).ConfigureAwait(false);
                    lock (bucket)
                    {
                        CheckCurrent();
                        bucket.Costs[key] = EstimateBytes(value);
                        Trim(bucket, id);
                    }
                    return value;
                }
                finally { bucket.Readers.Release(); }
            }

            void CheckCurrent()
            {
                if (!ReferenceEquals(bucket.Entries.GetValueOrDefault(key), entry))
                    throw new CacheInvalidatedException();
            }
        }
    }

    // Conservative per-record allowance, not a measurement of managed heap size.
    private static long EstimateBytes<T>(T value) => 8192L + 4096L * (value switch
    {
        DeviceSettings<List<VmStorageAttachment>> disks => disks.Items.Count,
        DeviceSettings<List<VmNetworkAdapter>> adapters => adapters.Items.Count,
        DeviceSettings<VmPcieSettings> pcie => pcie.Items.Devices.Count,
        SerialSettings serial => serial.Ports.Count,
        IReadOnlyList<VmGpuAssignment> gpus => gpus.Count,
        _ => 0
    });

    private void Trim(Bucket bucket, Guid? keep = null)
    {
        foreach (var pair in bucket.Access.ToArray())
            if (clock.GetElapsedTime(pair.Value) >= IdleLimit) RemoveVm(bucket, pair.Key);
        while (bucket.Access.Count > MaxMachines || bucket.Costs.Values.Sum() > MaxBytes)
        {
            var oldest = bucket.Access.Where(p => p.Key != keep).OrderBy(p => p.Value).Select(p => (Guid?)p.Key).FirstOrDefault();
            if (oldest == null) break; // One oversized active machine is released on the next access.
            RemoveVm(bucket, oldest.Value);
        }
    }

    public void Invalidate<T>(Guid id, SettingsDomain<T> domain)
    {
        if (entries.TryGetValue(AppBackend.Current, out var bucket))
            lock (bucket) Remove(bucket, (id, domain));
    }

    public void InvalidateCompute(Guid id)
    {
        if (!entries.TryGetValue(AppBackend.Current, out var bucket)) return;
        lock (bucket)
        {
            Remove(bucket, (id, Processor));
            Remove(bucket, (id, MaxProcessors));
            Remove(bucket, (id, Context));
            Remove(bucket, (id, Memory));
            Remove(bucket, (id, Mmio));
            Remove(bucket, (id, Affinity));
        }
    }

    public bool IsFresh<T>(Guid id, SettingsDomain<T> domain) => TryGet(id, domain) is { IsFresh: true };

    public void InvalidateVm(Guid vmId)
    {
        if (entries.TryGetValue(AppBackend.Current, out var bucket))
            lock (bucket) RemoveVm(bucket, vmId);
    }

    public void Retain(IReadOnlySet<Guid> activeVmIds)
    {
        if (!entries.TryGetValue(AppBackend.Current, out var bucket)) return;
        lock (bucket)
        {
            foreach (var id in bucket.Access.Keys.Where(id => !activeVmIds.Contains(id)).ToArray())
                RemoveVm(bucket, id);
            Trim(bucket);
        }
    }

    private static void RemoveVm(Bucket bucket, Guid id)
    {
        foreach (var key in bucket.Entries.Keys.Where(k => k.VmId == id).ToArray()) Remove(bucket, key);
        bucket.Access.Remove(id);
    }

    private static void Remove(Bucket bucket, (Guid VmId, object Domain) key)
    {
        bucket.Costs.Remove(key);
        if (bucket.Entries.Remove(key, out var entry)) entry.Retire();
    }
}
