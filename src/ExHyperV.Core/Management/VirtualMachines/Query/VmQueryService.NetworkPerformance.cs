using ExHyperV.Models;
using ExHyperV.Tools;

namespace ExHyperV.Services
{
    public partial class VmQueryService
    {
        private PdhCounterSlot _networkSentSlot, _networkReceivedSlot;
        private readonly record struct NetworkRawBaseline(string AdapterId, PdhRawCounter Sent, PdhRawCounter Received,
            bool HasSent, bool HasReceived, ulong Generation);
        private const string NetworkPerfCategory = "Hyper-V Virtual Network Adapter";
        private const string NetworkSentCounter = "Bytes Sent/sec";
        private const string NetworkReceivedCounter = "Bytes Received/sec";
        private readonly List<NetworkCounterSet> _networkCounters = new();

        private sealed class NetworkCounterSet : IDisposable
        {
            public string AdapterId { get; }
            public IUsageCounter Sent { get; }
            public IUsageCounter Received { get; }

            public NetworkCounterSet(string adapterId, string instanceName,
                Func<string, string, string, IUsageCounter> createCounter)
            {
                AdapterId = adapterId;
                Sent = createCounter(NetworkPerfCategory, NetworkSentCounter, instanceName);
                try { Received = createCounter(NetworkPerfCategory, NetworkReceivedCounter, instanceName); }
                catch { Sent.Dispose(); throw; }
            }

            public void Dispose()
            {
                try { Sent.Dispose(); }
                finally { Received.Dispose(); }
            }
        }

        /// <summary>采样网络性能计数器，将收发速率写入传入的虚拟机模型。</summary>
        /// <param name="vms">要采样的虚拟机集合；更新方法会修改其中对应性能字段，调用者负责安排呈现线程。</param>
        /// <remarks>模型中的收发速率采用字节/秒。此方法不建立自动定时器，调用者决定采样间隔。首次建立计数器标记 WarmingUp；只有收发均有效才更新两个速率及 HasNetworkSpeedSample。缺测时保留旧数值，PerformanceSample 说明本次状态。</remarks>
        /// <exception cref="ObjectDisposedException">实例已开始释放，不能再开始网络性能采样。</exception>
        public async Task UpdateNetworkPerformanceAsync(IEnumerable<VmInstance> vms)
        {
            BeginCounterSample();
            try
            {
                await _networkSampleGate.WaitAsync().ConfigureAwait(false);
                try
                {
                    ThrowIfCountersClosing();
                    SampleNetworkPerformance(vms);
                }
                finally { _networkSampleGate.Release(); }
            }
            finally { EndCounterSample(); }
        }

