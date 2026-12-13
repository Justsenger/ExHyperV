using ExHyperV.Models;
using ExHyperV.Tools;
using System.Management;

namespace ExHyperV.Services
{
    public partial class VmQueryService
    {
        /// <summary>按 GPU 引擎类别与物理适配器聚合的实时采样结构。</summary>
        internal struct GpuAdapterUsageData
        {
            public Dictionary<int, double>? NodePercentages;
            public double Gpu3d;
            public double GpuCopy;
            public double GpuEncode;
            public double GpuDecode;
            public double GpuCompute;
            public bool HasEngineInstance;
            public ulong DedicatedMemoryUsedBytes;
            public ulong SharedMemoryUsedBytes;
            public ulong LocalMemoryUsedBytes;
            public ulong CommittedMemoryBytes;
        }

        /// <summary>按 GPU 引擎类别聚合的一次虚拟机采样结果。</summary>
        /// <remarks>同类 GPU 引擎的使用率相加，合计可超过 100%。</remarks>
        public struct GpuUsageData
        {
            /// <summary>3D 引擎占用百分比。</summary>
            public double Gpu3d;
            /// <summary>复制引擎占用百分比。</summary>
            public double GpuCopy;
            /// <summary>视频编码引擎占用百分比。</summary>
            public double GpuEncode;
            /// <summary>视频解码引擎占用百分比。</summary>
            public double GpuDecode;
            /// <summary>计算引擎占用百分比。</summary>
            public double GpuCompute;
            /// <summary>本次是否检测到该虚拟机进程的 GPU 引擎实例，使用率为零也可为 true，不证明来宾驱动状态或正在执行负载，仅 EnginePresenceSample.IsValid 时有本次结论。</summary>
            public bool HasGpuEngineInstance;
            /// <summary>GPU 专用显存占用，单位为字节。</summary>
            public ulong DedicatedMemoryUsedBytes;
            /// <summary>GPU 共享显存占用，单位为字节。</summary>
            public ulong SharedMemoryUsedBytes;
            /// <summary>GPU 本地显存占用，单位为字节。</summary>
            public ulong LocalMemoryUsedBytes;
            /// <summary>GPU 总提交显存，单位为字节。</summary>
            public ulong CommittedMemoryBytes;
            /// <summary>本次引擎使用率的采样状态。</summary>
            public PerformanceSampleInfo? Sample { get; set; }
            /// <summary>本次 GPU 引擎实例检测结果是否有效。</summary>
            public PerformanceSampleInfo? EnginePresenceSample { get; set; }
            /// <summary>本次 GPU 显存占用的采样状态。</summary>
            public PerformanceSampleInfo? MemorySample { get; set; }
            /// <summary>按规范化宿主 GPU 设备实例归属的单卡实时指标。</summary>
            internal Dictionary<string, GpuAdapterUsageData>? ByDeviceId { get; set; }
        }
        // VM → 一组 PID：vmwp + 其子 vmmem。GPU-PV 的 GPU 占用 Win11 记在 vmwp、Win10 记在 vmmem
        // （vmmem 是 vmwp 的子进程、同 VM 账户 SID），故一 VM 需对应多个 PID 才能跨版本命中。
        private readonly SemaphoreSlim _gpuSampleGate = new(1, 1);
        private sealed class GpuEngineSample
        {
            internal bool HasAnyEngine, HasDuplicate, IdentityIncomplete, Warming;
            internal int MeasuredCount, ValidReads;
            internal string? Error;
            internal Dictionary<string, GpuAdapterUsageData>? Adapters;
            internal Dictionary<((uint High, uint Low) Luid, int Engine, GpuEngineCategory Kind), (string? Device, double Sum)>? EngineBuckets;
        }
        internal GpuPidSnapshot ProcessSnapshot { get; private set; } = new([], new(), DateTime.MinValue);
        private readonly List<IUsageCounter> _gpuCounters = new();
        private readonly Dictionary<string, string> _gpuCounterOwners = new(StringComparer.OrdinalIgnoreCase);

        internal sealed record GpuProcessInfo(int Pid, int ParentPid, string Name, string CommandLine, string? CreationDate = null);
        internal sealed record GpuPidSnapshot(Guid[] RequestedIds, Dictionary<Guid, int[]> Processes, DateTime CheckedAtUtc)
        {
            internal bool NeedsRefresh(IEnumerable<Guid> requestedIds, DateTime nowUtc) =>
                nowUtc - CheckedAtUtc > TimeSpan.FromSeconds(5) || !RequestedIds.ToHashSet().SetEquals(requestedIds);
        }

