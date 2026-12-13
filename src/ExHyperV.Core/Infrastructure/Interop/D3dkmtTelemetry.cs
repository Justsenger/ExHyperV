using System.Diagnostics;
using System.Runtime.InteropServices;

namespace ExHyperV.Tools;

/// <summary>单个 WDDM 适配器的引擎分类与显存容量快照。</summary>
internal sealed record WddmAdapterSnapshot(
    uint LuidHigh,
    uint LuidLow,
    string? InstanceId,
    bool IsParavirtualized,
    bool IsComputeOnly,
    ulong? DedicatedVideoMemory,
    ulong? SharedSystemMemory);

/// <summary>当 PDH 缺少特定适配器（如 GPU-PV / NPU-PV 半虚拟化设备或 ComputeOnly NPU）时，通过 WDDM D3DKMTQueryStatistics 采集实时引擎占比与显存用量。</summary>
internal sealed class D3dkmtTelemetryReader
{
    private const uint AdapterTypeParavirtualized = 0x80;
    private const uint AdapterTypeComputeOnly = 0x800;
    private const uint AdapterTypeSoftware = 0x04;
    private const int QueryStatisticsBufferSize = 4096;
    private const int QueryStatisticsResultOffset = 24;
    private const int QueryStatisticsInputOffset = 800; // 24 + sizeof(D3DKMT_QUERYSTATISTICS_RESULT = 776)

    private readonly Dictionary<(uint High, uint Low, uint Node), (long RunningTime, long TimestampTicks)> nodeBaselines = new();
    private readonly Dictionary<(uint High, uint Low), CachedAdapterMeta> metaCache = new();
    private long lastInventoryRefreshTicks;
    private IReadOnlyList<(string InstanceId, uint High, uint Low, bool IsComputeOnly)> resolvedAdapters = [];

    private sealed record CachedAdapterMeta(uint SegmentCount, uint NodeCount, int[] NodeCategories);

    internal static IReadOnlyList<WddmAdapterSnapshot> EnumerateWddmAdapters() => EnumerateAdapters(null);

    // Enumerate names only on request, while the adapter handle is already open.
    internal static unsafe IReadOnlyList<WddmAdapterSnapshot> EnumerateAdapters(
        Action<WddmAdapterSnapshot, uint, int?, string>? visitNode)
    {
        var results = new List<WddmAdapterSnapshot>();
        try
        {
            var query = new EnumAdapters3 { Filter = 7UL }; // IncludeComputeOnly | IncludeDisplayOnly | IncludeHybrid
            if (Native.D3DKMTEnumAdapters3(ref query) != 0 || query.NumAdapters == 0 || query.NumAdapters > 256)
                return results;

            int count = (int)query.NumAdapters;
            var adapters = new AdapterInfo[count];
            fixed (AdapterInfo* ptr = adapters)
            {
                query.Adapters = (nint)ptr;
                if (Native.D3DKMTEnumAdapters3(ref query) != 0)
                    return results;
            }

            int actualCount = Math.Min(count, (int)query.NumAdapters);
            for (int i = 0; i < actualCount; i++)
            {
                var info = adapters[i];
                try
                {
                    if (!TryQueryAdapterType(info.Handle, out uint typeFlags))
                        continue;
                    if ((typeFlags & AdapterTypeSoftware) != 0)
                        continue;

                    bool isParavirt = (typeFlags & AdapterTypeParavirtualized) != 0;
                    bool isComputeOnly = (typeFlags & AdapterTypeComputeOnly) != 0;
                    string? instanceId = DxgiGpuMemory.ReadInstanceId(unchecked((uint)info.AdapterLuid.High), info.AdapterLuid.Low);

                    ulong? ded = null;
                    ulong? shared = null;
                    if (TryQuerySegmentGroupSize(info.Handle, out ulong dedVid, out ulong shSys))
                    {
                        ded = dedVid;
                        shared = shSys;
                    }

                    var adapter = new WddmAdapterSnapshot(
                        unchecked((uint)info.AdapterLuid.High),
                        info.AdapterLuid.Low,
                        instanceId,
                        isParavirt,
                        isComputeOnly,
                        ded,
                        shared);
                    results.Add(adapter);
                    if (visitNode is not null && TryQueryAdapterCounts(adapter.LuidHigh, adapter.LuidLow, out _, out uint nodeCount))
                    {
                        for (uint node = 0; node < nodeCount; node++)
                        {
                            bool found = TryQueryNodeMetadata(info.Handle, node, out int type, out string name);
                            visitNode(adapter, node, found ? type : null, name);
                        }
                    }
                }
                finally
                {
                    uint handle = info.Handle;
                    _ = Native.D3DKMTCloseAdapter(ref handle);
                }
            }
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
            return results;
        }
        catch (Exception ex)
        {
            CoreDiagnostics.Report("WddmAdapterEnumFailed", error: ex);
        }
        return results;
    }

