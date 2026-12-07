using System.Globalization;

namespace ExHyperV.Tools;

/// <summary>归类 Windows WDDM GPU 引擎性能计数器实例的类型。</summary>
internal enum GpuEngineCategory
{
    Unknown = -1,
    ThreeD = 0,
    Copy = 1,
    Encode = 2,
    Decode = 3,
    Compute = 4
}

/// <summary>单个虚拟机进程在 GPU Process Memory 中的实时显存合计读数（单位为字节）。</summary>
internal readonly record struct VmGpuMemorySnapshot(
    ulong DedicatedBytes,
    ulong SharedBytes,
    ulong LocalBytes,
    ulong CommittedBytes,
    int HandleCount);

/// <summary>解析 GPU Engine 与 GPU Process Memory 性能计数器实例并汇总各虚拟机显存读数。</summary>
internal static class GpuPerformanceCounterParser
{
    internal static bool TryParseLuid(string instance, out (uint High, uint Low) luid)
        => TryParseLuid(instance.AsSpan(), out luid);

    internal static bool TryParseLuid(ReadOnlySpan<char> instance, out (uint High, uint Low) luid)
    {
        luid = default;
        foreach (var range in instance.Split('_'))
        {
            if (!instance[range].Equals("luid", StringComparison.OrdinalIgnoreCase)) continue;
            int end = range.End.Value;
            if (end >= instance.Length) return false;
            var suffix = instance[(end + 1)..];
            int separator = suffix.IndexOf('_');
            if (separator < 0 || !TryHex(suffix[..separator], out var high)) return false;
            suffix = suffix[(separator + 1)..];
            separator = suffix.IndexOf('_');
            if (!TryHex(separator < 0 ? suffix : suffix[..separator], out var low)) return false;
            luid = (high, low);
            return true;
        }
        return false;
    }

    internal static bool TryParseEngineInstance(
        string instance,
        out int pid,
        out (uint High, uint Low) luid,
        out int engineIndex,
        out string rawEngineType,
        out GpuEngineCategory category)
    {
        bool parsed = TryParseEngineInstance(instance.AsSpan(), out pid, out luid, out engineIndex, out var type, out category);
        rawEngineType = type.ToString();
        return parsed;
    }

    internal static bool TryParseEngineInstance(ReadOnlySpan<char> instance, out int pid, out (uint High, uint Low) luid,
        out int engineIndex, out ReadOnlySpan<char> rawEngineType, out GpuEngineCategory category)
    {
        pid = 0;
        luid = default;
        engineIndex = -1;
        rawEngineType = string.Empty;
        category = GpuEngineCategory.Unknown;

        if (instance.IsWhiteSpace()) return false;

        int typeMarker = instance.IndexOf("engtype_", StringComparison.OrdinalIgnoreCase);
        if (typeMarker < 0) return false;
        var tail = instance[(typeMarker + "engtype_".Length)..];
        int dupIdx = tail.LastIndexOf('#');
        if (dupIdx > 0 && IsAsciiDigits(tail[(dupIdx + 1)..]))
            tail = tail[..dupIdx];
        rawEngineType = tail.Trim();
        if (rawEngineType.Length == 0) return false;

        var prefix = instance[..typeMarker];
        int index = 0, pidAt = -1, luidAt = -1, engineAt = -1;
        uint high = 0;
        bool hasHigh = false;
        foreach (var range in prefix.Split('_'))
        {
            var token = prefix[range];
            if (token.IsEmpty) continue;
            if (index == 0 && token.Equals("pid", StringComparison.OrdinalIgnoreCase)) pidAt = 1;
            if (index == pidAt) int.TryParse(token, NumberStyles.Integer, CultureInfo.InvariantCulture, out pid);
            if (luidAt < 0 && token.Equals("luid", StringComparison.OrdinalIgnoreCase)) luidAt = index + 1;
            if (index == luidAt) hasHigh = TryHex(token, out high);
            if (hasHigh && index == luidAt + 1 && TryHex(token, out uint low)) luid = (high, low);
            if (engineAt < 0 && token.Equals("eng", StringComparison.OrdinalIgnoreCase)) engineAt = index + 1;
            if (index == engineAt) int.TryParse(token, NumberStyles.Integer, CultureInfo.InvariantCulture, out engineIndex);
            index++;
        }

        category = ClassifyEngineType(rawEngineType);
        return true;
    }

