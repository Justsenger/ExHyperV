using ExHyperV.Models;
using ExHyperV.Tools;

namespace ExHyperV.Services
{
    public partial class VmQueryService
    {
        private PdhCounterSlot _gpuEngineSlot, _gpuMemDedSlot, _gpuMemSharedSlot, _gpuMemLocalSlot, _gpuMemCommittedSlot;
        private bool _gpuMemoryAttached;
        private readonly GpuEngineOccurrences _gpuOccurrences = new();
        private Dictionary<string, GpuRawBaseline>? _gpuRawBaselines;

        private readonly record struct GpuRawBaseline(PdhRawCounter Raw, Guid VmId, int Pid, string? CreationDate, ulong Generation);

        private async Task<Dictionary<Guid, GpuUsageData>> SampleGpuPerformanceNativeAsync(List<VmInstance> gpuVms,
            Dictionary<Guid, GpuUsageData> results, DateTimeOffset observedAt, bool includeMemory, bool includePerAdapter,
            Func<(uint High, uint Low), string?> resolveDevice, Func<Guid, Dictionary<string, GpuAdapterUsageData>> getAdapters)
        {
            PrepareGpuBatch(includeMemory, out bool engine, out bool memory, out uint? memoryFailure);
            if (!engine && !memory && memoryFailure == null)
            {
                SetGpuSampleFailure(results, gpuVms, observedAt, PerformanceSampleState.Unsupported, SR.Query_GpuEngineCountersUnavailable);
                return results;
            }
            if (await QueryGpuOwnersAsync(gpuVms, results, observedAt).ConfigureAwait(false) is not { } owners
                || owners.ByVm.Count == 0)
            {
                _gpuRawBaselines?.Clear();
                _gpuOccurrences.Clear();
                return results;
            }
            if (!_gpuPdhBatch!.Collect(out uint status))
            {
                ResetGpuBatch();
                SetGpuSampleFailure(results, gpuVms, observedAt, PerformanceSampleState.Failed, SR.Query_GpuCounterCollectFailed(status));
                return results;
            }
            var validPids = GpuPerformanceCounterParser.BuildUniquePidMap(owners.ByVm);
            if (engine)
                SampleGpuEngines(results, observedAt, owners.ByVm, validPids, owners.Identities, resolveDevice, getAdapters);
            else
            {
                foreach (var vm in owners.ByVm.Keys)
                {
                    var data = results[vm];
                    data.EnginePresenceSample = data.Sample = new(PerformanceSampleState.Unsupported, observedAt, SR.Query_GpuEngineCountersUnavailable);
                    results[vm] = data;
                }
            }
            if (includeMemory)
                SampleGpuMemory(results, observedAt, owners.ByVm, validPids, memory, memoryFailure, includePerAdapter, resolveDevice, getAdapters);
            return results;
        }