    internal static unsafe bool IsParavirtualizedAdapter(uint high, uint low)
    {
        try
        {
            var open = new OpenAdapter { AdapterLuid = new Luid { High = unchecked((int)high), Low = low } };
            if (Native.D3DKMTOpenAdapterFromLuid(ref open) < 0)
                return false;
            try
            {
                return TryQueryAdapterType(open.Handle, out uint flags) && (flags & AdapterTypeParavirtualized) != 0;
            }
            finally
            {
                uint handle = open.Handle;
                _ = Native.D3DKMTCloseAdapter(ref handle);
            }
        }
        catch
        {
            return false;
        }
    }

    /// <summary>仅为 PDH 未覆盖到的设备补充 WDDM 引擎占用与显存读数。</summary>
    internal void ReadMissingAdapters(
        IReadOnlySet<string> alreadyCoveredDevices,
        List<(string Device, int Engine, int Kind, double? Percent)> gpuReadings,
        Dictionary<string, ExHyperV.Services.HostGpuMemoryReading> memoryReadings)
    {
        long nowTicks = Stopwatch.GetTimestamp();
        if (resolvedAdapters.Count == 0 || Stopwatch.GetElapsedTime(lastInventoryRefreshTicks, nowTicks) > TimeSpan.FromSeconds(5))
        {
            RefreshResolvedAdapters();
            lastInventoryRefreshTicks = nowTicks;
        }

        if (resolvedAdapters.Count == 0)
            return;

        var activeKeys = new HashSet<(uint, uint, uint)>();
        foreach (var (instanceId, high, low, isComputeOnly) in resolvedAdapters)
        {
            if (alreadyCoveredDevices.Contains(instanceId))
                continue;

            var meta = GetOrQueryMeta(high, low, isComputeOnly);
            if (meta == null)
                continue;

            // 1) Engine utilization via D3DKMT_QUERYSTATISTICS_NODE (Type = 5)
            for (uint node = 0; node < meta.NodeCount; node++)
            {
                int category = node < meta.NodeCategories.Length ? meta.NodeCategories[node] : -1;
                if (category < 0) continue;

                if (!TryQueryNodeRunningTime(high, low, node, out long runningTime100ns))
                    continue;

                var key = (high, low, node);
                activeKeys.Add(key);
                double? pct = null;
                if (nodeBaselines.TryGetValue(key, out var prev))
                {
                    double elapsed100ns = Stopwatch.GetElapsedTime(prev.TimestampTicks, nowTicks).TotalSeconds * 10_000_000d;
                    long deltaRun = runningTime100ns - prev.RunningTime;
                    if (elapsed100ns > 1_000d && deltaRun >= 0)
                    {
                        pct = Math.Clamp(deltaRun / elapsed100ns * 100d, 0d, 100d);
                    }
                }
                nodeBaselines[key] = (runningTime100ns, nowTicks);
                gpuReadings.Add((instanceId, (int)node, category, pct));
            }

            // 2) Memory usage via D3DKMT_QUERYSTATISTICS_SEGMENT (Type = 3)
            if (!memoryReadings.ContainsKey(instanceId) && meta.SegmentCount > 0)
            {
                if (TryQueryAdapterMemoryUsage(high, low, meta.SegmentCount, out ulong dedicated, out ulong shared, out ulong committed))
                {
                    memoryReadings[instanceId] = new ExHyperV.Services.HostGpuMemoryReading(
                        DedicatedBytes: dedicated,
                        SharedBytes: shared,
                        LocalBytes: dedicated > 0 ? dedicated : null,
                        CommittedBytes: committed);
                }
            }
        }

        // Prune stale node baselines for adapters that disappeared or switched back to PDH.
        if (nodeBaselines.Count > activeKeys.Count)
        {
            foreach (var key in nodeBaselines.Keys.ToArray())
            {
                if (!activeKeys.Contains(key))
                    nodeBaselines.Remove(key);
            }
        }
    }

