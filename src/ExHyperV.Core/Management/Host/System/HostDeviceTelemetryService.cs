using System.Net.NetworkInformation;
using System.Net.Sockets;
using ExHyperV.Tools;

namespace ExHyperV.Services;

/// <summary>一个采样间隔内的物理磁盘负载与吞吐量。</summary>
/// <param name="ActivePercent">物理磁盘活动时间百分比。</param>
/// <param name="ReadBytesPerSec">最近采样窗口的每秒读取字节数。</param>
/// <param name="WriteBytesPerSec">最近采样窗口的每秒写入字节数。</param>
public sealed record HostDiskActivity(double ActivePercent, double ReadBytesPerSec, double WriteBytesPerSec);

/// <summary>与同一 PnP 设备精确关联的 GPU 引擎占用率与显存用量，缺测引擎或显存指标保留空值。</summary>
/// <param name="Pct3D">最忙 3D 引擎的占用百分比，缺测时为 null。</param>
/// <param name="PctCopy">最忙复制引擎的占用百分比，缺测时为 null。</param>
/// <param name="PctEnc">最忙视频编码引擎的占用百分比，缺测时为 null。</param>
/// <param name="PctDec">最忙视频解码引擎的占用百分比，缺测时为 null。</param>
/// <param name="DedicatedMemoryUsedBytes">该物理适配器当前已占用的专用显存字节数，缺测时为 null。</param>
/// <param name="SharedMemoryUsedBytes">该物理适配器当前已占用的共享系统显存字节数，缺测时为 null。</param>
/// <param name="LocalMemoryUsedBytes">该物理适配器本地段当前已占用显存字节数，缺测时为 null。</param>
/// <param name="CommittedMemoryBytes">该物理适配器当前总提交显存字节数，缺测时为 null。</param>
/// <param name="PctCompute">最忙计算引擎（含 NPU）的占用百分比，缺测时为 null。</param>
public sealed record HostGpuActivity(
    double? Pct3D,
    double? PctCopy,
    double? PctEnc,
    double? PctDec,
    ulong? DedicatedMemoryUsedBytes = null,
    ulong? SharedMemoryUsedBytes = null,
    ulong? LocalMemoryUsedBytes = null,
    ulong? CommittedMemoryBytes = null,
    double? PctCompute = null)
{
    /// <summary>该适配器按物理节点区分的引擎读数，包括驱动自定义类型。</summary>
    public IReadOnlyList<HostGpuNodeActivity> Nodes { get; init; } = [];
}

/// <summary>单个物理引擎的读数。节点号仅在当前适配器内唯一。</summary>
/// <param name="Index">Windows 节点号。</param>
/// <param name="RawName">驱动或计数器原名。</param>
/// <param name="Family">不依赖显示语言的分组标识。</param>
/// <param name="Label">本地化类别名称。</param>
/// <param name="Percent">该节点上所有进程的合计占用率，缺测为空。</param>
public sealed record HostGpuNodeActivity(int Index, string RawName, string Family, string Label, double? Percent);

/// <summary>单个 GPU 物理适配器上的实时显存计数聚合（单位为字节）。</summary>
internal sealed record HostGpuMemoryReading(
    ulong? DedicatedBytes,
    ulong? SharedBytes,
    ulong? LocalBytes,
    ulong? CommittedBytes);

/// <summary>本机网卡可读取的 IPv4 和物理地址。</summary>
/// <param name="IPv4">接口报告的首个非回环 IPv4 地址，缺失时为空字符串。</param>
/// <param name="Mac">接口报告的物理地址文本。</param>
public sealed record HostAdapterAddress(string IPv4, string Mac);

