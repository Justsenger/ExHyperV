using ExHyperV.Models;
using ExHyperV.Tools;

namespace ExHyperV.Services;

internal sealed partial class VmQueryEngine
{
    private List<VmInstance> PerformanceMachines() => _ids.Select(id =>
    {
        var raw = _summary.Rows.Single(r => r.Key.Equals(id.ToString("D"), StringComparison.OrdinalIgnoreCase));
        var gpu = Read("GpuRaw");
        return new VmInstance(id, raw.Text("ElementName")) { StateCode = Convert.ToUInt16(raw["EnabledState"] ?? 0),
            HasGpuAssignment = gpu.State == VmQueryValueState.Available ? gpu.Rows.Any(r => Owned(r, id)) : null };
    }).ToList();

    internal sealed record ProcessorPerfVmInput(Guid Id, string Name, bool Active, int CoreCount);

    internal sealed record ProcessorPerfSampleResult(
        VmQueryValueState OverallState,
        double? OverallUsagePercent,
        IReadOnlyList<(int CoreIndex, VmQueryValueState State, double UsagePercent)> Cores);

    internal static Dictionary<Guid, ProcessorPerfSampleResult> EvaluateProcessorPerformance(
        IEnumerable<ProcessorPerfVmInput> allVms,
        IEnumerable<Guid> targetIds,
        VmQueryValueState perfSourceState,
        IReadOnlyList<(string Key, double? PercentTotalRunTime)> perfRows)
    {
        var allList = allVms.ToList();
        var summaryCounts = allList
            .Select(vm => PerfCounterInstanceName.Normalize(vm.Name))
            .GroupBy(n => n, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.Count(), StringComparer.OrdinalIgnoreCase);

        var output = new Dictionary<Guid, ProcessorPerfSampleResult>();
        foreach (var id in targetIds)
        {
            var summary = allList.Single(vm => vm.Id == id);
            string counterName = PerfCounterInstanceName.Normalize(summary.Name);
            bool ambiguous = string.IsNullOrEmpty(counterName)
                ? allList.Count(vm => vm.Name.Equals(summary.Name, StringComparison.OrdinalIgnoreCase)) != 1
                : summaryCounts.GetValueOrDefault(counterName) != 1;
            var samples = new List<double>();
            var cores = new List<(int CoreIndex, VmQueryValueState State, double UsagePercent)>(Math.Max(0, summary.CoreCount));
            VmQueryValueState overall = VmQueryValueState.Available;
            for (int i = 0; i < summary.CoreCount; i++)
            {
                string target = counterName + ":Hv VP " + i;
                var matches = string.IsNullOrEmpty(counterName)
                    ? []
                    : perfRows.Where(r => r.Key.Equals(target, StringComparison.OrdinalIgnoreCase)).ToArray();
                bool duplicateInstance = !string.IsNullOrEmpty(counterName)
                    && perfRows.Any(r => PerfCounterInstanceName.HasDuplicateSuffix(r.Key, target));
                VmQueryValueState state = !summary.Active ? VmQueryValueState.NotApplicable
                    : ambiguous || duplicateInstance ? VmQueryValueState.Ambiguous
                    : perfSourceState != VmQueryValueState.Available ? perfSourceState
                    : matches.Length > 1 ? VmQueryValueState.Ambiguous
                    : matches.Length == 0 || matches[0].PercentTotalRunTime == null ? VmQueryValueState.Unavailable
                    : VmQueryValueState.Available;
                double value = state == VmQueryValueState.Available ? matches[0].PercentTotalRunTime!.Value : 0;
                if (state == VmQueryValueState.Available && (!double.IsFinite(value) || value < 0)) state = VmQueryValueState.Unavailable;
                else if (state == VmQueryValueState.Available) value = Math.Clamp(value, 0, 100);
                if (state != VmQueryValueState.Available) overall = state; else samples.Add(value);
                cores.Add((i, state, value));
            }
            if (summary.CoreCount == 0) overall = VmQueryValueState.Unavailable;
            output[id] = new(overall, overall == VmQueryValueState.Available ? samples.Average() : null, cores);
        }
        return output;
    }