    internal static GpuEngineCategory ClassifyEngineType(string rawEngineType) => ClassifyEngineType(rawEngineType.AsSpan());

    internal static GpuEngineCategory ClassifyEngineType(ReadOnlySpan<char> rawEngineType)
    {
        var normalized = rawEngineType.Trim();
        if (normalized.Equals("3D", StringComparison.OrdinalIgnoreCase)) return GpuEngineCategory.ThreeD;
        if (normalized.Equals("Copy", StringComparison.OrdinalIgnoreCase)) return GpuEngineCategory.Copy;
        if (normalized.Equals("VideoEncode", StringComparison.OrdinalIgnoreCase)
            || normalized.Equals("Encode", StringComparison.OrdinalIgnoreCase)
            || normalized.Equals("Video Engine 2", StringComparison.OrdinalIgnoreCase))
            return GpuEngineCategory.Encode;
        if (normalized.Equals("VideoDecode", StringComparison.OrdinalIgnoreCase)
            || normalized.Equals("Decode", StringComparison.OrdinalIgnoreCase)
            || normalized.Equals("VideoProcessing", StringComparison.OrdinalIgnoreCase)
            || normalized.Equals("Video Engine 1", StringComparison.OrdinalIgnoreCase)
            || normalized.StartsWith("Video Codec", StringComparison.OrdinalIgnoreCase))
            return GpuEngineCategory.Decode;
        if (normalized.Equals("Compute", StringComparison.OrdinalIgnoreCase)
            || normalized.StartsWith("Compute_", StringComparison.OrdinalIgnoreCase)
            || normalized.Equals("NPU", StringComparison.OrdinalIgnoreCase))
            return GpuEngineCategory.Compute;
        return GpuEngineCategory.Unknown;
    }

    internal static bool TryParseProcessMemoryPid(string instance, out int pid)
        => TryParseProcessMemoryPid(instance.AsSpan(), out pid);

    internal static bool TryParseProcessMemoryPid(ReadOnlySpan<char> instance, out int pid)
    {
        pid = 0;
        if (!instance.StartsWith("pid_", StringComparison.OrdinalIgnoreCase))
            return false;
        instance = instance[4..];
        int next = instance.IndexOf('_');
        ReadOnlySpan<char> span = next > 0 ? instance[..next] : instance;
        return int.TryParse(span, NumberStyles.Integer, CultureInfo.InvariantCulture, out pid);
    }

    internal static Dictionary<Guid, VmGpuMemorySnapshot> ReadVmGpuMemorySnapshots(
        IReadOnlyDictionary<Guid, int[]> processSnapshot,
        Func<string, bool>? categoryExists = null,
        Func<IReadOnlyDictionary<string, IReadOnlyDictionary<string, long>>>? categoryReader = null)
        => ReadVmGpuMemorySnapshotsWithLuid(processSnapshot, categoryExists, categoryReader).ByVm;

