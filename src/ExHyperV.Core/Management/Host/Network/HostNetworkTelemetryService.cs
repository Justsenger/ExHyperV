using System.Diagnostics;
using ExHyperV.Models;

namespace ExHyperV.Services;

/// <summary>网络接口或虚拟交换机的实时吞吐采样。</summary>
/// <param name="BytesSentPerSec">每秒发送字节数（Bytes/sec）。<fielddoc><meaning>最近采样周期内的每秒发送字节速率。</meaning><unit>Bytes/sec（字节每秒）。</unit></fielddoc></param>
/// <param name="BytesReceivedPerSec">每秒接收字节数（Bytes/sec）。<fielddoc><meaning>最近采样周期内的每秒接收字节速率。</meaning><unit>Bytes/sec（字节每秒）。</unit></fielddoc></param>
/// <param name="TotalBytesPerSec">每秒总字节数（Bytes/sec）。<fielddoc><meaning>发送与接收字节速率之和。</meaning><unit>Bytes/sec（字节每秒）。</unit></fielddoc></param>
public sealed record NetworkThroughputSample(double BytesSentPerSec, double BytesReceivedPerSec, double TotalBytesPerSec);

/// <summary>吞吐观测及其时间。仅有效观测含有速率值。</summary>
/// <param name="Sample">采样状态和 UTC 观测时间。</param>
/// <param name="Throughput">有效观测的收发速率，预热或缺测时为 null。</param>
public sealed record NetworkThroughputReading(PerformanceSampleInfo Sample, NetworkThroughputSample? Throughput);

/// <summary>按实例维护宿主网络计数器的采样基线。</summary>
public sealed class HostNetworkTelemetryService : IDisposable
{
    private readonly object gate = new();
    private readonly Dictionary<string, CounterPair> counters = new(StringComparer.OrdinalIgnoreCase);
    private bool disposed;
    private readonly Func<IReadOnlyList<HostInterfaceRow>> readInterfaces;
    private readonly TimeProvider clock;
    private readonly Func<string[]?> readSwitchInstances;
    private readonly Dictionary<Guid, (HostInterfaceRow Row, long Timestamp)> baselines = [];

    /// <summary>建立本机接口与虚拟交换机的独立吞吐采样器。</summary>
    public HostNetworkTelemetryService() : this(HostInterfaceTable.Read, TimeProvider.System) { }

    internal HostNetworkTelemetryService(Func<IReadOnlyList<HostInterfaceRow>> readInterfaces, TimeProvider clock,
        Func<string[]?>? readSwitchInstances = null)
    {
        this.readInterfaces = readInterfaces;
        this.clock = clock;
        this.readSwitchInstances = readSwitchInstances ?? (() => PerformanceCounterCategory.Exists("Hyper-V Virtual Switch")
            ? new PerformanceCounterCategory("Hyper-V Virtual Switch").GetInstanceNames() : null);
    }

    private sealed class CounterPair : IDisposable
    {
        private readonly PerformanceCounter tx;
        private readonly PerformanceCounter rx;
        private bool primed;

        public CounterPair(string category, string instance)
        {
            tx = new(category, "Bytes Sent/sec", instance, true);
            try { rx = new(category, "Bytes Received/sec", instance, true); }
            catch { tx.Dispose(); throw; }
        }

        public NetworkThroughputReading Read()
        {
            float sent = tx.NextValue();
            float received = rx.NextValue();
            var reading = ClassifySample(primed, sent, received, DateTimeOffset.UtcNow);
            primed = true;
            return reading;
        }

        public void Dispose()
        {
            tx.Dispose();
            rx.Dispose();
        }
    }

    internal static NetworkThroughputReading ClassifySample(bool primed, float sent, float received, DateTimeOffset now)
    {
        if (!primed) return new(new(PerformanceSampleState.WarmingUp, now), null);
        if (!float.IsFinite(sent) || !float.IsFinite(received) || sent < 0 || received < 0)
            return new(new(PerformanceSampleState.Unavailable, now), null);
        return new(new(PerformanceSampleState.Valid, now), new(sent, received, (double)sent + received));
    }

    internal static string NormalizePerfInstanceName(string name)
        => PerfCounterInstanceName.Normalize(name);

    /// <summary>按交换机显示名读取唯一对应的背板计数器。</summary>
    /// <param name="switchName">交换机显示名，必须能唯一匹配计数器实例。</param>
    /// <returns>采样状态、时间和有效时的每秒收发字节数。</returns>
    public NetworkThroughputReading GetSwitchThroughput(string switchName) =>
        SampleSwitch(switchName);