    private ReadResult BuildProcessorPerformance()
    {
        var perf = Read("ProcessorPerf");
        var allVms = _summary.Rows.Select(r => new ProcessorPerfVmInput(
            Guid.Parse(r.Key),
            r.Text("ElementName"),
            VmMapper.IsActiveState(Convert.ToUInt16(r["EnabledState"] ?? 0)),
            Convert.ToInt32(r["NumberOfProcessors"] ?? 0)));
        var perfRows = perf.Rows
            .Select(r => (r.Key, r["PercentTotalRunTime"] is { } raw ? (double?)Convert.ToDouble(raw) : null))
            .ToArray();
        var evaluated = EvaluateProcessorPerformance(allVms, _ids, perf.State, perfRows);
        var rows = new List<RawRow>();
        foreach (var id in _ids)
        {
            var result = evaluated[id];
            foreach (var core in result.Cores)
                rows.Add(Row(id + ":" + core.CoreIndex, id, ("Index", core.CoreIndex),
                    ("UsagePercent", VmProcessorMetricFields.UsagePercent.Make(core.State, core.UsagePercent, perf.Time, perf.Error))));
            // VM aggregate is deliberately not a member of the per-processor collection.
            rows.Add(new(id.ToString("D"), new() { ["UsagePercent"] = VmProcessorFields.UsagePercent.Make(
                result.OverallState, result.OverallUsagePercent, perf.Time, perf.Error) }));
        }
        return Done(rows);
    }

    private Task<Dictionary<Guid, VmQueryService.GpuUsageData>>? _gpuPerfTask;

    private Task<Dictionary<Guid, VmQueryService.GpuUsageData>> GetSharedGpuPerformanceAsync()
    {
        if (_gpuPerfTask != null) return _gpuPerfTask;
        bool includeMemory = request.Fields.Contains(VmGpuPerformanceFields.DedicatedMemoryUsedBytes)
            || request.Fields.Contains(VmGpuPerformanceFields.SharedMemoryUsedBytes)
            || request.Fields.Contains(VmGpuPerformanceFields.LocalMemoryUsedBytes)
            || request.Fields.Contains(VmGpuPerformanceFields.CommittedMemoryBytes)
            || request.Fields.Contains(VmGpuPerformanceFields.AdapterDedicatedMemoryUsedBytes)
            || request.Fields.Contains(VmGpuPerformanceFields.AdapterSharedMemoryUsedBytes)
            || request.Fields.Contains(VmGpuPerformanceFields.AdapterLocalMemoryUsedBytes)
            || request.Fields.Contains(VmGpuPerformanceFields.AdapterCommittedMemoryBytes);
        bool includePerAdapter = request.Fields.Any(f => string.Equals(f.Source, "GpuAdapterPerformance", StringComparison.Ordinal));
        _gpuPerfTask = owner.SampleProjectionGpuAsync(PerformanceMachines(), includeMemory, includePerAdapter);
        return _gpuPerfTask;
    }

    private async Task<ReadResult> BuildGpuPerformanceAsync()
    {
        var data = await GetSharedGpuPerformanceAsync().ConfigureAwait(false);
        return Done(data.Select(pair =>
        {
            var g = pair.Value;
            return Row(pair.Key.ToString("D"), pair.Key,
                ("Gpu3d", Value(VmGpuPerformanceFields.Gpu3d, g.Gpu3d, g.Sample)),
                ("GpuCopy", Value(VmGpuPerformanceFields.GpuCopy, g.GpuCopy, g.Sample)),
                ("GpuEncode", Value(VmGpuPerformanceFields.GpuEncode, g.GpuEncode, g.Sample)),
                ("GpuDecode", Value(VmGpuPerformanceFields.GpuDecode, g.GpuDecode, g.Sample)),
                ("GpuCompute", Value(VmGpuPerformanceFields.GpuCompute, g.GpuCompute, g.Sample)),
                ("HasGpuEngineInstance", Value(VmGpuPerformanceFields.HasGpuEngineInstance, g.HasGpuEngineInstance, g.EnginePresenceSample)),
                ("DedicatedMemoryUsedBytes", Value(VmGpuPerformanceFields.DedicatedMemoryUsedBytes, g.DedicatedMemoryUsedBytes, g.MemorySample)),
                ("SharedMemoryUsedBytes", Value(VmGpuPerformanceFields.SharedMemoryUsedBytes, g.SharedMemoryUsedBytes, g.MemorySample)),
                ("LocalMemoryUsedBytes", Value(VmGpuPerformanceFields.LocalMemoryUsedBytes, g.LocalMemoryUsedBytes, g.MemorySample)),
                ("CommittedMemoryBytes", Value(VmGpuPerformanceFields.CommittedMemoryBytes, g.CommittedMemoryBytes, g.MemorySample)));
        }));
    }

