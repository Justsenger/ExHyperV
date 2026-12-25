using System.Diagnostics;
using System.Runtime.InteropServices;

namespace ExHyperV.Tools;

internal sealed record DxgiAdapterMemoryInfo(ulong? DedicatedVideoMemory, ulong? SharedSystemMemory);

/// <summary>读取 DXGI DedicatedVideoMemory 与 SharedSystemMemory；D3DKMT 仅用于把适配器 LUID 精确关联到 PnP 实例。</summary>
internal static class DxgiGpuMemory
{
    internal static IReadOnlyDictionary<string, DxgiAdapterMemoryInfo> ReadAdapterMemoryInfo()
        => ReadAdapterMemoryInfo(knownAdapters: null);

    internal static unsafe IReadOnlyDictionary<string, DxgiAdapterMemoryInfo> ReadAdapterMemoryInfo(
        IReadOnlyList<(string InstanceId, string Name, bool IsComputeAccelerator)>? knownAdapters)
    {
        var readings = new List<(string InstanceId, ulong Dedicated, ulong Shared)>();
        var unmatchedParavirtDisplay = new List<(uint High, uint Low, string Description, ulong Dedicated, ulong Shared)>();
        nint factory = 0;
        try
        {
            var iid = new Guid("770aae78-f26f-4dba-a829-253c83d1b387"); // IDXGIFactory1
            Marshal.ThrowExceptionForHR(Native.CreateDXGIFactory1(ref iid, out factory));
            if (factory == 0) throw new InvalidDataException(SR.Infra_DxgiFactoryInvalid);
            var enumerate = (delegate* unmanaged[Stdcall]<nint, uint, nint*, int>)(*(nint**)factory)[12];
            bool reachedEnumerationEnd = false;
            for (uint index = 0; index < 256; index++)
            {
                nint adapter = 0;
                try
                {
                    int result = enumerate(factory, index, &adapter);
                    if (result == unchecked((int)0x887A0002)) // DXGI_ERROR_NOT_FOUND
                    {
                        reachedEnumerationEnd = true;
                        break;
                    }
                    Marshal.ThrowExceptionForHR(result);
                    if (adapter == 0) throw new InvalidDataException(SR.Infra_DxgiAdapterInvalid);
                    var getDescription = (delegate* unmanaged[Stdcall]<nint, AdapterDescription*, int>)(*(nint**)adapter)[10];
                    AdapterDescription description = default;
                    int descriptionResult = getDescription(adapter, &description);
                    if (descriptionResult < 0)
                    {
                        CoreDiagnostics.Report("GetAdapterDescriptionFailed", details: $"hresult=0x{descriptionResult:X8}");
                        continue;
                    }
                    if ((description.Flags & 3) != 0) continue; // REMOTE / SOFTWARE，不冒充物理显卡
                    uint high = unchecked((uint)description.AdapterLuid.High);
                    uint low = description.AdapterLuid.Low;
                    string? instanceId = ReadInstanceId(description.AdapterLuid);
                    if (instanceId != null)
                    {
                        readings.Add((instanceId, (ulong)description.DedicatedVideoMemory, (ulong)description.SharedSystemMemory));
                    }
                    else if (knownAdapters is { Count: > 0 } && D3dkmtTelemetryReader.IsParavirtualizedAdapter(high, low))
                    {
                        string descText = new string(description.Description, 0, 128).TrimEnd('\0');
                        unmatchedParavirtDisplay.Add((high, low, descText,
                            (ulong)description.DedicatedVideoMemory, (ulong)description.SharedSystemMemory));
                    }
                }
                finally { Release(adapter); }
            }
            if (!reachedEnumerationEnd) throw new InvalidDataException(SR.Infra_DxgiAdapterLimitExceeded);

            // ComputeOnly（如 NPU / MCDM）不在 DXGI 枚举中，补充通过 D3DKMTEnumAdapters3 读取真实共享内存上限。
            var wddmAdapters = D3dkmtTelemetryReader.EnumerateWddmAdapters();
            var unmatchedParavirtCompute = new List<WddmAdapterSnapshot>();
            foreach (var wddm in wddmAdapters)
            {
                if (!wddm.IsComputeOnly) continue;
                if (wddm.SharedSystemMemory is null && wddm.DedicatedVideoMemory is null) continue;
                if (!string.IsNullOrWhiteSpace(wddm.InstanceId))
                {
                    readings.Add((wddm.InstanceId, wddm.DedicatedVideoMemory ?? 0UL, wddm.SharedSystemMemory ?? 0UL));
                }
                else if (wddm.IsParavirtualized && knownAdapters is { Count: > 0 })
                {
                    unmatchedParavirtCompute.Add(wddm);
                }
            }

            if (knownAdapters is { Count: > 0 } && (unmatchedParavirtDisplay.Count > 0 || unmatchedParavirtCompute.Count > 0))
            {
                var matchedIds = new HashSet<string>(readings.Select(r => r.InstanceId), StringComparer.OrdinalIgnoreCase);
                foreach (var matched in MatchParavirtualizedMemory(knownAdapters, matchedIds, unmatchedParavirtDisplay, unmatchedParavirtCompute))
                    readings.Add(matched);
            }

            return MergeAdapterReadings(readings);
        }
        catch (Exception error)
        {
            CoreDiagnostics.Report("GpuMemoryQueryFailed", error: error);
            // 枚举未完成时不发布可能漏掉冲突项的部分结果；不回退注册表或按名称猜测。
            return new Dictionary<string, DxgiAdapterMemoryInfo>(StringComparer.OrdinalIgnoreCase);
        }
        finally { Release(factory); }
    }