    internal static (
        Dictionary<Guid, VmGpuMemorySnapshot> ByVm,
        Dictionary<(Guid VmId, (uint High, uint Low) Luid), VmGpuMemorySnapshot> ByVmLuid)
        ReadVmGpuMemorySnapshotsWithLuid(
            IReadOnlyDictionary<Guid, int[]> processSnapshot,
            Func<string, bool>? categoryExists = null,
            Func<IReadOnlyDictionary<string, IReadOnlyDictionary<string, long>>>? categoryReader = null)
    {
        var byVm = new Dictionary<Guid, VmGpuMemorySnapshot>();
        var byVmLuid = new Dictionary<(Guid VmId, (uint High, uint Low) Luid), VmGpuMemorySnapshot>();
        if (categoryExists?.Invoke("GPU Process Memory") == false) return (byVm, byVmLuid);
        var pidToVm = BuildUniquePidMap(processSnapshot);
        if (pidToVm.Count == 0) return (byVm, byVmLuid);

        if (categoryReader == null)
        {
            using var batch = new PdhCounterBatch();
            var slots = AddProcessMemoryCounters(batch);
            if (slots.All(slot => !slot.IsAdded))
            {
                var failed = slots.FirstOrDefault(slot => slot.State == PdhAddCounterState.Failed);
                if (failed.State == PdhAddCounterState.Failed)
                    throw new InvalidOperationException(SR.Common_GpuProcessMemoryCounterAddFailed(failed.Status));
                return (byVm, byVmLuid);
            }
            if (!batch.Collect(out uint status))
                throw new InvalidOperationException(SR.Infra_GpuMemoryCounterCollectFailed(status));
            AccumulateProcessMemoryFromPdh(batch, slots[0], slots[1], slots[2], slots[3], pidToVm, true, out byVm, out byVmLuid);
            return (byVm, byVmLuid);
        }

        var raw = categoryReader();
        var dedMap = FindCounterInstances(raw, "Dedicated Usage");
        var sharedMap = FindCounterInstances(raw, "Shared Usage");
        var localMap = FindCounterInstances(raw, "Local Usage");
        var committedMap = FindCounterInstances(raw, "Total Committed");
        var allInstances = (dedMap?.Keys ?? [])
            .Concat(sharedMap?.Keys ?? [])
            .Concat(localMap?.Keys ?? [])
            .Concat(committedMap?.Keys ?? [])
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();

        var sums = new Dictionary<Guid, (ulong Ded, ulong Shared, ulong Local, ulong Committed, int Handles)>();
        var luidSums = new Dictionary<(Guid VmId, (uint High, uint Low) Luid), (ulong Ded, ulong Shared, ulong Local, ulong Committed, int Handles)>();
        foreach (string inst in allInstances)
        {
            if (!TryParseProcessMemoryPid(inst, out int pid) || !pidToVm.TryGetValue(pid, out var vmId))
                continue;

            static ulong ReadVal(IReadOnlyDictionary<string, long>? map, string key)
                => map != null && map.TryGetValue(key, out long val) && val > 0 ? (ulong)val : 0UL;

            ulong ded = ReadVal(dedMap, inst);
            ulong shared = ReadVal(sharedMap, inst);
            ulong local = ReadVal(localMap, inst);
            ulong committed = ReadVal(committedMap, inst);

            var prev = sums.GetValueOrDefault(vmId);
            sums[vmId] = (prev.Ded + ded, prev.Shared + shared, prev.Local + local, prev.Committed + committed, prev.Handles + 1);

            if (TryParseLuid(inst, out var luid) && luid != default)
            {
                var luidKey = (vmId, luid);
                var prevLuid = luidSums.GetValueOrDefault(luidKey);
                luidSums[luidKey] = (prevLuid.Ded + ded, prevLuid.Shared + shared, prevLuid.Local + local, prevLuid.Committed + committed, prevLuid.Handles + 1);
            }
        }

        foreach (var pair in sums)
            byVm[pair.Key] = new(pair.Value.Ded, pair.Value.Shared, pair.Value.Local, pair.Value.Committed, pair.Value.Handles);
        foreach (var pair in luidSums)
            byVmLuid[pair.Key] = new(pair.Value.Ded, pair.Value.Shared, pair.Value.Local, pair.Value.Committed, pair.Value.Handles);
        return (byVm, byVmLuid);
    }

    internal static Dictionary<int, Guid> BuildUniquePidMap(IReadOnlyDictionary<Guid, int[]> processSnapshot)
    {
        var pidToVm = new Dictionary<int, Guid>();
        var ambiguousPids = new HashSet<int>();
        foreach (var pair in processSnapshot)
        {
            foreach (int pid in pair.Value)
            {
                if (ambiguousPids.Contains(pid)) continue;
                if (pidToVm.TryGetValue(pid, out var existing) && existing != pair.Key)
                {
                    pidToVm.Remove(pid);
                    ambiguousPids.Add(pid);
                }
                else
                {
                    pidToVm[pid] = pair.Key;
                }
            }
        }
        return pidToVm;
    }

