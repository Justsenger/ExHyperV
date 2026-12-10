using ExHyperV.Models;
using ExHyperV.Tools;
using System.Diagnostics;
using System.Text.RegularExpressions;

namespace ExHyperV.Services
{
    /// <summary>虚拟机列表中一项可选信息的读取问题。</summary>
    /// <param name="Component">受影响的信息类别，例如 GpuAssignments、PartitionableGpus、VideoControllerNames、SwitchNames 或 GuestIpAddresses。</param>
    /// <param name="Error">面向人的失败说明。</param>
    /// <param name="ErrorKind">业务失败类别；已确认对应可选类不存在时为 Unsupported。</param>
    /// <param name="ErrorSource">原生错误码所属来源。</param>
    /// <param name="Code">原生错误码；未提供时通常为 -1。</param>
    public sealed record VmQueryIssue(string Component, string Error, ApiErrorKind ErrorKind, ApiErrorSource ErrorSource, int Code);

    /// <summary>一次虚拟机清单视图，包含虚拟机及未完整取得的可选信息。</summary>
    /// <param name="VirtualMachines">按活动状态和名称排序的虚拟机列表。</param>
    /// <param name="Issues">可选读取失败或不支持的明细，必需读取失败不会产生成功结果。</param>
    public sealed record VmInventorySnapshot(IReadOnlyList<VmInstance> VirtualMachines, IReadOnlyList<VmQueryIssue> Issues)
    {
        /// <summary>本次列表所需的必需和可选读取均未报告问题。</summary>
        public bool IsComplete => Issues.Count == 0;
    }

    /// <summary>读取虚拟机列表并持有按需创建的性能计数器；调用者负责释放实例。</summary>
    /// <remarks>列表读取是一次性读取，性能更新是另行调用。计数器首次建立基线时标记 WarmingUp，仅有效样本用于更新数值。更新方法直接修改传入模型，缺测通过 PerformanceSample 等状态报告。DisposeAsync 会等待本实例进行中的计数器工作，释放后不能再开始性能采样，部分普通 WMI 查询不依赖计数器。</remarks>
    public partial class VmQueryService : IDisposable, IAsyncDisposable
    {
        /// <summary>虚拟机当前内存占用与压力、需求及来宾视角指标。</summary>
        public struct VmDynamicMemoryData {
            /// <summary>当前分配内存，单位 MiB；仅 AssignedSample.IsValid 时表示本次有效值。</summary>
            public long AssignedMiB;
            /// <summary>来宾可用内存百分比；仅 AvailableSample.IsValid 时有效。负数表示内存需求超过分配量，保留原值，不把缺失值截断成零。</summary>
            public int AvailablePercent;
            /// <summary>当前可用缓冲比例（相对于配置的目标缓冲百分比）；仅 AvailableBufferSample.IsValid 且启用动态内存时有效。</summary>
            public int AvailableBufferPercent;
            /// <summary>当前来宾内存需求，单位 MiB；仅 DemandSample.IsValid 时有效，大于 AssignedMiB 表示超额需求。</summary>
            public long DemandMiB;
            /// <summary>Hyper-V 动态内存平衡器报告的当前内存压力百分比；仅 PressureSample.IsValid 时有效，大于 100 表示需求超过来宾可见物理内存。</summary>
            public int PressurePercent;
            /// <summary>来宾操作系统当前可见的物理内存总量，单位 MiB；仅 GuestVisibleSample.IsValid 时有效。</summary>
            public long GuestVisibleMiB;
            /// <summary>来宾操作系统内部报告的可用内存，单位 MiB；仅 GuestAvailableSample.IsValid 时有效。</summary>
            public long GuestAvailableMiB;
            /// <summary>智能分页工作集当前占用量，单位 MiB；仅 SmartPagingSample.IsValid 时有效。</summary>
            public long SmartPagingMiB;
            /// <summary>已分配内存的本次读取状态及时间。</summary>
            public PerformanceSampleInfo? AssignedSample { get; init; }
            /// <summary>来宾可用百分比的本次读取状态及时间；可能独立于已分配内存缺测。</summary>
            public PerformanceSampleInfo? AvailableSample { get; init; }
            /// <summary>可用内存缓冲比例的本次读取状态及时间。</summary>
            public PerformanceSampleInfo? AvailableBufferSample { get; init; }
            /// <summary>内存需求的本次读取状态及时间。</summary>
            public PerformanceSampleInfo? DemandSample { get; init; }
            /// <summary>当前内存压力百分比的本次读取状态及时间。</summary>
            public PerformanceSampleInfo? PressureSample { get; init; }
            /// <summary>来宾可见物理内存的本次读取状态及时间。</summary>
            public PerformanceSampleInfo? GuestVisibleSample { get; init; }
            /// <summary>来宾可用内存容量的本次读取状态及时间。</summary>
            public PerformanceSampleInfo? GuestAvailableSample { get; init; }
            /// <summary>智能分页工作集占用的本次读取状态及时间。</summary>
            public PerformanceSampleInfo? SmartPagingSample { get; init; }
        }
        private readonly SemaphoreSlim _networkSampleGate = new(1, 1);
        private readonly object _counterLifetimeLock = new();
        private int _activeCounterSamples;
        private bool _closingCounters;
        private TaskCompletionSource<bool>? _counterSamplesDrained;
        private Task? _disposeTask;
        private readonly bool _useNativeBatch;
        private PdhCounterBatch? _gpuPdhBatch, _networkPdhBatch;
        private Dictionary<string, NetworkRawBaseline>? _networkRawBaselines;
        private List<string>? _staleGpuKeys, _staleNetworkKeys;
        private ulong _gpuSampleGeneration, _networkSampleGeneration;