    internal static IReadOnlyList<(string InstanceId, ulong Dedicated, ulong Shared)> MatchParavirtualizedMemory(
        IReadOnlyList<(string InstanceId, string Name, bool IsComputeAccelerator)> knownAdapters,
        IReadOnlySet<string> alreadyMatchedIds,
        IReadOnlyList<(uint High, uint Low, string Description, ulong Dedicated, ulong Shared)> unmatchedParavirtDisplay,
        IReadOnlyList<WddmAdapterSnapshot> unmatchedParavirtCompute)
    {
        var resolved = new List<(string InstanceId, ulong Dedicated, ulong Shared)>();
        var taken = new HashSet<string>(alreadyMatchedIds, StringComparer.OrdinalIgnoreCase);

        // 1) Display paravirtualized adapters (GPU-PV): prefer exact FriendlyName == DXGI Description, else 1-to-1 VEN_1414&DEV_008E.
        var remainingDisplay = new List<(uint High, uint Low, string Description, ulong Dedicated, ulong Shared)>();
        foreach (var item in unmatchedParavirtDisplay)
        {
            var exact = knownAdapters.Where(a => !a.IsComputeAccelerator && !taken.Contains(a.InstanceId)
                && !string.IsNullOrWhiteSpace(item.Description)
                && string.Equals(a.Name, item.Description, StringComparison.OrdinalIgnoreCase)).ToList();
            if (exact.Count == 1)
            {
                taken.Add(exact[0].InstanceId);
                resolved.Add((exact[0].InstanceId, item.Dedicated, item.Shared));
            }
            else
            {
                remainingDisplay.Add(item);
            }
        }

        if (remainingDisplay.Count == 1)
        {
            var pvDisplayCandidates = knownAdapters.Where(a => !a.IsComputeAccelerator && !taken.Contains(a.InstanceId)
                && IsMicrosoftParavirtDisplay(a.InstanceId)).ToList();
            if (pvDisplayCandidates.Count == 1)
            {
                taken.Add(pvDisplayCandidates[0].InstanceId);
                resolved.Add((pvDisplayCandidates[0].InstanceId, remainingDisplay[0].Dedicated, remainingDisplay[0].Shared));
            }
        }

        // 2) ComputeOnly paravirtualized adapters (NPU-PV): 1-to-1 match against present ComputeAccelerator (prefer VEN_1414&DEV_008A).
        if (unmatchedParavirtCompute.Count == 1)
        {
            var computeCandidates = knownAdapters.Where(a => a.IsComputeAccelerator && !taken.Contains(a.InstanceId)).ToList();
            var pvComputeCandidates = computeCandidates.Where(a => IsMicrosoftParavirtCompute(a.InstanceId)).ToList();
            var target = pvComputeCandidates.Count == 1 ? pvComputeCandidates[0]
                : computeCandidates.Count == 1 ? computeCandidates[0]
                : default;
            if (!string.IsNullOrWhiteSpace(target.InstanceId))
            {
                taken.Add(target.InstanceId);
                resolved.Add((target.InstanceId,
                    unmatchedParavirtCompute[0].DedicatedVideoMemory ?? 0UL,
                    unmatchedParavirtCompute[0].SharedSystemMemory ?? 0UL));
            }
        }

        return resolved;
    }