        // 默认使用原生 PDH 单快照批量采样，测试可注入计数器后端。
        /// <summary>采样各虚拟机对应的 GPU 引擎占用，并检测是否出现该虚拟机的 GPU 活动实例。</summary>
        /// <param name="vms">目标虚拟机列表，筛选运行中且带 GPU 的虚拟机；指标通过返回字典提供。</param>
        /// <returns>以虚拟机 GUID 为键的本次采样状态；Sample 与 EnginePresenceSample 分别说明占用及活动检测是否有效。失败、预热或缺测不发布有效零值。</returns>
        /// <exception cref="ObjectDisposedException">实例已开始释放，不能再开始 GPU 性能采样。</exception>
        public async Task<Dictionary<Guid, GpuUsageData>> GetGpuPerformanceAsync(IEnumerable<VmInstance> vms)
        {
            BeginCounterSample();
            try
            {
                await _gpuSampleGate.WaitAsync().ConfigureAwait(false);
                try
                {
                    ThrowIfCountersClosing();
                    return await SampleGpuPerformanceAsync(vms).ConfigureAwait(false);
                }
                finally { _gpuSampleGate.Release(); }
            }
            finally { EndCounterSample(); }
        }

        internal static string NormalizeGpuInstanceKey(string? deviceId) => GpuDeviceId.NormalizeInstancePath(deviceId);