    /// <summary>按接口描述读取唯一对应的适配器计数器。</summary>
    /// <param name="interfaceDescription">宿主网卡的接口描述。</param>
    /// <returns>采样状态、时间和有效时的每秒收发字节数。</returns>
    public NetworkThroughputReading GetAdapterThroughput(string interfaceDescription)
    {
        if (Guid.TryParse(interfaceDescription, out var id)) return GetAdapterThroughput(id);
        lock (gate)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            try
            {
                var rows = readInterfaces();
                var matches = rows.Where(row => row.Description.Equals(interfaceDescription, StringComparison.OrdinalIgnoreCase)
                    || row.Name.Equals(interfaceDescription, StringComparison.OrdinalIgnoreCase)
                    || NormalizePerfInstanceName(row.Description).Equals(interfaceDescription, StringComparison.OrdinalIgnoreCase)).ToArray();
                Prune(rows);
                if (matches.Length != 1)
                    return new(new(matches.Length == 0 ? PerformanceSampleState.Unavailable : PerformanceSampleState.Ambiguous,
                        clock.GetUtcNow()), null);
                return Observe(matches[0], clock.GetTimestamp(), clock.GetUtcNow());
            }
            catch (Exception ex)
            {
                baselines.Clear();
                return new(new(PerformanceSampleState.Unavailable, clock.GetUtcNow(), ex.Message), null);
            }
        }
    }

    /// <summary>读取一个稳定接口 GUID 的收发速率。</summary>
    /// <param name="connectionId">宿主接口的连接 GUID。</param>
    /// <returns>首次有效观测预热，离线或消失时缺测。</returns>
    public NetworkThroughputReading GetAdapterThroughput(Guid connectionId) =>
        GetAdapterThroughput([connectionId])[connectionId];

    /// <summary>用一次接口表快照采集多个端口的收发速率。</summary>
    /// <param name="connectionIds">待观测接口的稳定 GUID 集合。</param>
    /// <returns>以请求的接口 GUID 为键的状态、观测时间和每秒收发字节数。</returns>
    public IReadOnlyDictionary<Guid, NetworkThroughputReading> GetAdapterThroughput(IEnumerable<Guid> connectionIds)
    {
        var ids = connectionIds.Distinct().ToArray();
        lock (gate)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            var now = clock.GetUtcNow();
            try
            {
                var rows = readInterfaces();
                var timestamp = clock.GetTimestamp();
                Prune(rows);
                var byId = rows.ToLookup(row => row.Id);
                var readings = new Dictionary<Guid, NetworkThroughputReading>();
                foreach (var id in ids)
                {
                    var matches = byId[id];
                    if (matches.Count() <= 1) readings[id] = Observe(matches.FirstOrDefault(), timestamp, now);
                    else
                    {
                        baselines.Remove(id);
                        readings[id] = new(new(PerformanceSampleState.Ambiguous, now), null);
                    }
                }
                return readings;
            }
            catch (Exception ex)
            {
                baselines.Clear();
                return ids.ToDictionary(id => id, _ => new NetworkThroughputReading(new(PerformanceSampleState.Unavailable, now, ex.Message), null));
            }
        }
    }

    private void Prune(IReadOnlyList<HostInterfaceRow> rows)
    {
        var online = rows.Where(row => row.Online).Select(row => row.Id).ToHashSet();
        foreach (var id in baselines.Keys.Where(id => !online.Contains(id)).ToArray()) baselines.Remove(id);
    }

    private NetworkThroughputReading Observe(HostInterfaceRow? row, long timestamp, DateTimeOffset now)
    {
        if (row is not { Online: true }) return new(new(PerformanceSampleState.Unavailable, now), null);
        bool primed = baselines.TryGetValue(row.Id, out var previous);
        baselines[row.Id] = (row, timestamp);
        if (!primed || previous.Row.Luid != row.Luid || previous.Row.Index != row.Index ||
            row.Sent < previous.Row.Sent || row.Received < previous.Row.Received || timestamp <= previous.Timestamp)
            return new(new(PerformanceSampleState.WarmingUp, now), null);
        double seconds = clock.GetElapsedTime(previous.Timestamp, timestamp).TotalSeconds;
        double sent = (row.Sent - previous.Row.Sent) / seconds;
        double received = (row.Received - previous.Row.Received) / seconds;
        return new(new(PerformanceSampleState.Valid, now), new(sent, received, sent + received));
    }

    private NetworkThroughputReading SampleSwitch(string name)
    {
        const string category = "Hyper-V Virtual Switch";
        lock (gate)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            string key = category + "/" + name;
            try
            {
                var instances = readSwitchInstances();
                if (instances == null) return Missing(PerformanceSampleState.Unsupported);
                string expected = name;
                var matches = instances.Where(instance => instance.Equals(expected, StringComparison.OrdinalIgnoreCase)
                    || instance.StartsWith(expected + "#", StringComparison.OrdinalIgnoreCase)
                    && int.TryParse(instance.AsSpan(expected.Length + 1), out _)).ToArray();
                if (matches.Length != 1 || !matches[0].Equals(expected, StringComparison.OrdinalIgnoreCase))
                    return Missing(matches.Length == 0 ? PerformanceSampleState.Unavailable : PerformanceSampleState.Ambiguous);
                if (!counters.TryGetValue(key, out var pair))
                    counters.Add(key, pair = new CounterPair(category, matches[0]));
                return pair.Read();
            }
            catch (Exception error)
            {
                return Missing(PerformanceSampleState.Failed, error.Message);
            }

            NetworkThroughputReading Missing(PerformanceSampleState state, string? error = null)
            {
                if (counters.Remove(key, out var old)) old.Dispose();
                return new(new(state, DateTimeOffset.UtcNow, error), null);
            }
        }
    }

    /// <summary>等待正在读取的样本完成，释放本实例的计数器并重新建立采样基线。</summary>
    public void Reset()
    {
        lock (gate)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            Clear();
        }
    }

    private void Clear()
    {
        foreach (var pair in counters.Values) pair.Dispose();
        counters.Clear();
        baselines.Clear();
    }

    /// <summary>等待正在读取的样本完成，释放本实例的计数器。</summary>
    public void Dispose()
    {
        lock (gate)
        {
            disposed = true;
            Clear();
        }
    }
}