    /// <summary>返回需要通过 D3DKMTQueryStatistics 补充实时遥测的半虚拟化与 ComputeOnly 适配器 LUID 映射。</summary>
    internal static unsafe IReadOnlyList<(string InstanceId, uint High, uint Low, bool IsComputeOnly)> ResolveParavirtualizedAndComputeLuids(
        IReadOnlyList<(string InstanceId, string Name, bool IsComputeAccelerator)> knownAdapters)
    {
        var results = new List<(string InstanceId, uint High, uint Low, bool IsComputeOnly)>();
        var taken = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        // Read DXGI descriptions for non-software Display adapters so paravirtualized Display LUIDs match by exact name.
        var dxgiDescByLuid = new Dictionary<(uint High, uint Low), string>();
        nint factory = 0;
        try
        {
            var iid = new Guid("770aae78-f26f-4dba-a829-253c83d1b387");
            if (Native.CreateDXGIFactory1(ref iid, out factory) >= 0 && factory != 0)
            {
                var enumerate = (delegate* unmanaged[Stdcall]<nint, uint, nint*, int>)(*(nint**)factory)[12];
                for (uint index = 0; index < 64; index++)
                {
                    nint adapter = 0;
                    try
                    {
                        if (enumerate(factory, index, &adapter) < 0 || adapter == 0) break;
                        var getDesc = (delegate* unmanaged[Stdcall]<nint, AdapterDescription*, int>)(*(nint**)adapter)[10];
                        AdapterDescription desc = default;
                        if (getDesc(adapter, &desc) >= 0 && (desc.Flags & 3) == 0)
                        {
                            dxgiDescByLuid[(unchecked((uint)desc.AdapterLuid.High), desc.AdapterLuid.Low)] =
                                new string(desc.Description, 0, 128).TrimEnd('\0');
                        }
                    }
                    finally { Release(adapter); }
                }
            }
        }
        catch (Exception ex) { CoreDiagnostics.Report("DxgiAdapterEnumerationFailed", TraceEventType.Verbose, error: ex); }
        finally { Release(factory); }

        var wddm = D3dkmtTelemetryReader.EnumerateWddmAdapters();
        var unmatchedPvDisplay = new List<WddmAdapterSnapshot>();
        var unmatchedPvCompute = new List<WddmAdapterSnapshot>();

        foreach (var item in wddm)
        {
            if (!item.IsParavirtualized && !item.IsComputeOnly) continue;
            if (!string.IsNullOrWhiteSpace(item.InstanceId))
            {
                taken.Add(item.InstanceId);
                results.Add((item.InstanceId, item.LuidHigh, item.LuidLow, item.IsComputeOnly));
            }
            else if (item.IsParavirtualized)
            {
                if (item.IsComputeOnly) unmatchedPvCompute.Add(item);
                else unmatchedPvDisplay.Add(item);
            }
        }

        // Match paravirtualized Display LUIDs.
        var leftoverDisplay = new List<WddmAdapterSnapshot>();
        foreach (var item in unmatchedPvDisplay)
        {
            if (dxgiDescByLuid.TryGetValue((item.LuidHigh, item.LuidLow), out var desc) && !string.IsNullOrWhiteSpace(desc))
            {
                var exact = knownAdapters.Where(a => !a.IsComputeAccelerator && !taken.Contains(a.InstanceId)
                    && string.Equals(a.Name, desc, StringComparison.OrdinalIgnoreCase)).ToList();
                if (exact.Count == 1)
                {
                    taken.Add(exact[0].InstanceId);
                    results.Add((exact[0].InstanceId, item.LuidHigh, item.LuidLow, false));
                    continue;
                }
            }
            leftoverDisplay.Add(item);
        }

        if (leftoverDisplay.Count == 1)
        {
            var pvDisplay = knownAdapters.Where(a => !a.IsComputeAccelerator && !taken.Contains(a.InstanceId)
                && IsMicrosoftParavirtDisplay(a.InstanceId)).ToList();
            if (pvDisplay.Count == 1)
            {
                taken.Add(pvDisplay[0].InstanceId);
                results.Add((pvDisplay[0].InstanceId, leftoverDisplay[0].LuidHigh, leftoverDisplay[0].LuidLow, false));
            }
        }

        // Match paravirtualized ComputeOnly (NPU-PV) LUID.
        if (unmatchedPvCompute.Count == 1)
        {
            var computeAll = knownAdapters.Where(a => a.IsComputeAccelerator && !taken.Contains(a.InstanceId)).ToList();
            var pvCompute = computeAll.Where(a => IsMicrosoftParavirtCompute(a.InstanceId)).ToList();
            var target = pvCompute.Count == 1 ? pvCompute[0] : computeAll.Count == 1 ? computeAll[0] : default;
            if (!string.IsNullOrWhiteSpace(target.InstanceId))
            {
                taken.Add(target.InstanceId);
                results.Add((target.InstanceId, unmatchedPvCompute[0].LuidHigh, unmatchedPvCompute[0].LuidLow, true));
            }
        }

        return results;
    }