    internal void Reset()
    {
        nodeBaselines.Clear();
        metaCache.Clear();
        resolvedAdapters = [];
        lastInventoryRefreshTicks = 0;
    }

    private void RefreshResolvedAdapters()
    {
        try
        {
            var present = Win32Api.GetPresentDisplayAndComputeAdapters();
            if (present.Count == 0)
            {
                resolvedAdapters = [];
                return;
            }
            var known = present.Select(a => (a.InstanceId, a.Name, a.IsComputeAccelerator)).ToList();
            resolvedAdapters = DxgiGpuMemory.ResolveParavirtualizedAndComputeLuids(known);
        }
        catch (Exception ex)
        {
            CoreDiagnostics.Report("WddmTelemetryRefreshFailed", error: ex);
            resolvedAdapters = [];
        }
    }

    private unsafe CachedAdapterMeta? GetOrQueryMeta(uint high, uint low, bool isComputeOnly)
    {
        var luidKey = (high, low);
        if (metaCache.TryGetValue(luidKey, out var cached))
            return cached;

        if (!TryQueryAdapterCounts(high, low, out uint segCount, out uint nodeCount))
            return null;

        var categories = new int[nodeCount];
        Array.Fill(categories, -1);

        var open = new OpenAdapter { AdapterLuid = new Luid { High = unchecked((int)high), Low = low } };
        if (Native.D3DKMTOpenAdapterFromLuid(ref open) >= 0)
        {
            try
            {
                for (uint n = 0; n < nodeCount; n++)
                {
                    if (TryQueryNodeMetadata(open.Handle, n, out int engineType, out string friendlyName))
                        categories[n] = MapNodeCategory(engineType, friendlyName, isComputeOnly);
                }
            }
            finally
            {
                uint handle = open.Handle;
                _ = Native.D3DKMTCloseAdapter(ref handle);
            }
        }

        // ComputeOnly (NPU) adapters expose Compute work on their nodes even if paravirtualized node metadata is omitted.
        if (isComputeOnly && nodeCount > 0 && categories.All(c => c < 0))
            categories[0] = (int)GpuEngineCategory.Compute;

        var result = new CachedAdapterMeta(segCount, nodeCount, categories);
        metaCache[luidKey] = result;
        return result;
    }

    internal static int MapNodeCategory(int engineType, string? friendlyName, bool isComputeOnly)
    {
        if (isComputeOnly)
            return (int)GpuEngineCategory.Compute;

        // DXGK_ENGINE_TYPE values from d3dkmdt.h
        switch (engineType)
        {
            case 1: return (int)GpuEngineCategory.ThreeD;       // DXGK_ENGINE_TYPE_3D
            case 2: return (int)GpuEngineCategory.Decode;       // DXGK_ENGINE_TYPE_VIDEO_DECODE
            case 3: return (int)GpuEngineCategory.Encode;       // DXGK_ENGINE_TYPE_VIDEO_ENCODE
            case 4: return (int)GpuEngineCategory.Decode;       // DXGK_ENGINE_TYPE_VIDEO_PROCESSING
            case 6: return (int)GpuEngineCategory.Copy;         // DXGK_ENGINE_TYPE_COPY
        }

        if (!string.IsNullOrWhiteSpace(friendlyName))
        {
            if (friendlyName.Contains("Compute", StringComparison.OrdinalIgnoreCase))
                return (int)GpuEngineCategory.Compute;
            if (friendlyName.Contains("Copy", StringComparison.OrdinalIgnoreCase))
                return (int)GpuEngineCategory.Copy;
            if (friendlyName.Contains("Encode", StringComparison.OrdinalIgnoreCase))
                return (int)GpuEngineCategory.Encode;
            if (friendlyName.Contains("Decode", StringComparison.OrdinalIgnoreCase)
                || friendlyName.Contains("Video", StringComparison.OrdinalIgnoreCase))
                return (int)GpuEngineCategory.Decode;
            if (friendlyName.Contains("3D", StringComparison.OrdinalIgnoreCase))
                return (int)GpuEngineCategory.ThreeD;
        }

        return -1;
    }