        private async Task<Dictionary<Guid, GpuUsageData>> SampleGpuPerformanceAsync(
            IEnumerable<VmInstance> vms,
            bool includeMemory = false,
            bool includePerAdapter = false)
        {
            var results = new Dictionary<Guid, GpuUsageData>();
            var machines = vms.DistinctBy(vm => vm.Id).ToArray();
            var observedAt = DateTimeOffset.UtcNow;
            foreach (var vm in machines)
            {
                var sample = new PerformanceSampleInfo(vm.IsRunning
                    ? vm.HasGpuAssignment == false ? PerformanceSampleState.NotApplicable : PerformanceSampleState.Unavailable
                    : InactivePerformanceState(vm), observedAt);
                results[vm.Id] = new GpuUsageData { Sample = sample, EnginePresenceSample = sample, MemorySample = sample };
            }
            var gpuVms = machines.Where(vm => vm.IsRunning && vm.HasGpu).ToList();
            if (gpuVms.Count == 0)
            {
                _gpuRawBaselines?.Clear();
                _gpuOccurrences.Clear();
                return results;
            }

            var adapterBuckets = new Dictionary<Guid, Dictionary<string, GpuAdapterUsageData>>();
            var luidDeviceCache = new Dictionary<(uint High, uint Low), string?>();
            string? ResolveDeviceKey((uint High, uint Low) luid)
            {
                if (!includePerAdapter || luid == default) return null;
                if (!luidDeviceCache.TryGetValue(luid, out var key))
                {
                    string? raw = _resolveGpuLuidDeviceId(luid.High, luid.Low);
                    key = NormalizeGpuInstanceKey(raw);
                    luidDeviceCache[luid] = string.IsNullOrEmpty(key) ? null : key;
                }
                return key;
            }
            Dictionary<string, GpuAdapterUsageData> GetVmAdapters(Guid vmId)
            {
                if (!adapterBuckets.TryGetValue(vmId, out var dict))
                    adapterBuckets[vmId] = dict = new Dictionary<string, GpuAdapterUsageData>(StringComparer.OrdinalIgnoreCase);
                return dict;
            }

            try
            {
                if (_useNativeBatch)
                    return await SampleGpuPerformanceNativeAsync(gpuVms, results, observedAt, includeMemory, includePerAdapter,
                        ResolveDeviceKey, GetVmAdapters).ConfigureAwait(false);

                bool hasEngineCategory = _counterCategoryExists("GPU Engine");
                bool hasMemoryCategory = includeMemory && _counterCategoryExists("GPU Process Memory");
                if (!hasEngineCategory && !hasMemoryCategory)
                {
                    SetGpuSampleFailure(results, gpuVms, observedAt, PerformanceSampleState.Unsupported, SR.Query_GpuEngineCountersUnavailable);
                    return results;
                }
                if (await QueryGpuOwnersAsync(gpuVms, results, observedAt).ConfigureAwait(false) is not { } owners) return results;
                var (validMemoryPids, identities) = owners;
                string[] allGpuInstances = hasEngineCategory ? _getCounterInstances("GPU Engine") : [];
                var expected = new Dictionary<Guid, string[]>();
                var expectedOwners = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                foreach (var (vmId, pids) in validMemoryPids)
                {
                    var data = results[vmId];
                    if (!hasEngineCategory)
                    {
                        var unsupportedEngine = new PerformanceSampleInfo(PerformanceSampleState.Unsupported, observedAt, SR.Query_GpuEngineCountersUnavailable);
                        data.Sample = unsupportedEngine;
                        data.EnginePresenceSample = unsupportedEngine;
                    }
                    else
                    {
                        string[] matching = allGpuInstances.Where(name => TryGpuInstance(name, out int pid, out _)
                            && pids.Contains(pid)).ToArray();
                        data.HasGpuEngineInstance = matching.Length > 0;
                        data.EnginePresenceSample = new(PerformanceSampleState.Valid, observedAt);
                        if (includePerAdapter && matching.Length > 0)
                        {
                            var vmAdapters = GetVmAdapters(vmId);
                            foreach (string instName in matching)
                            {
                                if (GpuPerformanceCounterParser.TryParseEngineInstance(instName, out _, out var instLuid, out _, out _, out _)
                                    && ResolveDeviceKey(instLuid) is { } instDevKey)
                                {
                                    var ad = vmAdapters.GetValueOrDefault(instDevKey);
                                    ad.HasEngineInstance = true;
                                    vmAdapters[instDevKey] = ad;
                                }
                            }
                            data.ByDeviceId = vmAdapters;
                        }
                        var measured = matching.Where(name => TryGpuInstance(name, out _, out var category)
                            && (includePerAdapter || category != GpuEngineCategory.Unknown)).ToArray();
                        if (measured.Distinct(StringComparer.OrdinalIgnoreCase).Count() != measured.Length)
                            data.Sample = new(PerformanceSampleState.Ambiguous, observedAt, SR.Query_DuplicateGpuCounterInstance);
                        else if (measured.Length == 0)
                            data.Sample = new(PerformanceSampleState.Unavailable, observedAt, SR.Query_NoSampleableGpuInstances);
                        else
                        {
                            bool identitiesKnown = true;
                            foreach (string name in measured)
                            {
                                TryGpuInstance(name, out int pid, out _);
                                identities.TryGetValue(pid, out var identity);
                                if (identity.Count != 1 || string.IsNullOrWhiteSpace(identity.CreationDate))
                                {
                                    identitiesKnown = false;
                                    break;
                                }
                                expectedOwners[name] = $"{vmId:D}|{pid}|{identity.CreationDate}";
                            }
                            if (identitiesKnown) expected[vmId] = measured;
                            else data.Sample = new(PerformanceSampleState.Unavailable, observedAt, SR.Query_GpuWorkerIdentityIncomplete);
                        }
                    }
                    results[vmId] = data;
                }
                if (includeMemory && validMemoryPids.Count > 0)
                    SampleGpuMemory(results, observedAt, validMemoryPids, null, hasMemoryCategory, null, includePerAdapter,
                        ResolveDeviceKey, GetVmAdapters);
                var desired = expected.Values.SelectMany(names => names).ToHashSet(StringComparer.OrdinalIgnoreCase);
                foreach (var stale in _gpuCounters.Where(counter => !desired.Contains(counter.InstanceName)
                    || !_gpuCounterOwners.TryGetValue(counter.InstanceName, out var owner)
                    || !expectedOwners.TryGetValue(counter.InstanceName, out var expectedOwner)
                    || owner != expectedOwner).ToArray())
                {
                    _gpuCounters.Remove(stale);
                    _gpuCounterOwners.Remove(stale.InstanceName);
                    stale.Dispose();
                }
                foreach (var pair in expected)
                {
                    var data = results[pair.Key];
                    int validReads = 0;
                    bool warming = false;
                    string? error = null;
                    Dictionary<((uint High, uint Low) Luid, int Engine, GpuEngineCategory Kind), (string? Device, double Sum)>? engineBuckets = null;
                    foreach (string name in pair.Value)
                    {
                        var counter = _gpuCounters.FirstOrDefault(item => item.InstanceName.Equals(name, StringComparison.OrdinalIgnoreCase));
                        try
                        {
                            if (counter == null)
                            {
                                counter = _createCounter("GPU Engine", "Utilization Percentage", name);
                                counter.NextValue();
                                _gpuCounters.Add(counter);
                                _gpuCounterOwners[name] = expectedOwners[name];
                                warming = true;
                                continue;
                            }
                            float value = counter.NextValue();
                            if (!float.IsFinite(value) || value < 0) throw new InvalidDataException(SR.Query_GpuCounterInvalidValue);
                            GpuPerformanceCounterParser.TryParseEngineInstance(name, out _, out var luid, out int engineIndex, out _, out var category);
                            string? devKey = includePerAdapter ? ResolveDeviceKey(luid) : null;
                            AddEngineBucket(ref engineBuckets, luid, engineIndex, category, devKey, value);
                            validReads++;
                        }
                        catch (Exception ex)
                        {
                            error = ex.Message;
                            if (counter != null)
                            {
                                _gpuCounters.Remove(counter);
                                _gpuCounterOwners.Remove(name);
                                try { counter.Dispose(); } catch (Exception diagnosticError) { CoreDiagnostics.Report("GpuCounterCleanupFailed", error: diagnosticError); }
                            }
                        }
                    }
                    // WDDM 引擎子实例（如 3D#8、Video Engine 1#2）会在运行时动态创建或释放，只要同周期仍有成功采样的有效实例就保留有效样本。
                    var sampleState = validReads > 0
                        ? PerformanceSampleState.Valid
                        : error != null
                            ? PerformanceSampleState.Failed
                            : warming
                                ? PerformanceSampleState.WarmingUp
                                : PerformanceSampleState.Valid;
                    if (sampleState == PerformanceSampleState.Valid && engineBuckets != null)
                    {
                        var totals = default(GpuAdapterUsageData);
                        Dictionary<string, GpuAdapterUsageData>? vmAdapters = includePerAdapter ? GetVmAdapters(pair.Key) : null;
                        AccumulateClampedEngineBuckets(engineBuckets, ref totals, vmAdapters);
                        data.Gpu3d = totals.Gpu3d;
                        data.GpuCopy = totals.GpuCopy;
                        data.GpuEncode = totals.GpuEncode;
                        data.GpuDecode = totals.GpuDecode;
                        data.GpuCompute = totals.GpuCompute;
                    }
                    data.Sample = new(sampleState, observedAt, sampleState == PerformanceSampleState.Failed ? error : null);
                    if (includePerAdapter && adapterBuckets.TryGetValue(pair.Key, out var perDev))
                        data.ByDeviceId = perDev;
                    results[pair.Key] = data;
                }
            }
            catch (Exception ex)
            {
                _gpuRawBaselines?.Clear();
                _gpuOccurrences.Clear();
                SetGpuSampleFailure(results, gpuVms, observedAt, PerformanceSampleState.Failed, ex.Message);
            }
            return results;
        }