    private static bool IsMicrosoftParavirtDisplay(string instanceId) =>
        instanceId.Contains("VEN_1414&DEV_008E", StringComparison.OrdinalIgnoreCase);

    private static bool IsMicrosoftParavirtCompute(string instanceId) =>
        instanceId.Contains("VEN_1414&DEV_008A", StringComparison.OrdinalIgnoreCase);

    internal static IReadOnlyDictionary<string, DxgiAdapterMemoryInfo> MergeAdapterReadings(
        IEnumerable<(string InstanceId, ulong Dedicated, ulong Shared)> readings)
    {
        var result = new Dictionary<string, DxgiAdapterMemoryInfo>(StringComparer.OrdinalIgnoreCase);
        foreach (var (id, dedicated, shared) in readings)
        {
            if (string.IsNullOrWhiteSpace(id)) continue;
            if (result.TryGetValue(id, out var prev))
            {
                result[id] = new(
                    prev.DedicatedVideoMemory == dedicated ? prev.DedicatedVideoMemory : null,
                    prev.SharedSystemMemory == shared ? prev.SharedSystemMemory : null);
            }
            else
            {
                result[id] = new(dedicated, shared);
            }
        }
        return result;
    }

    internal static string? ReadInstanceId(uint high, uint low)
    {
        try { return ReadInstanceId(new Luid { High = unchecked((int)high), Low = low }); }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException) { return null; }
    }

    private static unsafe string? ReadInstanceId(Luid luid)
    {
        var open = new OpenAdapter { AdapterLuid = luid };
        int status = Native.D3DKMTOpenAdapterFromLuid(ref open);
        if (status < 0) return null;
        try
        {
            uint count = 0;
            var query = new QueryAdapter { Handle = open.Handle, Type = 30 /* PHYSICALADAPTERCOUNT */,
                Data = (nint)(&count), Size = sizeof(uint) };
            if (Native.D3DKMTQueryAdapterInfo(ref query) < 0 || count != 1)
                return null; // 联合适配器的容量不能直接当作其中某张物理卡的容量。

            const int capacity = 1024;
            char* buffer = stackalloc char[capacity];
            new Span<char>(buffer, capacity).Clear();
            uint length = capacity;
            var pnp = new PhysicalAdapterPnpKey { KeyType = 1 /* HARDWARE */,
                Destination = (nint)buffer, CharacterCount = (nint)(&length) };
            query.Type = 41; // PHYSICALADAPTERPNPKEY；公开 WDDM 2.2 查询，不读取注册表容量。
            query.Data = (nint)(&pnp);
            query.Size = (uint)sizeof(PhysicalAdapterPnpKey);
            status = Native.D3DKMTQueryAdapterInfo(ref query);
            if (status < 0 || length < 2 || length > capacity || buffer[length - 1] != '\0') return null;
            var key = new ReadOnlySpan<char>(buffer, (int)length - 1);
            if (key.Contains('\0')) return null;
            return InstanceIdFromHardwareKey(key.ToString());
        }
        finally
        {
            uint handle = open.Handle;
            int close = Native.D3DKMTCloseAdapter(ref handle);
            if (close < 0) CoreDiagnostics.Report("CloseAdapterFailed", details: $"ntstatus=0x{close:X8}");
        }
    }

    internal static string? InstanceIdFromHardwareKey(string key)
    {
        const string prefix = @"\REGISTRY\MACHINE\SYSTEM\";
        const string suffix = @"\Device Parameters";
        if (!key.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) ||
            !key.EndsWith(suffix, StringComparison.OrdinalIgnoreCase)) return null;
        string relative = key[prefix.Length..^suffix.Length];
        int separator = relative.IndexOf('\\');
        if (separator < 0) return null;
        string controlSet = relative[..separator];
        if (!controlSet.Equals("CurrentControlSet", StringComparison.OrdinalIgnoreCase) &&
            !(controlSet.Length == 13 && controlSet.StartsWith("ControlSet", StringComparison.OrdinalIgnoreCase) &&
              controlSet.AsSpan(10).IndexOfAnyExceptInRange('0', '9') < 0)) return null;
        relative = relative[(separator + 1)..];
        if (!relative.StartsWith(@"Enum\", StringComparison.OrdinalIgnoreCase)) return null;
        string id = relative[5..];
        var parts = id.Split('\\');
        return parts.Length == 3 && parts.All(part => !string.IsNullOrWhiteSpace(part)) ? id : null;
    }

    private static unsafe void Release(nint instance)
    {
        if (instance != 0)
            ((delegate* unmanaged[Stdcall]<nint, uint>)(*(nint**)instance)[2])(instance);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Luid { internal uint Low; internal int High; }

    [StructLayout(LayoutKind.Sequential)]
    private unsafe struct AdapterDescription
    {
        internal fixed char Description[128];
        internal uint VendorId, DeviceId, SubsystemId, Revision;
        internal nuint DedicatedVideoMemory, DedicatedSystemMemory, SharedSystemMemory;
        internal Luid AdapterLuid;
        internal uint Flags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct OpenAdapter { internal Luid AdapterLuid; internal uint Handle; }

    [StructLayout(LayoutKind.Sequential)]
    private struct QueryAdapter { internal uint Handle, Type; internal nint Data; internal uint Size; }

    [StructLayout(LayoutKind.Sequential)]
    private struct PhysicalAdapterPnpKey { internal uint Index, KeyType; internal nint Destination, CharacterCount; }

    private static class Native
    {
        [DllImport("dxgi.dll", ExactSpelling = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        internal static extern int CreateDXGIFactory1(ref Guid iid, out nint factory);
        [DllImport("gdi32.dll", ExactSpelling = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        internal static extern int D3DKMTOpenAdapterFromLuid(ref OpenAdapter adapter);
        [DllImport("gdi32.dll", ExactSpelling = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        internal static extern int D3DKMTQueryAdapterInfo(ref QueryAdapter query);
        [DllImport("gdi32.dll", ExactSpelling = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        internal static extern int D3DKMTCloseAdapter(ref uint handle);
    }
}