        private void SampleGpuMemory(Dictionary<Guid, GpuUsageData> results, DateTimeOffset observedAt,
            Dictionary<Guid, int[]> validMemoryPids, Dictionary<int, Guid>? validPidToVm, bool hasMemoryCategory,
            uint? memoryFailure, bool includePerAdapter, Func<(uint High, uint Low), string?> ResolveDeviceKey,
            Func<Guid, Dictionary<string, GpuAdapterUsageData>> GetVmAdapters)
        {
            if (!hasMemoryCategory)
            {
                var unsupportedMem = memoryFailure is uint failure
                    ? new PerformanceSampleInfo(PerformanceSampleState.Failed, observedAt, SR.Common_GpuProcessMemoryCounterAddFailed(failure))
                    : new PerformanceSampleInfo(PerformanceSampleState.Unsupported, observedAt, SR.Query_GpuMemoryCountersUnavailable);
                foreach (var vmId in validMemoryPids.Keys)
                {
                    var d = results[vmId];
                    d.MemorySample = unsupportedMem;
                    results[vmId] = d;
                }
            }
            else
            {
                try
                {
                    Dictionary<Guid, VmGpuMemorySnapshot> memSnapshots;
                    Dictionary<(Guid VmId, (uint High, uint Low) Luid), VmGpuMemorySnapshot> memByLuid;
                    if (_useNativeBatch)
                        GpuPerformanceCounterParser.AccumulateProcessMemoryFromPdh(_gpuPdhBatch!, _gpuMemDedSlot,
                            _gpuMemSharedSlot, _gpuMemLocalSlot, _gpuMemCommittedSlot, validPidToVm!, includePerAdapter,
                            out memSnapshots, out memByLuid);
                    else
                        (memSnapshots, memByLuid) = GpuPerformanceCounterParser.ReadVmGpuMemorySnapshotsWithLuid(validMemoryPids, _counterCategoryExists);
                    if (includePerAdapter)
                    {
                        foreach (var (key, snapshot) in memByLuid)
                        {
                            if (ResolveDeviceKey(key.Luid) is not { } device) continue;
                            var adapters = GetVmAdapters(key.VmId);
                            var usage = adapters.GetValueOrDefault(device);
                            usage.DedicatedMemoryUsedBytes += snapshot.DedicatedBytes;
                            usage.SharedMemoryUsedBytes += snapshot.SharedBytes;
                            usage.LocalMemoryUsedBytes += snapshot.LocalBytes;
                            usage.CommittedMemoryBytes += snapshot.CommittedBytes;
                            adapters[device] = usage;
                        }
                    }
                    var validMemSample = new PerformanceSampleInfo(PerformanceSampleState.Valid, observedAt);
                    foreach (var vmId in validMemoryPids.Keys)
                    {
                        var d = results[vmId];
                        if (memSnapshots.TryGetValue(vmId, out var mem))
                        {
                            d.DedicatedMemoryUsedBytes = mem.DedicatedBytes;
                            d.SharedMemoryUsedBytes = mem.SharedBytes;
                            d.LocalMemoryUsedBytes = mem.LocalBytes;
                            d.CommittedMemoryBytes = mem.CommittedBytes;
                        }
                        if (includePerAdapter) d.ByDeviceId = GetVmAdapters(vmId);
                        d.MemorySample = validMemSample;
                        results[vmId] = d;
                    }
                }
                catch (Exception ex)
                {
                    var failedMem = new PerformanceSampleInfo(PerformanceSampleState.Failed, observedAt, ex.Message);
                    foreach (var vmId in validMemoryPids.Keys)
                    {
                        var d = results[vmId];
                        d.MemorySample = failedMem;
                        results[vmId] = d;
                    }
                }
            }
        }

        private void PrepareGpuBatch(bool includeMemory, out bool engine, out bool memory, out uint? memoryFailure)
        {
            if (_gpuPdhBatch == null)
            {
                _gpuPdhBatch = new();
                _gpuEngineSlot = _gpuPdhBatch.AddEnglishCounter(@"\GPU Engine(*)\Utilization Percentage");
                if (_gpuEngineSlot.State == PdhAddCounterState.Failed)
                {
                    uint status = _gpuEngineSlot.Status;
                    ResetGpuBatch();
                    throw new InvalidOperationException(SR.Query_GpuEngineCounterAddFailed(status));
                }
            }
            engine = _gpuEngineSlot.IsAdded;
            memory = false;
            memoryFailure = null;
            if (!includeMemory) return;
            if (!_gpuMemoryAttached)
            {
                Attach(ref _gpuMemDedSlot, GpuPerformanceCounterParser.DedicatedMemoryPath);
                Attach(ref _gpuMemSharedSlot, GpuPerformanceCounterParser.SharedMemoryPath);
                Attach(ref _gpuMemLocalSlot, GpuPerformanceCounterParser.LocalMemoryPath);
                Attach(ref _gpuMemCommittedSlot, GpuPerformanceCounterParser.CommittedMemoryPath);
                _gpuMemoryAttached = _gpuMemDedSlot.State != PdhAddCounterState.Failed
                    && _gpuMemSharedSlot.State != PdhAddCounterState.Failed && _gpuMemLocalSlot.State != PdhAddCounterState.Failed
                    && _gpuMemCommittedSlot.State != PdhAddCounterState.Failed;
            }
            if (!_gpuMemoryAttached)
            {
                memoryFailure = new[] { _gpuMemDedSlot, _gpuMemSharedSlot, _gpuMemLocalSlot, _gpuMemCommittedSlot }
                    .First(slot => slot.State == PdhAddCounterState.Failed).Status;
            }
            memory = _gpuMemoryAttached && (_gpuMemDedSlot.IsAdded || _gpuMemSharedSlot.IsAdded
                || _gpuMemLocalSlot.IsAdded || _gpuMemCommittedSlot.IsAdded);

            void Attach(ref PdhCounterSlot slot, string path)
            {
                if (slot.State is PdhAddCounterState.None or PdhAddCounterState.Failed)
                    slot = _gpuPdhBatch.AddEnglishCounter(path);
            }
        }