/// <summary>持有一段可见采样期的性能计数器。顺序调用，结束该采样期时释放实例。</summary>
public sealed class HostDeviceTelemetryService : IDisposable
{
    private PdhCounterBatch? batch;
    private PdhCounterSlot freqSlot, diskActiveSlot, diskReadSlot, diskWriteSlot, gpuEngineSlot;
    private PdhCounterSlot gpuAdapterDedSlot, gpuAdapterSharedSlot, gpuAdapterCommittedSlot, gpuLocalMemSlot;
    private readonly Dictionary<string, RawSample> diskActive = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, RawSample> diskRead = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, RawSample> diskWrite = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, RawSample> gpuEngineBaselines = new(StringComparer.OrdinalIgnoreCase);
    private readonly GpuEngineOccurrences gpuOccurrences = new();
    private readonly HostGpuNodeSampler gpuNodes = new();
    private readonly D3dkmtTelemetryReader d3dkmtFallback = new();
    private readonly List<string> staleKeys = [];
    private ulong generation;
    private readonly record struct RawSample(PdhRawCounter Raw, ulong Generation, double? Value, bool Invalid, int DiskNumber);
    private bool countersAttached;
    private bool disposed;

    /// <summary>按真实实例读取频率、磁盘和 GPU。预热、失败和无法归属的读数为空或缺项。</summary>
    /// <param name="diskNumbers">要返回活动读数的物理磁盘编号集合。</param>
    /// <returns>当前频率（GHz）、按物理盘号归属的磁盘读数和按设备实例归属的 GPU 读数。</returns>
    public (double? CpuGHz, IReadOnlyDictionary<int, HostDiskActivity> Disks, IReadOnlyDictionary<string, HostGpuActivity> Gpus)
        Read(IReadOnlyCollection<int> diskNumbers)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        var disks = new Dictionary<int, HostDiskActivity>();
        if (!countersAttached) AttachCounters();
        if (!batch!.Collect(out _))
        {
            ResetBatch();
            return (null, disks, new Dictionary<string, HostGpuActivity>());
        }
        generation++;
        double? frequency = freqSlot.IsAdded && batch.TryReadFormattedDouble(freqSlot.Handle, out double mhz, out _) && mhz > 0
            ? mhz / 1000 : null;

        ReadDisk(diskActiveSlot, diskActive);
        ReadDisk(diskReadSlot, diskRead);
        ReadDisk(diskWriteSlot, diskWrite);
        foreach (var (name, sample) in diskActive)
        {
            if (sample.Value is double active && diskRead.GetValueOrDefault(name).Value is double read
                && diskWrite.GetValueOrDefault(name).Value is double write)
                disks[sample.DiskNumber] = new(Math.Min(100, active), read, write);
        }

        var gpuReadings = new List<(string Device, int Engine, int Kind, double? Percent)>();
        var counterNames = new Dictionary<(string Device, int Engine), string>();
        var identities = new Dictionary<(uint High, uint Low), string?>();
        string? ResolveDevice((uint High, uint Low) luid)
        {
            if (luid == default) return null;
            if (!identities.TryGetValue(luid, out var id))
                identities[luid] = id = DxgiGpuMemory.ReadInstanceId(luid.High, luid.Low);
            return id;
        }

        if (gpuEngineSlot.IsAdded)
        {
            var slot = gpuEngineSlot;
            batch.TryForEachRawItem(slot.Handle, ref slot, VisitEngine, out _);
        }
        Prune(gpuEngineBaselines);
        gpuOccurrences.Prune(generation);
        var memory = new Dictionary<string, HostGpuMemoryReading>(StringComparer.OrdinalIgnoreCase);
        ReadMemory(gpuAdapterDedSlot, 0);
        ReadMemory(gpuAdapterSharedSlot, 1);
        ReadMemory(gpuLocalMemSlot, 2);
        ReadMemory(gpuAdapterCommittedSlot, 3);