        private async Task<(Dictionary<Guid, int[]> ByVm, Dictionary<int, (int Count, string? CreationDate)> Identities)?>
            QueryGpuOwnersAsync(List<VmInstance> gpuVms, Dictionary<Guid, GpuUsageData> results, DateTimeOffset observedAt)
        {
            // 每次核对进程归属，不能让已退出进程的 PID 缓存把新进程计数归给旧 VM。
            var processResponse = await _queryGpuProcesses().ConfigureAwait(false);
            if (!processResponse.Success)
            {
                SetGpuSampleFailure(results, gpuVms, observedAt, PerformanceSampleState.Failed, processResponse.Error);
                return null;
            }
            var processes = processResponse.Data ?? [];
            PublishGpuProcessSnapshot(gpuVms.Select(vm => vm.Id), true, processes, DateTime.UtcNow);
            if (Volatile.Read(ref _closingCounters))
            {
                SetGpuSampleFailure(results, gpuVms, observedAt, PerformanceSampleState.Unavailable, SR.Query_SamplerDisposing);
                return null;
            }
            var identities = processes.GroupBy(process => process.Pid).ToDictionary(group => group.Key,
                group => (Count: group.Count(), CreationDate: group.First().CreationDate));
            var uniquePids = GpuPerformanceCounterParser.BuildUniquePidMap(ProcessSnapshot.Processes);
            var validMemoryPids = new Dictionary<Guid, int[]>();
            foreach (var vm in gpuVms)
            {
                if (!ProcessSnapshot.Processes.TryGetValue(vm.Id, out var pids))
                {
                    bool ambiguous = processes.Count(process => IsVmWorker(process, vm.Id)) > 1;
                    var invalid = new PerformanceSampleInfo(ambiguous ? PerformanceSampleState.Ambiguous
                        : PerformanceSampleState.Unavailable, observedAt, SR.Query_UniqueVmWorkerNotFound);
                    results[vm.Id] = new GpuUsageData { Sample = invalid, EnginePresenceSample = invalid, MemorySample = invalid };
                    continue;
                }
                if (pids.Any(pid => !uniquePids.ContainsKey(pid)))
                {
                    var invalid = new PerformanceSampleInfo(PerformanceSampleState.Ambiguous, observedAt, SR.Query_GpuProcessMultipleVms);
                    results[vm.Id] = new GpuUsageData { Sample = invalid, EnginePresenceSample = invalid, MemorySample = invalid };
                    continue;
                }
                validMemoryPids[vm.Id] = pids;
            }
            return (validMemoryPids, identities);
        }