        private const string GuidPattern = @"[0-9A-Fa-f]{8}-(?:[0-9A-Fa-f]{4}-){3}[0-9A-Fa-f]{12}";
        [GeneratedRegex(GuidPattern, RegexOptions.CultureInvariant)]
        private static partial Regex GuidRegex();
        [GeneratedRegex(@"(?<![0-9A-Fa-f])" + GuidPattern + @"(?![0-9A-Fa-f])", RegexOptions.CultureInvariant)]
        private static partial Regex DelimitedGuidRegex();

        private readonly Func<string, bool> _counterCategoryExists;
        private readonly Func<string, string[]> _getCounterInstances;
        private readonly Func<string, string, string, IUsageCounter> _createCounter;
        private readonly Func<Task<ApiResponse<List<GpuProcessInfo>>>> _queryGpuProcesses;
        private readonly Func<uint, uint, string?> _resolveGpuLuidDeviceId;

        /// <summary>建立独立的查询与性能计数器拥有者；不启动自动刷新循环。</summary>
        public VmQueryService() : this(PerformanceCounterCategory.Exists,
            category => new PerformanceCounterCategory(category).GetInstanceNames(),
            (category, counter, instance) => new UsageCounter(category, counter, instance)) { _useNativeBatch = true; }

        internal VmQueryService(Func<string, bool> categoryExists, Func<string, string[]> getInstances,
            Func<string, string, string, IUsageCounter> createCounter,
            Func<Task<ApiResponse<List<GpuProcessInfo>>>>? queryGpuProcesses = null,
            Func<uint, uint, string?>? resolveGpuLuidDeviceId = null)
        {
            _useNativeBatch = false;
            _counterCategoryExists = categoryExists;
            _getCounterInstances = getInstances;
            _createCounter = createCounter;
            _queryGpuProcesses = queryGpuProcesses ?? QueryGpuProcessesAsync;
            _resolveGpuLuidDeviceId = resolveGpuLuidDeviceId ?? DxgiGpuMemory.ReadInstanceId;
        }

        internal interface IUsageCounter : IDisposable
        {
            string InstanceName { get; }
            float NextValue();
        }

        private sealed class UsageCounter(string category, string counter, string instance) : IUsageCounter
        {
            private readonly PerformanceCounter _counter = new(category, counter, instance, true);
            public string InstanceName => _counter.InstanceName;
            public float NextValue() => _counter.NextValue();
            public void Dispose() => _counter.Dispose();
        }

        private static PerformanceSampleState InactivePerformanceState(VmInstance vm)
            => vm.State is VmState.PoweredOff or VmState.Saved or VmState.Suspended or VmState.FastSaved
                or VmState.Hibernated or VmState.NotApplicable ? PerformanceSampleState.NotApplicable : PerformanceSampleState.Unavailable;

        private void BeginCounterSample()
        {
            lock (_counterLifetimeLock)
            {
                ThrowIfCountersClosing();
                _activeCounterSamples++;
            }
        }

        private void EndCounterSample()
        {
            lock (_counterLifetimeLock)
            {
                if (--_activeCounterSamples == 0 && _closingCounters)
                    _counterSamplesDrained?.TrySetResult(true);
            }
        }

        private void ThrowIfCountersClosing()
        {
            ObjectDisposedException.ThrowIf(Volatile.Read(ref _closingCounters), this);
        }

        /// <summary>停止接受新的性能采样，等待进行中的计数器访问结束并释放计数器。</summary>
        public ValueTask DisposeAsync()
        {
            lock (_counterLifetimeLock)
            {
                if (_disposeTask != null) return new ValueTask(_disposeTask);
                Volatile.Write(ref _closingCounters, true);
                Task drained = _activeCounterSamples == 0 ? Task.CompletedTask
                    : (_counterSamplesDrained = new(TaskCreationOptions.RunContinuationsAsynchronously)).Task;
                _disposeTask = ReleaseCountersAsync(drained);
                return new ValueTask(_disposeTask);
            }
        }

        /// <summary>同步等待异步释放完成，回收本实例的性能计数器。</summary>
        public void Dispose() => DisposeAsync().AsTask().GetAwaiter().GetResult();

        private async Task ReleaseCountersAsync(Task drained)
        {
            await drained.ConfigureAwait(false);
            List<Exception> errors = [];
            try { ResetGpuBatch(); }
            catch (Exception error) { errors.Add(error); }
            try { ResetNetworkBatch(); }
            catch (Exception error) { errors.Add(error); }
            try { ClearCounters(_gpuCounters); }
            catch (Exception error) { errors.Add(error); }
            _gpuCounterOwners.Clear();
            try { ClearCounters(_networkCounters); }
            catch (Exception error) { errors.Add(error); }
            // No admitted sample can still be queued on either gate after drained.
            _gpuSampleGate.Dispose();
            _networkSampleGate.Dispose();
            if (errors.Count != 0) throw new AggregateException(errors);
        }

        private static void ClearCounters<T>(List<T> counters) where T : IDisposable
        {
            List<Exception>? errors = null;
            foreach (var counter in counters)
            {
                try { counter.Dispose(); }
                catch (Exception error) { (errors ??= []).Add(error); }
            }
            counters.Clear();
            if (errors != null) throw new AggregateException(errors);
        }
    }
}