        private void ResetGpuBatch()
        {
            _gpuPdhBatch?.Dispose();
            _gpuPdhBatch = null;
            _gpuMemoryAttached = false;
            _gpuMemDedSlot = _gpuMemSharedSlot = _gpuMemLocalSlot = _gpuMemCommittedSlot = default;
            _gpuRawBaselines?.Clear();
            _gpuOccurrences.Clear();
        }

        private void SampleGpuEngines(Dictionary<Guid, GpuUsageData> results, DateTimeOffset observedAt,
            Dictionary<Guid, int[]> targets, Dictionary<int, Guid> owners,
            Dictionary<int, (int Count, string? CreationDate)> identities,
            Func<(uint High, uint Low), string?> resolveDevice, Func<Guid, Dictionary<string, GpuAdapterUsageData>> getAdapters)
        {
            var states = targets.Keys.ToDictionary(id => id, _ => new GpuEngineSample());
            var baselines = _gpuRawBaselines ??= new(StringComparer.OrdinalIgnoreCase);
            ulong generation = ++_gpuSampleGeneration;
            if (!_gpuPdhBatch!.TryForEachRawItem(_gpuEngineSlot.Handle, ref generation, Visit, out uint status))
            {
                baselines.Clear();
                _gpuOccurrences.Clear();
                foreach (var vm in targets.Keys)
                {
                    var data = results[vm];
                    data.EnginePresenceSample = data.Sample = new(PerformanceSampleState.Failed, observedAt,
                        SR.Query_GpuEngineCounterReadFailed(status));
                    results[vm] = data;
                }
                return;
            }

            _gpuOccurrences.Prune(generation);
            var stale = _staleGpuKeys ??= [];
            foreach (var (key, entry) in baselines)
                if (entry.Generation != generation || entry.VmId == Guid.Empty || states[entry.VmId].HasDuplicate
                    || states[entry.VmId].IdentityIncomplete) stale.Add(key);
            foreach (var key in stale) baselines.Remove(key);
            stale.Clear();

            foreach (var (vm, state) in states)
            {
                var data = results[vm];
                data.HasGpuEngineInstance = state.HasAnyEngine;
                data.EnginePresenceSample = new(PerformanceSampleState.Valid, observedAt);
                data.Sample = state switch
                {
                    { HasDuplicate: true } => new(PerformanceSampleState.Ambiguous, observedAt, SR.Query_DuplicateGpuCounterInstance),
                    { MeasuredCount: 0 } => new(PerformanceSampleState.Unavailable, observedAt, SR.Query_NoSampleableGpuInstances),
                    { IdentityIncomplete: true } => new(PerformanceSampleState.Unavailable, observedAt, SR.Query_GpuWorkerIdentityIncomplete),
                    { ValidReads: > 0 } => new(PerformanceSampleState.Valid, observedAt),
                    { Error: not null } => new(PerformanceSampleState.Failed, observedAt, state.Error),
                    { Warming: true } => new(PerformanceSampleState.WarmingUp, observedAt),
                    _ => new(PerformanceSampleState.Valid, observedAt)
                };
                if (data.Sample.IsValid)
                {
                    var totals = default(GpuAdapterUsageData);
                    if (state.EngineBuckets != null)
                        AccumulateClampedEngineBuckets(state.EngineBuckets, ref totals, state.Adapters);
                    data.Gpu3d = totals.Gpu3d;
                    data.GpuCopy = totals.GpuCopy;
                    data.GpuEncode = totals.GpuEncode;
                    data.GpuDecode = totals.GpuDecode;
                    data.GpuCompute = totals.GpuCompute;
                }
                if (state.Adapters != null)
                {
                    var adapters = getAdapters(vm);
                    foreach (var pair in state.Adapters)
                        adapters[pair.Key] = data.Sample.IsValid
                            ? pair.Value
                            : new GpuAdapterUsageData { HasEngineInstance = pair.Value.HasEngineInstance };
                    data.ByDeviceId = adapters;
                }
                results[vm] = data;
            }

            void Visit(ReadOnlySpan<char> name, in PdhRawCounter raw, ref ulong tick)
            {
                if (!GpuPerformanceCounterParser.TryParseProcessMemoryPid(name, out int pid) || !owners.TryGetValue(pid, out var vm)
                    || !GpuPerformanceCounterParser.TryParseEngineInstance(name, out int parsed, out var luid, out int engineIndex, out _, out var kind)
                    || parsed != pid) return;
                var state = states[vm];
                state.HasAnyEngine = true;
                string? device = resolveDevice(luid);
                if (device != null)
                {
                    var adapters = state.Adapters ??= new(StringComparer.OrdinalIgnoreCase);
                    var existing = adapters.GetValueOrDefault(device);
                    existing.HasEngineInstance = true;
                    adapters[device] = existing;
                }
                if (kind == GpuEngineCategory.Unknown && device == null) return;
                state.MeasuredCount++;
                Span<char> buffer = stackalloc char[256];
                var key = _gpuOccurrences.Key(name, tick, buffer);
                var lookup = baselines.GetAlternateLookup<ReadOnlySpan<char>>();
                bool found = lookup.TryGetValue(key, out var entry);
                if (found && entry.Generation == tick)
                {
                    state.HasDuplicate = true;
                    return;
                }
                identities.TryGetValue(pid, out var identity);
                if (identity.Count != 1 || string.IsNullOrWhiteSpace(identity.CreationDate))
                    state.IdentityIncomplete = true;
                else if (!raw.IsValid)
                    state.Error ??= SR.Query_GpuCounterInvalidStatus(raw.CStatus);
                else if (!found || entry.VmId != vm || entry.Pid != pid || entry.CreationDate != identity.CreationDate)
                {
                    lookup[key] = new(raw, vm, pid, identity.CreationDate, tick);
                    state.Warming = true;
                    return;
                }
                else if (_gpuPdhBatch.TryCalculateDouble(_gpuEngineSlot.Handle, raw, entry.Raw, false, out double value, out uint error))
                {
                    lookup[key] = entry with { Raw = raw, Generation = tick };
                    AddEngineBucket(ref state.EngineBuckets, luid, engineIndex, kind, device, value);
                    state.ValidReads++;
                    return;
                }
                else state.Error ??= SR.Query_GpuCounterInvalidValueWithCode(error);
                lookup[key] = new(default, Guid.Empty, pid, null, tick);
            }
        }