        // GPU-PV / NPU-PV 半虚拟化适配器与部分 ComputeOnly NPU 不会出现在 PDH 计数器中，使用 WDDM D3DKMTQueryStatistics 补采。
        var pdhCoveredDevices = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var r in gpuReadings) pdhCoveredDevices.Add(r.Device);
        foreach (var k in memory.Keys) pdhCoveredDevices.Add(k);
        d3dkmtFallback.ReadMissingAdapters(pdhCoveredDevices, gpuReadings, memory);

        var activities = GroupGpuReadings(gpuReadings, memory);
        gpuNodes.Append(activities, gpuReadings, counterNames);
        return (frequency, disks, activities);

        void ReadDisk(PdhCounterSlot slot, Dictionary<string, RawSample> baselines)
        {
            if (diskNumbers.Count > 0 && slot.IsAdded)
                batch.TryForEachRawItem(slot.Handle, ref slot, Visit, out _);
            Prune(baselines);

            void Visit(ReadOnlySpan<char> name, in PdhRawCounter raw, ref PdhCounterSlot counter)
            {
                int space = name.IndexOf(' ');
                if (int.TryParse(space > 0 ? name[..space] : name, out int number) && diskNumbers.Contains(number))
                    SampleRate(baselines, counter, name, raw, number);
            }
        }

        void VisitEngine(ReadOnlySpan<char> name, in PdhRawCounter raw, ref PdhCounterSlot slot)
        {
            if (GpuPerformanceCounterParser.TryParseEngineInstance(name, out _, out var luid, out int engine, out var rawType, out var kind)
                && engine >= 0 && ResolveDevice(luid) is { } id)
            {
                if (!counterNames.ContainsKey((id, engine))) counterNames[(id, engine)] = rawType.ToString();
                Span<char> buffer = stackalloc char[256];
                var key = gpuOccurrences.Key(name, generation, buffer);
                gpuReadings.Add((id, engine, (int)kind, SampleRate(gpuEngineBaselines, slot, key, raw)));
            }
        }

        void ReadMemory(PdhCounterSlot slot, int kind)
        {
            if (slot.IsAdded) batch.TryForEachRawItem(slot.Handle, ref kind, Visit, out _);

            void Visit(ReadOnlySpan<char> name, in PdhRawCounter raw, ref int field)
            {
                if (!raw.IsValid || raw.FirstValue < 0 || !GpuPerformanceCounterParser.TryParseLuid(name, out var luid)
                    || ResolveDevice(luid) is not { } id) return;
                var sum = memory.GetValueOrDefault(id) ?? new(null, null, null, null);
                ulong value = (ulong)raw.FirstValue;
                memory[id] = field switch
                {
                    0 => sum with { DedicatedBytes = (sum.DedicatedBytes ?? 0) + value },
                    1 => sum with { SharedBytes = (sum.SharedBytes ?? 0) + value },
                    2 => sum with { LocalBytes = (sum.LocalBytes ?? 0) + value },
                    _ => sum with { CommittedBytes = (sum.CommittedBytes ?? 0) + value }
                };
            }
        }
    }

    private double? SampleRate(Dictionary<string, RawSample> baselines, PdhCounterSlot slot,
        ReadOnlySpan<char> name, in PdhRawCounter raw, int diskNumber = 0)
    {
        var lookup = baselines.GetAlternateLookup<ReadOnlySpan<char>>();
        bool found = lookup.TryGetValue(name, out var previous);
        bool invalid = !raw.IsValid || (found && previous.Generation == generation);
        double? value = null;
        if (found && !invalid)
        {
            if (batch!.TryCalculateDouble(slot.Handle, raw, previous.Raw, false, out double rate, out _)) value = rate;
            else invalid = true;
        }
        lookup[name] = new(raw, generation, value, invalid, diskNumber);
        return value;
    }

    private void Prune(Dictionary<string, RawSample> samples)
    {
        foreach (var pair in samples)
            if (pair.Value.Invalid || pair.Value.Generation != generation) staleKeys.Add(pair.Key);
        foreach (var name in staleKeys) samples.Remove(name);
        staleKeys.Clear();
    }

    private void AttachCounters()
    {
        bool complete = true;
        bool opened = batch == null;
        batch ??= new PdhCounterBatch();
        Attach(ref freqSlot, @"\Processor Information(_Total)\Processor Frequency");
        Attach(ref diskActiveSlot, @"\PhysicalDisk(*)\% Disk Time");
        Attach(ref diskReadSlot, @"\PhysicalDisk(*)\Disk Read Bytes/sec");
        Attach(ref diskWriteSlot, @"\PhysicalDisk(*)\Disk Write Bytes/sec");
        Attach(ref gpuEngineSlot, @"\GPU Engine(*)\Utilization Percentage");
        Attach(ref gpuAdapterDedSlot, @"\GPU Adapter Memory(*)\Dedicated Usage");
        Attach(ref gpuAdapterSharedSlot, @"\GPU Adapter Memory(*)\Shared Usage");
        Attach(ref gpuAdapterCommittedSlot, @"\GPU Adapter Memory(*)\Total Committed");
        Attach(ref gpuLocalMemSlot, @"\GPU Local Adapter Memory(*)\Local Usage");
        countersAttached = complete;

        void Attach(ref PdhCounterSlot slot, string path)
        {
            if (opened || slot.State == PdhAddCounterState.Failed) slot = batch.AddEnglishCounter(path);
            if (slot.State == PdhAddCounterState.Failed) complete = false;
        }
    }

    private void ResetBatch()
    {
        batch?.Dispose();
        batch = null;
        countersAttached = false;
        diskActive.Clear();
        diskRead.Clear();
        diskWrite.Clear();
        gpuEngineBaselines.Clear();
        gpuOccurrences.Clear();
        d3dkmtFallback.Reset();
    }

    internal static Dictionary<string, HostGpuActivity> GroupGpuReadings(
        IEnumerable<(string Device, int Engine, int Kind, double? Percent)> readings,
        IReadOnlyDictionary<string, HostGpuMemoryReading>? memoryReadings = null)
    {
        var result = new Dictionary<string, HostGpuActivity>(StringComparer.OrdinalIgnoreCase);
        foreach (var gpu in readings.GroupBy(r => r.Device, StringComparer.OrdinalIgnoreCase))
        {
            var loads = new double?[5];
            foreach (var kind in gpu.GroupBy(r => r.Kind))
            {
                if (kind.Key < 0 || kind.Key >= loads.Length || kind.Any(r => !r.Percent.HasValue)) continue;
                // Instances are per process. Sum a physical engine's users, then show the busiest engine of this kind.
                loads[kind.Key] = kind.GroupBy(r => r.Engine).Max(engine => Math.Min(100, engine.Sum(r => r.Percent!.Value)));
            }
            HostGpuMemoryReading? mem = null;
            memoryReadings?.TryGetValue(gpu.Key, out mem);
            if (loads.Any(v => v.HasValue) || mem != null)
                result[gpu.Key] = new(loads[0], loads[1], loads[2], loads[3],
                    mem?.DedicatedBytes, mem?.SharedBytes, mem?.LocalBytes, mem?.CommittedBytes, loads[4]);
        }
        if (memoryReadings != null)
        {
            foreach (var pair in memoryReadings)
            {
                if (result.ContainsKey(pair.Key)) continue;
                var mem = pair.Value;
                result[pair.Key] = new(null, null, null, null,
                    mem.DedicatedBytes, mem.SharedBytes, mem.LocalBytes, mem.CommittedBytes);
            }
        }
        return result;
    }

    internal static bool TryParseLuid(string instance, out (uint High, uint Low) luid)
        => GpuPerformanceCounterParser.TryParseLuid(instance, out luid);

    /// <summary>按接口 GUID 返回本地 IPv4 与 MAC 地址，缺失的接口不产生记录。</summary>
    /// <returns>以接口 GUID 为键的地址映射。</returns>
    public static IReadOnlyDictionary<Guid, HostAdapterAddress> ReadAdapterAddresses()
    {
        var result = new Dictionary<Guid, HostAdapterAddress>();
        foreach (var adapter in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (!Guid.TryParse(adapter.Id, out var id)) continue;
            try
            {
                var ip = adapter.GetIPProperties().UnicastAddresses.FirstOrDefault(a =>
                    a.Address.AddressFamily == AddressFamily.InterNetwork && !System.Net.IPAddress.IsLoopback(a.Address));
                result[id] = new(ip?.Address.ToString() ?? "", adapter.GetPhysicalAddress().ToString());
            }
            catch (NetworkInformationException ex) { CoreDiagnostics.Report("AdapterMetadataReadFailed", error: ex); }
        }
        return result;
    }

    /// <summary>释放全部计数器及采样基线。</summary>
    public void Dispose()
    {
        disposed = true;
        ResetBatch();
    }
}