    private static unsafe bool TryQueryAdapterType(uint handle, out uint flags)
    {
        flags = 0;
        uint value = 0;
        var query = new QueryAdapter
        {
            Handle = handle,
            Type = 15, // KMTQAITYPE_ADAPTERTYPE
            Data = (nint)(&value),
            Size = sizeof(uint)
        };
        if (Native.D3DKMTQueryAdapterInfo(ref query) < 0)
            return false;
        flags = value;
        return true;
    }

    private static unsafe bool TryQuerySegmentGroupSize(uint handle, out ulong dedicatedVideoMemory, out ulong sharedSystemMemory)
    {
        dedicatedVideoMemory = 0;
        sharedSystemMemory = 0;
        SegmentSizeInfo info = default;
        var query = new QueryAdapter
        {
            Handle = handle,
            Type = 3, // KMTQAITYPE_GETSEGMENTSIZE (24 bytes: DedicatedVideoMemory, DedicatedSystemMemory, SharedSystemMemory)
            Data = (nint)(&info),
            Size = (uint)sizeof(SegmentSizeInfo)
        };
        if (Native.D3DKMTQueryAdapterInfo(ref query) < 0)
            return false;
        dedicatedVideoMemory = info.DedicatedVideoMemory;
        sharedSystemMemory = info.SharedSystemMemory;
        return true;
    }

    private static unsafe bool TryQueryNodeMetadata(uint handle, uint nodeIndex, out int engineType, out string friendlyName)
    {
        engineType = 0;
        friendlyName = string.Empty;
        byte* buf = stackalloc byte[80];
        new Span<byte>(buf, 80).Clear();
        *(uint*)buf = nodeIndex;
        var query = new QueryAdapter
        {
            Handle = handle,
            Type = 25, // KMTQAITYPE_NODEMETADATA
            Data = (nint)buf,
            Size = 78 // sizeof(D3DKMT_NODEMETADATA) on Windows 10/11
        };
        if (Native.D3DKMTQueryAdapterInfo(ref query) < 0)
        {
            query.Size = 80;
            if (Native.D3DKMTQueryAdapterInfo(ref query) < 0)
                return false;
        }
        engineType = *(int*)(buf + 4);
        friendlyName = new string((char*)(buf + 8), 0, 32).TrimEnd('\0');
        return true;
    }

    private static unsafe bool TryQueryAdapterCounts(uint high, uint low, out uint segmentCount, out uint nodeCount)
    {
        segmentCount = 0;
        nodeCount = 0;
        byte* buf = stackalloc byte[QueryStatisticsBufferSize];
        new Span<byte>(buf, QueryStatisticsBufferSize).Clear();
        *(uint*)buf = 0; // D3DKMT_QUERYSTATISTICS_ADAPTER
        *(uint*)(buf + 4) = low;
        *(int*)(buf + 8) = unchecked((int)high);
        if (Native.D3DKMTQueryStatistics((nint)buf) < 0)
            return false;
        segmentCount = *(uint*)(buf + QueryStatisticsResultOffset);
        nodeCount = *(uint*)(buf + QueryStatisticsResultOffset + 4);
        return segmentCount <= 64 && nodeCount <= 128;
    }