    internal const string DedicatedMemoryPath = @"\GPU Process Memory(*)\Dedicated Usage";
    internal const string SharedMemoryPath = @"\GPU Process Memory(*)\Shared Usage";
    internal const string LocalMemoryPath = @"\GPU Process Memory(*)\Local Usage";
    internal const string CommittedMemoryPath = @"\GPU Process Memory(*)\Total Committed";

    private static PdhCounterSlot[] AddProcessMemoryCounters(PdhCounterBatch batch) =>
    [
        batch.AddEnglishCounter(DedicatedMemoryPath),
        batch.AddEnglishCounter(SharedMemoryPath),
        batch.AddEnglishCounter(LocalMemoryPath),
        batch.AddEnglishCounter(CommittedMemoryPath)
    ];

    internal static void AccumulateProcessMemoryFromPdh(PdhCounterBatch batch, PdhCounterSlot dedicatedSlot,
        PdhCounterSlot sharedSlot, PdhCounterSlot localSlot, PdhCounterSlot committedSlot,
        IReadOnlyDictionary<int, Guid> pidToVm, bool includeLuid, out Dictionary<Guid, VmGpuMemorySnapshot> byVm,
        out Dictionary<(Guid VmId, (uint High, uint Low) Luid), VmGpuMemorySnapshot> byVmLuid)
    {
        var totals = new Dictionary<Guid, VmGpuMemorySnapshot>();
        var adapters = new Dictionary<(Guid, (uint, uint)), VmGpuMemorySnapshot>();
        var counts = new Dictionary<string, (int Slot, int Count, int Max)>(StringComparer.OrdinalIgnoreCase);
        ReadOnlySpan<PdhCounterSlot> slots = [dedicatedSlot, sharedSlot, localSlot, committedSlot];
        for (int index = 0; index < slots.Length; index++)
        {
            var slot = slots[index];
            if (slot.IsAdded && !batch.TryForEachRawItem(slot.Handle, ref index, Visit, out uint status))
                throw new InvalidOperationException(SR.Infra_GpuMemoryCounterReadFailed(status));
        }
        byVm = totals;
        byVmLuid = adapters;

        void Visit(ReadOnlySpan<char> name, in PdhRawCounter raw, ref int index)
        {
            if (!TryParseProcessMemoryPid(name, out int pid) || !pidToVm.TryGetValue(pid, out var vm)) return;
            var lookup = counts.GetAlternateLookup<ReadOnlySpan<char>>();
            lookup.TryGetValue(name, out var entry);
            int count = entry.Slot == index ? entry.Count + 1 : 1;
            int extra = count > entry.Max ? 1 : 0;
            lookup[name] = (index, count, Math.Max(count, entry.Max));
            ulong bytes = raw.IsValid && raw.FirstValue > 0 ? (ulong)raw.FirstValue : 0;
            totals[vm] = Add(totals.GetValueOrDefault(vm), index, bytes, extra);
            if (includeLuid && TryParseLuid(name, out var luid) && luid != default)
                adapters[(vm, luid)] = Add(adapters.GetValueOrDefault((vm, luid)), index, bytes, extra);
        }

        static VmGpuMemorySnapshot Add(VmGpuMemorySnapshot sum, int index, ulong bytes, int handles)
            => new(sum.DedicatedBytes + (index == 0 ? bytes : 0), sum.SharedBytes + (index == 1 ? bytes : 0),
                sum.LocalBytes + (index == 2 ? bytes : 0), sum.CommittedBytes + (index == 3 ? bytes : 0),
                sum.HandleCount + handles);
    }

    private static IReadOnlyDictionary<string, long>? FindCounterInstances(
        IReadOnlyDictionary<string, IReadOnlyDictionary<string, long>> raw,
        string name)
        => raw.TryGetValue(name, out var map) ? map : null;

    private static bool TryHex(ReadOnlySpan<char> text, out uint value)
    {
        value = 0;
        return text.StartsWith("0x", StringComparison.OrdinalIgnoreCase)
            && uint.TryParse(text[2..], NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out value);
    }

    private static bool IsAsciiDigits(ReadOnlySpan<char> span)
    {
        if (span.IsEmpty) return false;
        foreach (char c in span)
        {
            if (c is < '0' or > '9') return false;
        }
        return true;
    }
}