        private void SampleNetworkPerformance(IEnumerable<VmInstance> vms)
        {
            var machines = vms.ToArray();
            var observedAt = DateTimeOffset.UtcNow;
            foreach (var vm in machines)
                foreach (var adapter in vm.NetworkAdapters)
                {
                    adapter.HasNetworkSpeedSample = false;
                    adapter.PerformanceSample = new(vm.IsRunning ? PerformanceSampleState.Unavailable
                        : InactivePerformanceState(vm), observedAt);
                }
            var adapters = machines.Where(vm => vm.IsRunning).SelectMany(vm => vm.NetworkAdapters).ToArray();

            try
            {
                if (_useNativeBatch)
                {
                    SampleNetworkNative(adapters, observedAt);
                    return;
                }
                if (!_counterCategoryExists(NetworkPerfCategory))
                {
                    foreach (var adapter in adapters)
                        adapter.PerformanceSample = new(PerformanceSampleState.Unsupported, observedAt, SR.Query_AdapterCountersUnavailable);
                    return;
                }
                var instances = _getCounterInstances(NetworkPerfCategory);
                var bindings = BindNetworkAdapters(adapters, instances, observedAt);
                foreach (var stale in _networkCounters.Where(counter => !bindings.Any(binding =>
                    binding.Adapter.Id.Equals(counter.AdapterId, StringComparison.OrdinalIgnoreCase)
                    && binding.Name.Equals(counter.Sent.InstanceName, StringComparison.OrdinalIgnoreCase))).ToArray())
                {
                    _networkCounters.Remove(stale);
                    stale.Dispose();
                }
                foreach (var binding in bindings)
                {
                    var adapter = binding.Adapter;
                    var counter = _networkCounters.FirstOrDefault(item => item.AdapterId.Equals(adapter.Id, StringComparison.OrdinalIgnoreCase)
                        && item.Sent.InstanceName.Equals(binding.Name, StringComparison.OrdinalIgnoreCase));
                    try
                    {
                        if (counter == null)
                        {
                            counter = new NetworkCounterSet(adapter.Id, binding.Name, _createCounter);
                            counter.Sent.NextValue();
                            counter.Received.NextValue();
                            _networkCounters.Add(counter);
                            adapter.PerformanceSample = new(PerformanceSampleState.WarmingUp, observedAt);
                            continue;
                        }
                        float sent = counter.Sent.NextValue();
                        float received = counter.Received.NextValue();
                        if (!float.IsFinite(sent) || !float.IsFinite(received) || sent < 0 || received < 0
                            || (double)sent >= ulong.MaxValue || (double)received >= ulong.MaxValue)
                            throw new InvalidDataException(SR.Query_AdapterThroughputSampleInvalid);
                        adapter.SendBytesPerSecond = (ulong)sent;
                        adapter.ReceiveBytesPerSecond = (ulong)received;
                        adapter.HasNetworkSpeedSample = true;
                        adapter.PerformanceSample = new(PerformanceSampleState.Valid, observedAt);
                    }
                    catch (Exception ex)
                    {
                        adapter.PerformanceSample = new(PerformanceSampleState.Failed, observedAt, ex.Message);
                        if (counter != null)
                        {
                            _networkCounters.Remove(counter);
                            try { counter.Dispose(); } catch (Exception diagnosticError) { CoreDiagnostics.Report("NetworkCounterCleanupFailed", error: diagnosticError); }
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                foreach (var adapter in adapters)
                {
                    adapter.HasNetworkSpeedSample = false;
                    adapter.PerformanceSample = new(PerformanceSampleState.Failed, observedAt, ex.Message);
                }
            }
        }

        private static List<(VmNetworkAdapter Adapter, string Name)> BindNetworkAdapters(VmNetworkAdapter[] adapters,
            IEnumerable<string> instances, DateTimeOffset observedAt)
        {
            var bindings = new List<(VmNetworkAdapter Adapter, string Name)>();
            foreach (var adapter in adapters)
            {
                var matches = FindNetworkCounterInstances(adapter.Id, instances);
                if (matches.Length != 1)
                {
                    adapter.PerformanceSample = new(matches.Length > 1 ? PerformanceSampleState.Ambiguous
                        : PerformanceSampleState.Unavailable, observedAt, SR.Query_UniqueAdapterCounterNotFound);
                    continue;
                }
                bindings.Add((adapter, matches[0]));
            }
            var repeatedIds = bindings.GroupBy(binding => binding.Adapter.Id, StringComparer.OrdinalIgnoreCase)
                .Where(group => group.Count() > 1).Select(group => group.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var repeatedNames = bindings.GroupBy(binding => binding.Name, StringComparer.OrdinalIgnoreCase)
                .Where(group => group.Count() > 1).Select(group => group.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (var repeated in bindings.Where(binding => repeatedIds.Contains(binding.Adapter.Id) || repeatedNames.Contains(binding.Name)))
                repeated.Adapter.PerformanceSample = new(PerformanceSampleState.Ambiguous, observedAt, SR.Query_AdapterCounterMultipleTargets);
            bindings.RemoveAll(binding => repeatedIds.Contains(binding.Adapter.Id) || repeatedNames.Contains(binding.Name));
            return bindings;
        }

        private void ResetNetworkBatch()
        {
            _networkPdhBatch?.Dispose();
            _networkPdhBatch = null;
            _networkRawBaselines?.Clear();
        }

        private void SampleNetworkNative(VmNetworkAdapter[] adapters, DateTimeOffset observedAt)
        {
            if (adapters.Length == 0)
            {
                _networkRawBaselines?.Clear();
                return;
            }
            if (_networkPdhBatch == null)
            {
                _networkPdhBatch = new();
                _networkSentSlot = _networkPdhBatch.AddEnglishCounter(@"\Hyper-V Virtual Network Adapter(*)\Bytes Sent/sec");
                _networkReceivedSlot = _networkPdhBatch.AddEnglishCounter(@"\Hyper-V Virtual Network Adapter(*)\Bytes Received/sec");
                if (_networkSentSlot.State == PdhAddCounterState.Failed || _networkReceivedSlot.State == PdhAddCounterState.Failed)
                {
                    uint error = _networkSentSlot.State == PdhAddCounterState.Failed ? _networkSentSlot.Status : _networkReceivedSlot.Status;
                    ResetNetworkBatch();
                    throw new InvalidOperationException(SR.Query_AdapterCounterAddFailed(error));
                }
            }
            if (!_networkSentSlot.IsAdded && !_networkReceivedSlot.IsAdded)
            {
                foreach (var adapter in adapters)
                    adapter.PerformanceSample = new(PerformanceSampleState.Unsupported, observedAt, SR.Query_AdapterCountersUnavailable);
                return;
            }
            if (!_networkPdhBatch.Collect(out uint status))
            {
                ResetNetworkBatch();
                throw new InvalidOperationException(SR.Query_AdapterCounterCollectFailed(status));
            }
            var sent = ReadNetworkItems(_networkSentSlot);
            var received = ReadNetworkItems(_networkReceivedSlot);
            var names = sent.Keys.Union(received.Keys, StringComparer.OrdinalIgnoreCase).ToArray();
            var baselines = _networkRawBaselines ??= new(StringComparer.OrdinalIgnoreCase);
            ulong generation = ++_networkSampleGeneration;
            foreach (var (adapter, name) in BindNetworkAdapters(adapters, names, observedAt))
            {
                bool hasSent = sent.TryGetValue(name, out var tx);
                bool hasReceived = received.TryGetValue(name, out var rx);
                if (tx.Duplicate || rx.Duplicate)
                {
                    adapter.PerformanceSample = new(PerformanceSampleState.Ambiguous, observedAt, SR.Query_DuplicateAdapterCounterInstance);
                    continue;
                }
                if (!hasSent || !hasReceived || !tx.Raw.IsValid || !rx.Raw.IsValid)
                {
                    adapter.PerformanceSample = new(PerformanceSampleState.Failed, observedAt, SR.Query_AdapterThroughputSampleInvalid);
                    continue;
                }
                if (baselines.TryGetValue(name, out var previous) && previous.HasSent && previous.HasReceived
                    && string.Equals(previous.AdapterId, adapter.Id, StringComparison.OrdinalIgnoreCase))
                {
                    if (!_networkPdhBatch.TryCalculateDouble(_networkSentSlot.Handle, tx.Raw, previous.Sent, false, out double send, out _)
                        || !_networkPdhBatch.TryCalculateDouble(_networkReceivedSlot.Handle, rx.Raw, previous.Received, false, out double receive, out _)
                        || send >= ulong.MaxValue || receive >= ulong.MaxValue)
                    {
                        adapter.PerformanceSample = new(PerformanceSampleState.Failed, observedAt, SR.Query_AdapterThroughputSampleInvalid);
                        continue;
                    }
                    adapter.SendBytesPerSecond = (ulong)send;
                    adapter.ReceiveBytesPerSecond = (ulong)receive;
                    adapter.HasNetworkSpeedSample = true;
                    adapter.PerformanceSample = new(PerformanceSampleState.Valid, observedAt);
                }
                else adapter.PerformanceSample = new(PerformanceSampleState.WarmingUp, observedAt);
                baselines[name] = new(adapter.Id, tx.Raw, rx.Raw, true, true, generation);
            }
            var stale = _staleNetworkKeys ??= [];
            foreach (var pair in baselines)
                if (pair.Value.Generation != generation) stale.Add(pair.Key);
            foreach (var key in stale) baselines.Remove(key);
            stale.Clear();
        }

        private Dictionary<string, (PdhRawCounter Raw, bool Duplicate)> ReadNetworkItems(PdhCounterSlot slot)
        {
            var items = new Dictionary<string, (PdhRawCounter Raw, bool Duplicate)>(StringComparer.OrdinalIgnoreCase);
            if (slot.IsAdded && !_networkPdhBatch!.TryForEachRawItem(slot.Handle, ref items, Visit, out uint status))
            {
                ResetNetworkBatch();
                throw new InvalidOperationException(SR.Query_AdapterCounterReadFailed(status));
            }
            return items;

            static void Visit(ReadOnlySpan<char> name, in PdhRawCounter raw,
                ref Dictionary<string, (PdhRawCounter Raw, bool Duplicate)> items)
            {
                var lookup = items.GetAlternateLookup<ReadOnlySpan<char>>();
                lookup[name] = (raw, lookup.ContainsKey(name));
            }
        }

        private static string? FindNetworkCounterInstance(string adapterId, IEnumerable<string> instances)
        {
            var matches = FindNetworkCounterInstances(adapterId, instances);
            return matches.Length == 1 ? matches[0] : null;
        }

        internal static string[] FindNetworkCounterInstances(string adapterId, IEnumerable<string> instances)
        {
            var ids = GuidRegex().Matches(adapterId)
                .Select(m => m.Value).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            // InstanceID 的第一个 GUID 是 VM，后续 GUID 才是网卡；只用网卡 GUID，避免同 VM 多网卡串号。
            if (ids.Count > 1) ids = ids.Skip(1).ToList();
            return instances
                .Where(instance => DelimitedGuidRegex().Matches(instance)
                    .Any(match => ids.Contains(match.Value, StringComparer.OrdinalIgnoreCase)))
                .ToArray();
        }
    }
}