    internal static unsafe bool TryQueryNodeRunningTime(uint high, uint low, uint nodeId, out long runningTime100ns)
    {
        runningTime100ns = 0;
        byte* buf = stackalloc byte[QueryStatisticsBufferSize];
        new Span<byte>(buf, QueryStatisticsBufferSize).Clear();
        *(uint*)buf = 5; // D3DKMT_QUERYSTATISTICS_NODE
        *(uint*)(buf + 4) = low;
        *(int*)(buf + 8) = unchecked((int)high);
        *(uint*)(buf + QueryStatisticsInputOffset) = nodeId;
        if (Native.D3DKMTQueryStatistics((nint)buf) < 0)
            return false;
        runningTime100ns = *(long*)(buf + QueryStatisticsResultOffset);
        return runningTime100ns >= 0;
    }

    private static unsafe bool TryQueryAdapterMemoryUsage(
        uint high,
        uint low,
        uint segmentCount,
        out ulong dedicatedBytes,
        out ulong sharedBytes,
        out ulong committedBytes)
    {
        dedicatedBytes = 0;
        sharedBytes = 0;
        committedBytes = 0;
        bool anySuccess = false;

        byte* buf = stackalloc byte[QueryStatisticsBufferSize];
        for (uint seg = 0; seg < segmentCount; seg++)
        {
            new Span<byte>(buf, QueryStatisticsBufferSize).Clear();
            *(uint*)buf = 3; // D3DKMT_QUERYSTATISTICS_SEGMENT
            *(uint*)(buf + 4) = low;
            *(int*)(buf + 8) = unchecked((int)high);
            *(uint*)(buf + QueryStatisticsInputOffset) = seg;
            if (Native.D3DKMTQueryStatistics((nint)buf) < 0)
                continue;

            anySuccess = true;
            ulong commitLimit = *(ulong*)(buf + QueryStatisticsResultOffset);
            ulong bytesCommitted = *(ulong*)(buf + QueryStatisticsResultOffset + 8);
            ulong bytesResident = *(ulong*)(buf + QueryStatisticsResultOffset + 16);
            uint aperture = *(uint*)(buf + QueryStatisticsResultOffset + 48);
            // Aperture segments or system-memory virtual segments (CommitLimit >= 1 TiB) count toward shared memory.
            bool isShared = aperture != 0 || commitLimit >= (1UL << 40);
            committedBytes += bytesCommitted;
            if (isShared)
                sharedBytes += bytesResident > 0 ? bytesResident : bytesCommitted;
            else
                dedicatedBytes += bytesResident > 0 ? bytesResident : bytesCommitted;
        }
        return anySuccess;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Luid { internal uint Low; internal int High; }

    [StructLayout(LayoutKind.Sequential)]
    private struct EnumAdapters3 { internal ulong Filter; internal uint NumAdapters; internal nint Adapters; }

    [StructLayout(LayoutKind.Sequential)]
    private struct AdapterInfo { internal uint Handle; internal Luid AdapterLuid; internal uint NumOfSources; internal int PresentMoveRegionsPreferred; }

    [StructLayout(LayoutKind.Sequential)]
    private struct OpenAdapter { internal Luid AdapterLuid; internal uint Handle; }

    [StructLayout(LayoutKind.Sequential)]
    private struct QueryAdapter { internal uint Handle, Type; internal nint Data; internal uint Size; }

    [StructLayout(LayoutKind.Sequential)]
    private struct SegmentSizeInfo
    {
        internal ulong DedicatedVideoMemory;
        internal ulong DedicatedSystemMemory;
        internal ulong SharedSystemMemory;
    }

    private static class Native
    {
        [DllImport("gdi32.dll", ExactSpelling = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        internal static extern int D3DKMTEnumAdapters3(ref EnumAdapters3 adapters);
        [DllImport("gdi32.dll", ExactSpelling = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        internal static extern int D3DKMTOpenAdapterFromLuid(ref OpenAdapter adapter);
        [DllImport("gdi32.dll", ExactSpelling = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        internal static extern int D3DKMTQueryAdapterInfo(ref QueryAdapter query);
        [DllImport("gdi32.dll", ExactSpelling = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        internal static extern int D3DKMTQueryStatistics(nint stats);
        [DllImport("gdi32.dll", ExactSpelling = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        internal static extern int D3DKMTCloseAdapter(ref uint handle);
    }
}