    private async Task<ReadResult> BuildGpuAdapterPerformanceAsync()
    {
        var gpuDerived = await DerivedAsync("Gpu").ConfigureAwait(false);
        if (gpuDerived.State != VmQueryValueState.Available) return gpuDerived;
        var data = await GetSharedGpuPerformanceAsync().ConfigureAwait(false);
        var rows = new List<RawRow>();
        foreach (var vm in PerformanceMachines())
        {
            if (!data.TryGetValue(vm.Id, out var g)) continue;
            foreach (var gpuRow in gpuDerived.Rows.Where(r => r["@Owner"] is Guid ownerId && ownerId == vm.Id))
            {
                string devKey = VmQueryService.NormalizeGpuInstanceKey(gpuRow.Text("HostDeviceInstanceId"));
                if (devKey.Length == 0)
                {
                    var missing = new PerformanceSampleInfo(PerformanceSampleState.Unavailable, gpuDerived.Time, SR.Query_HostGpuOwnershipUnconfirmed);
                    rows.Add(Row(gpuRow.Key, vm.Id,
                        ("AdapterGpu3d", Value(VmGpuPerformanceFields.AdapterGpu3d, 0d, missing)),
                        ("AdapterGpuCopy", Value(VmGpuPerformanceFields.AdapterGpuCopy, 0d, missing)),
                        ("AdapterGpuEncode", Value(VmGpuPerformanceFields.AdapterGpuEncode, 0d, missing)),
                        ("AdapterGpuDecode", Value(VmGpuPerformanceFields.AdapterGpuDecode, 0d, missing)),
                        ("AdapterGpuCompute", Value(VmGpuPerformanceFields.AdapterGpuCompute, 0d, missing)),
                        ("AdapterGpuNodes", Value(VmGpuPerformanceFields.AdapterGpuNodes, new Dictionary<int, double>(), missing)),
                        ("AdapterHasEngineInstance", Value(VmGpuPerformanceFields.AdapterHasEngineInstance, false, missing)),
                        ("AdapterDedicatedMemoryUsedBytes", Value(VmGpuPerformanceFields.AdapterDedicatedMemoryUsedBytes, 0UL, missing)),
                        ("AdapterSharedMemoryUsedBytes", Value(VmGpuPerformanceFields.AdapterSharedMemoryUsedBytes, 0UL, missing)),
                        ("AdapterLocalMemoryUsedBytes", Value(VmGpuPerformanceFields.AdapterLocalMemoryUsedBytes, 0UL, missing)),
                        ("AdapterCommittedMemoryBytes", Value(VmGpuPerformanceFields.AdapterCommittedMemoryBytes, 0UL, missing))));
                    continue;
                }
                var ad = g.ByDeviceId != null && g.ByDeviceId.TryGetValue(devKey, out var found) ? found : default;
                rows.Add(Row(gpuRow.Key, vm.Id,
                    ("AdapterGpu3d", Value(VmGpuPerformanceFields.AdapterGpu3d, ad.Gpu3d, g.Sample)),
                    ("AdapterGpuCopy", Value(VmGpuPerformanceFields.AdapterGpuCopy, ad.GpuCopy, g.Sample)),
                    ("AdapterGpuEncode", Value(VmGpuPerformanceFields.AdapterGpuEncode, ad.GpuEncode, g.Sample)),
                    ("AdapterGpuDecode", Value(VmGpuPerformanceFields.AdapterGpuDecode, ad.GpuDecode, g.Sample)),
                    ("AdapterGpuCompute", Value(VmGpuPerformanceFields.AdapterGpuCompute, ad.GpuCompute, g.Sample)),
                    ("AdapterGpuNodes", Value(VmGpuPerformanceFields.AdapterGpuNodes, ad.NodePercentages ?? new(), g.Sample)),
                    ("AdapterHasEngineInstance", Value(VmGpuPerformanceFields.AdapterHasEngineInstance, ad.HasEngineInstance, g.EnginePresenceSample)),
                    ("AdapterDedicatedMemoryUsedBytes", Value(VmGpuPerformanceFields.AdapterDedicatedMemoryUsedBytes, ad.DedicatedMemoryUsedBytes, g.MemorySample)),
                    ("AdapterSharedMemoryUsedBytes", Value(VmGpuPerformanceFields.AdapterSharedMemoryUsedBytes, ad.SharedMemoryUsedBytes, g.MemorySample)),
                    ("AdapterLocalMemoryUsedBytes", Value(VmGpuPerformanceFields.AdapterLocalMemoryUsedBytes, ad.LocalMemoryUsedBytes, g.MemorySample)),
                    ("AdapterCommittedMemoryBytes", Value(VmGpuPerformanceFields.AdapterCommittedMemoryBytes, ad.CommittedMemoryBytes, g.MemorySample))));
            }
        }
        return Done(rows);
    }
    private static VmQueryValue Value(VmQueryField field, object value, PerformanceSampleInfo? sample) => field.Make(SampleState(sample), sample?.IsValid == true ? value : null, sample?.ObservedAtUtc ?? DateTimeOffset.UtcNow, sample?.Error);