        private static void AddEngineBucket(
            ref Dictionary<((uint High, uint Low) Luid, int Engine, GpuEngineCategory Kind), (string? Device, double Sum)>? buckets,
            (uint High, uint Low) luid, int engineIndex, GpuEngineCategory kind, string? device, double value)
        {
            if ((engineIndex < 0 && kind == GpuEngineCategory.Unknown) || !double.IsFinite(value) || value < 0) return;
            buckets ??= new();
            var bucketKey = (luid, engineIndex, kind);
            var existing = buckets.GetValueOrDefault(bucketKey);
            buckets[bucketKey] = (existing.Device ?? device, existing.Sum + value);
        }

        // 单颗物理引擎的子实例切片因 PDH 采样时间片重叠可能瞬时相加超过 100%，按 (Luid, Engine, Kind) 钳制到 0..100% 后再跨物理引擎求和，
        // 既消除单 3D 引擎 >100% 虚高，又保留多引擎/多卡并行求和可超 100% 的公开契约。
        private static void AccumulateClampedEngineBuckets(
            Dictionary<((uint High, uint Low) Luid, int Engine, GpuEngineCategory Kind), (string? Device, double Sum)> buckets,
            ref GpuAdapterUsageData totals,
            Dictionary<string, GpuAdapterUsageData>? adapters)
        {
            foreach (var (key, entry) in buckets)
            {
                double clamped = Math.Clamp(entry.Sum, 0d, 100d);
                AddLoad(ref totals, key.Kind, clamped);
                if (adapters != null && entry.Device != null)
                {
                    var ad = adapters.GetValueOrDefault(entry.Device);
                    if (key.Engine >= 0)
                    {
                        var nodes = ad.NodePercentages ??= new();
                        nodes[key.Engine] = Math.Min(100, nodes.GetValueOrDefault(key.Engine) + clamped);
                    }
                    AddLoad(ref ad, key.Kind, clamped);
                    adapters[entry.Device] = ad;
                }
            }
        }

        private static void AddLoad(ref GpuAdapterUsageData data, GpuEngineCategory kind, double value)
        {
            switch (kind)
            {
                case GpuEngineCategory.ThreeD: data.Gpu3d += value; break;
                case GpuEngineCategory.Copy: data.GpuCopy += value; break;
                case GpuEngineCategory.Encode: data.GpuEncode += value; break;
                case GpuEngineCategory.Decode: data.GpuDecode += value; break;
                case GpuEngineCategory.Compute: data.GpuCompute += value; break;
            }
        }
    }
}
