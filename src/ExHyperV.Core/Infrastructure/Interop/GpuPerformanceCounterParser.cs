using System.Diagnostics;
using System.Globalization;
using System.IO;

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
    {
        luid = default;
        if (string.IsNullOrEmpty(instance)) return false;
        var parts = instance.Split('_');
        int i = Array.FindIndex(parts, part => part.Equals("luid", StringComparison.OrdinalIgnoreCase));
        if (i < 0 || i + 2 >= parts.Length || !TryHex(parts[i + 1], out var high) || !TryHex(parts[i + 2], out var low))
            return false;
        luid = (high, low);
        return true;
    }

    internal static bool TryParseEngineInstance(
        string instance,
        out int pid,
        out (uint High, uint Low) luid,
        out int engineIndex,
        out string rawEngineType,
        out GpuEngineCategory category)
    {
        pid = 0;
        luid = default;
        engineIndex = -1;
        rawEngineType = string.Empty;
        category = GpuEngineCategory.Unknown;

        if (string.IsNullOrWhiteSpace(instance)) return false;

        int typeMarker = instance.IndexOf("engtype_", StringComparison.OrdinalIgnoreCase);
        if (typeMarker < 0) return false;
        string tail = instance[(typeMarker + "engtype_".Length)..];
        int dupIdx = tail.LastIndexOf('#');
        if (dupIdx > 0 && IsAsciiDigits(tail.AsSpan(dupIdx + 1)))
            tail = tail[..dupIdx];
        rawEngineType = tail.Trim();
        if (rawEngineType.Length == 0) return false;

        var prefixParts = instance[..typeMarker].Split('_', StringSplitOptions.RemoveEmptyEntries);
        if (prefixParts.Length >= 2 && prefixParts[0].Equals("pid", StringComparison.OrdinalIgnoreCase))
            int.TryParse(prefixParts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out pid);

        int luidIdx = Array.FindIndex(prefixParts, p => p.Equals("luid", StringComparison.OrdinalIgnoreCase));
        if (luidIdx >= 0 && luidIdx + 2 < prefixParts.Length
            && TryHex(prefixParts[luidIdx + 1], out uint high)
            && TryHex(prefixParts[luidIdx + 2], out uint low))
        {
            luid = (high, low);
        }

        int engIdx = Array.FindIndex(prefixParts, p => p.Equals("eng", StringComparison.OrdinalIgnoreCase));
        if (engIdx >= 0 && engIdx + 1 < prefixParts.Length)
            int.TryParse(prefixParts[engIdx + 1], NumberStyles.Integer, CultureInfo.InvariantCulture, out engineIndex);

        category = ClassifyEngineType(rawEngineType);
        return true;
    }

    internal static GpuEngineCategory ClassifyEngineType(string rawEngineType)
    {
        if (string.IsNullOrWhiteSpace(rawEngineType)) return GpuEngineCategory.Unknown;
        string normalized = rawEngineType.Trim();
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
    {
        pid = 0;
        if (string.IsNullOrEmpty(instance) || !instance.StartsWith("pid_", StringComparison.OrdinalIgnoreCase))
            return false;
        int next = instance.IndexOf('_', 4);
        ReadOnlySpan<char> span = next > 4 ? instance.AsSpan(4, next - 4) : instance.AsSpan(4);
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
        bool exists = categoryExists?.Invoke("GPU Process Memory") ?? PerformanceCounterCategory.Exists("GPU Process Memory");
        if (!exists) return (byVm, byVmLuid);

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
        if (pidToVm.Count == 0) return (byVm, byVmLuid);

        IReadOnlyDictionary<string, IReadOnlyDictionary<string, long>> raw = categoryReader != null
            ? categoryReader()
            : ReadProcessMemoryCategoryRaw();

        var dedMap = FindCounterInstances(raw, "Dedicated Usage");
        var sharedMap = FindCounterInstances(raw, "Shared Usage");
        var localMap = FindCounterInstances(raw, "Local Usage");
        var committedMap = FindCounterInstances(raw, "Total Committed");
        var allInstances = dedMap?.Keys
            .Concat(sharedMap?.Keys ?? [])
            .Concat(localMap?.Keys ?? [])
            .Concat(committedMap?.Keys ?? [])
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray() ?? [];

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

    private static Dictionary<string, IReadOnlyDictionary<string, long>> ReadProcessMemoryCategoryRaw()
    {
        var category = new PerformanceCounterCategory("GPU Process Memory");
        var raw = category.ReadCategory();
        var mapped = new Dictionary<string, IReadOnlyDictionary<string, long>>(StringComparer.OrdinalIgnoreCase);
        foreach (System.Collections.DictionaryEntry entry in raw)
        {
            if (entry.Key is not string counterName || entry.Value is not InstanceDataCollection collection) continue;
            var instances = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
            foreach (System.Collections.DictionaryEntry instEntry in collection)
            {
                if (instEntry.Key is string instName && instEntry.Value is InstanceData data)
                    instances[instName] = data.RawValue;
            }
            mapped[counterName] = instances;
        }
        return mapped;
    }

    private static IReadOnlyDictionary<string, long>? FindCounterInstances(
        IReadOnlyDictionary<string, IReadOnlyDictionary<string, long>> raw,
        string name)
        => raw.TryGetValue(name, out var map) ? map : null;

    private static bool TryHex(string text, out uint value)
    {
        value = 0;
        return text.StartsWith("0x", StringComparison.OrdinalIgnoreCase)
            && uint.TryParse(text.AsSpan(2), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out value);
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