        private static void SetGpuSampleFailure(Dictionary<Guid, GpuUsageData> results, IEnumerable<VmInstance> targets,
            DateTimeOffset observedAt, PerformanceSampleState state, string error)
        {
            foreach (var vm in targets)
            {
                var invalid = new PerformanceSampleInfo(state, observedAt, error);
                results[vm.Id] = new GpuUsageData { Sample = invalid, EnginePresenceSample = invalid, MemorySample = invalid };
            }
        }

        private static bool TryGpuInstance(string name, out int pid, out GpuEngineCategory category)
            => GpuPerformanceCounterParser.TryParseEngineInstance(name, out pid, out _, out _, out _, out category)
                && GpuPerformanceCounterParser.TryParseProcessMemoryPid(name, out _);

        // --- 私有辅助方法：进程与性能计数器 ---

        private static Task<ApiResponse<List<GpuProcessInfo>>> QueryGpuProcessesAsync()
        {
            // 同时取 vmwp（命令行带 VM GUID）与 vmmem（无命令行，靠 PPID 认亲到其 vmwp）。
            return WmiApi.QueryAsync(
                "SELECT ProcessId, ParentProcessId, Name, CommandLine, CreationDate FROM Win32_Process WHERE Name = 'vmwp.exe' OR Name = 'vmmem'",
                obj => new GpuProcessInfo(Convert.ToInt32(obj["ProcessId"]),
                    Convert.ToInt32(obj["ParentProcessId"]), obj["Name"]?.ToString() ?? "",
                    obj["CommandLine"]?.ToString() ?? "", obj["CreationDate"]?.ToString()),
                WmiScope.CimV2);
        }

        internal bool PublishGpuProcessSnapshot(IEnumerable<Guid> requestedIds, bool success,
            IEnumerable<GpuProcessInfo> processes, DateTime nowUtc)
        {
            if (!success) return false;
            var ids = requestedIds.Distinct().ToArray();
            var fresh = new Dictionary<Guid, int[]>();
            var all = processes.ToArray();
            var vmwps = all.Where(p => p.Name.Equals("vmwp.exe", StringComparison.OrdinalIgnoreCase)).ToList();
            var vmmems = all.Where(p => p.Name.Equals("vmmem", StringComparison.OrdinalIgnoreCase)).ToList();
            foreach (var id in ids)
            {
                var matches = vmwps.Where(process => IsVmWorker(process, id)).ToArray();
                if (matches.Length != 1) continue;
                var wp = matches[0];
                // Win11 uses vmwp; Win10 can report GPU usage on its vmmem child.
                fresh[id] = new[] { wp.Pid }.Concat(vmmems.Where(m => m.ParentPid == wp.Pid).Select(m => m.Pid)).Distinct().ToArray();
            }
            ProcessSnapshot = new(ids, fresh, nowUtc);
            return true;
        }

        private static bool IsVmWorker(GpuProcessInfo process, Guid vmId)
            => process.Name.Equals("vmwp.exe", StringComparison.OrdinalIgnoreCase)
                && DelimitedGuidRegex().Matches(process.CommandLine)
                    .Any(match => Guid.TryParse(match.Value, out Guid id) && id == vmId);
    }
}