    private Task<ReadResult> BuildNetworkPerformanceAsync()
    {
        var ports = Ports();
        if (ports.State != VmQueryValueState.Available) return Task.FromResult(ports);
        var perf = Read("NetworkPerf");
        var rows = new List<RawRow>();
        var names = perf.Rows.Select(r => r.Key).ToArray();
        // A checkpoint retains its adapter GUID. Historical configuration rows are not
        // live owners of that counter; including them creates false ownership conflicts.
        // Read all live VM identities even for a target subset to detect actual shared IDs.
        var livePorts = ports.Rows.Where(p => _summary.Rows.Any(vm => Guid.TryParse(vm.Key, out var id) && Owned(p, id))).ToArray();
        var activePorts = livePorts.Where(p => _summary.Rows.Any(vm => Guid.TryParse(vm.Key, out var id) && Owned(p, id)
            && VmMapper.IsActiveState(Convert.ToUInt16(vm["EnabledState"] ?? 0))));
        var bindings = activePorts.ToDictionary(p => p.Key, p => VmQueryService.FindNetworkCounterInstances(p.Key, names));
        foreach (var vm in PerformanceMachines())
            foreach (var port in livePorts.Where(p => Owned(p, vm.Id)))
            {
                var matches = bindings.GetValueOrDefault(port.Key) ?? [];
                bool ambiguous = matches.Length > 1 || matches.Length == 1 && bindings.Values.Count(v => v.Contains(matches[0], StringComparer.OrdinalIgnoreCase)) > 1;
                var sample = matches.Length == 1 ? perf.Rows.FirstOrDefault(p => p.Key.Equals(matches[0], StringComparison.OrdinalIgnoreCase)) : null;
                VmQueryValueState state = !vm.IsRunning ? VmQueryValueState.NotApplicable : perf.State != VmQueryValueState.Available ? perf.State
                    : ambiguous ? VmQueryValueState.Ambiguous : sample == null ? VmQueryValueState.Unavailable : VmQueryValueState.Available;
                var row = Row(port.Key, vm.Id);
                foreach (var pair in new[] { (VmNetworkFields.SendBytesPerSecond, "BytesSentPersec"), (VmNetworkFields.ReceiveBytesPerSecond, "BytesReceivedPersec") })
                {
                    object? value = sample?[pair.Item2];
                    var cellState = state == VmQueryValueState.Available && value == null ? VmQueryValueState.Unavailable : state;
                    string? reason = cellState == VmQueryValueState.Ambiguous ? SR.Query_AdapterPerformanceInstanceAmbiguous : perf.Error;
                    row.Values[pair.Item1.Property] = pair.Item1.Make(cellState, value == null ? null : Convert.ToUInt64(value), perf.Time, reason);
                }
                rows.Add(row);
            }
        return Task.FromResult(Done(rows));
    }

    private async Task<ReadResult> BuildDiskPerformanceAsync()
    {
        var storage = await DerivedAsync("Storage").ConfigureAwait(false);
        if (storage.State != VmQueryValueState.Available) return storage;
        var machines = PerformanceMachines();
        var identities = new Dictionary<VmDiskStatus, RawRow>();
        foreach (var vm in machines)
            foreach (var item in storage.Rows.Where(r => r["@Owner"] is Guid id && id == vm.Id))
            {
                var disk = new VmDiskStatus { Path = item.Text("Path"), DiskType = item.Text("DiskType"), PnpDeviceId = item.Text("PnpDeviceId") };
                vm.Disks.Add(disk); identities.Add(disk, item);
            }
        await owner.UpdateDiskPerformanceAsync(machines, request.Fields.Where(f => f.Source == "DiskPerformance")
            .Select(f => f.Property)).ConfigureAwait(false);
        return Done(machines.SelectMany(vm => vm.Disks.Select(d => Row(identities[d].Key, vm.Id,
            ("ReadBytesPerSecond", Value(VmStorageFields.ReadBytesPerSecond, d.ReadBytesPerSecond, d.ReadBytesSample)),
            ("WriteBytesPerSecond", Value(VmStorageFields.WriteBytesPerSecond, d.WriteBytesPerSecond, d.WriteBytesSample)),
            ("ReadOperationsPerSecond", Value(VmStorageFields.ReadOperationsPerSecond, d.ReadOperationsPerSecond, d.ReadOperationsSample)),
            ("WriteOperationsPerSecond", Value(VmStorageFields.WriteOperationsPerSecond, d.WriteOperationsPerSecond, d.WriteOperationsSample)),
            ("QueueLength", Value(VmStorageFields.QueueLength, d.QueueLength, d.QueueLengthSample)),
            ("ErrorCount", Value(VmStorageFields.ErrorCount, d.ErrorCount, d.ErrorCountSample))))));
    }
}
