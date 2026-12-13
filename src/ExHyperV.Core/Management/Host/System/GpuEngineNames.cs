using System.Globalization;
using ExHyperV.Tools;

namespace ExHyperV.Services;

/// <summary>一个 Windows 图形适配器节点的名称。使用适配器标识和节点号关联计数器，勿以显示名作为主键。</summary>
/// <param name="DeviceInstanceId">设备实例路径，无法确定时为空。</param>
/// <param name="LuidHigh">适配器本地标识高位。</param>
/// <param name="LuidLow">适配器本地标识低位。</param>
/// <param name="NodeIndex">驱动返回的节点号。</param>
/// <param name="EngineType">Windows 引擎类型，元数据查询失败时为空。</param>
/// <param name="RawName">Windows 标准计数器名或驱动自定义原名。</param>
/// <param name="DisplayName">当前界面语言的名称。</param>
public sealed record HostGpuEngineName(string? DeviceInstanceId, uint LuidHigh, uint LuidLow,
    uint NodeIndex, int? EngineType, string RawName, string DisplayName);

/// <summary>按 Windows 类型和设备厂商解析 GPU 引擎名称。名称不参与占用率计算。</summary>
public static class GpuEngineNames
{
    // DXGK_ENGINE_TYPE order. Type 0 (Other) carries a vendor-defined name.
    private static readonly (string Raw, Func<string> Label)[] Standard =
    [
        ("Other", static () => SR.GpuEngine_Other),
        ("3D", static () => SR.GpuEngine_ThreeD),
        ("VideoDecode", static () => SR.GpuEngine_VideoDecode),
        ("VideoEncode", static () => SR.GpuEngine_VideoEncode),
        ("VideoProcessing", static () => SR.GpuEngine_VideoProcessing),
        ("SceneAssembly", static () => SR.GpuEngine_SceneAssembly),
        ("Copy", static () => SR.GpuEngine_Copy),
        ("LegacyOverlay", static () => SR.GpuEngine_LegacyOverlay),
        ("Crypto", static () => SR.GpuEngine_Crypto),
        ("VideoCodec", static () => SR.GpuEngine_VideoCodec),
    ];

    // Expand only observed ordinals. A new spelling or ordinal must remain visible verbatim.
    private sealed class NameMap : Dictionary<string, Func<string>>
    {
        internal NameMap() : base(StringComparer.OrdinalIgnoreCase) { }
        internal readonly Dictionary<string, (string Family, Func<string> Label)> Families = new(StringComparer.OrdinalIgnoreCase);

        internal void Add(string prefix, int first, int last, Func<string> label)
        {
            for (int i = first; i <= last; i++)
            {
                string number = i.ToString(CultureInfo.InvariantCulture);
                Add(prefix + number, () => $"{label()} {number}");
                Families.Add(prefix + number, (prefix.TrimEnd(' ', '_'), label));
            }
        }
    }

    // Includes static candidates, but never manufactures nodes that a device did not report.
    private static readonly Dictionary<GpuDriverVendor, NameMap> ByVendor = new()
    {
        [GpuDriverVendor.Amd] = new()
        {
            { "2nd True Audio", static () => SR.GpuEngine_SecondAudio },
            { "Compute ", 0, 3, static () => SR.GpuEngine_Compute },
            { "High Priority 3D", static () => SR.GpuEngine_Priority3D },
            { "High Priority Compute", static () => SR.GpuEngine_PriorityCompute },
            { "Internal ", 0, 0, static () => SR.GpuEngine_Internal },
            { "Security", static () => SR.GpuEngine_Security },
            { "Security ", 0, 1, static () => SR.GpuEngine_Security },
            { "SmartAccess Transfer Engine", static () => SR.GpuEngine_Transfer },
            { "Timer ", 0, 0, static () => SR.GpuEngine_Timer },
            { "True Audio", static () => SR.GpuEngine_Audio },
            { "True Audio ", 0, 1, static () => SR.GpuEngine_Audio },
            { "Video Codec ", 0, 1, static () => SR.GpuEngine_VideoCodec },
            { "Video Codec Engine", static () => SR.GpuEngine_VideoCodec },
            { "Video Decode", static () => SR.GpuEngine_VideoDecode },
            { "Video Decode ", 0, 1, static () => SR.GpuEngine_VideoDecode },
            { "Video Encode ", 0, 0, static () => SR.GpuEngine_VideoEncode },
            { "Video High Priority Codec ", 0, 1, static () => SR.GpuEngine_PriorityCodec },
            { "Video JPEG", static () => SR.GpuEngine_Jpeg },
            { "Video JPEG ", 0, 1, static () => SR.GpuEngine_Jpeg },
            { "Video Processing Engine", static () => SR.GpuEngine_VideoProcessing },
            { "Video Processing Engine Scheduler", static () => SR.GpuEngine_VideoScheduler },
            { "Video Processor", static () => SR.GpuEngine_VideoProcessing },
            { "Video Processor Engine", static () => SR.GpuEngine_VideoProcessing },
            { "Video Unified Scheduler", static () => SR.GpuEngine_VideoScheduler },
        },
        [GpuDriverVendor.Intel] = new()
        {
            { "Compute", static () => SR.GpuEngine_Compute },
            { "GDI Render", static () => SR.GpuEngine_GdiRender },
            { "Neural", static () => SR.GpuEngine_Neural },
            { "Paging", static () => SR.GpuEngine_Paging },
        },
        [GpuDriverVendor.Nvidia] = new()
        {
            { "Compute_", 0, 1, static () => SR.GpuEngine_Compute },
            { "Cuda", static () => SR.GpuEngine_Cuda },
            { "Graphics_", 1, 1, static () => SR.GpuEngine_Graphics },
            { "JPEG_Decode_", 0, 7, static () => SR.GpuEngine_JpegDecode },
            { "NVEnc_", 1, 4, static () => SR.GpuEngine_NvEnc },
            { "OFA_", 0, 1, static () => "OFA" },
            { "Security", static () => SR.GpuEngine_Security },
            { "Security_", 1, 1, static () => SR.GpuEngine_Security },
            { "VR", static () => "VR" },
        },
        [GpuDriverVendor.Qualcomm] = new()
        {
            { "3D Core", static () => SR.GpuEngine_ThreeD },
            { "Compute", static () => SR.GpuEngine_Compute },
            { "Decryption", static () => SR.GpuEngine_Decryption },
            { "HW Rotator", static () => SR.GpuEngine_Rotator },
            { "Video Encode", static () => SR.GpuEngine_VideoEncode },
            { "Video Encode/Decode", static () => SR.GpuEngine_VideoCodec },
            { "Video Engine ", 1, 3, static () => SR.GpuEngine_VideoEngine },
            { "Video Processor", static () => SR.GpuEngine_VideoProcessing },
        },
    };

    /// <summary>按需读取当前硬件节点，保留不同适配器标识和同名节点。无需开始性能采样。</summary>
    /// <returns>当前可枚举的图形适配器节点及其原名、显示名称。</returns>
    public static IReadOnlyList<HostGpuEngineName> Read()
    {
        var names = new List<HostGpuEngineName>();
        D3dkmtTelemetryReader.EnumerateAdapters((adapter, node, type, friendlyName) =>
        {
            string raw = type is > 0 && type.Value < Standard.Length ? Standard[type.Value].Raw : friendlyName;
            names.Add(new(adapter.InstanceId, adapter.LuidHigh, adapter.LuidLow, node, type, raw,
                GetDisplayName(adapter.InstanceId, raw, node)));
        });
        return names;
    }

    /// <summary>解析 Windows 计数器的原始引擎名，未知名称原样返回，空名称仅按节点号区分。</summary>
    /// <param name="deviceInstanceId">设备实例路径，用于区分厂商。</param>
    /// <param name="rawName">不含计数器实例前缀与重复实例后缀的原名。</param>
    /// <param name="nodeIndex">节点号，仅在原名为空时使用。</param>
    /// <returns>当前语言的引擎名称，未匹配时保留原名。</returns>
    public static string GetDisplayName(string? deviceInstanceId, string? rawName, uint nodeIndex)
    {
        if (string.IsNullOrWhiteSpace(rawName)) return SR.GpuEngine_Unnamed(nodeIndex);
        foreach (var (raw, label) in Standard)
            if (raw.Equals(rawName, StringComparison.OrdinalIgnoreCase)) return label();

        return VendorNames(deviceInstanceId)?.TryGetValue(rawName, out var display) == true
            ? display() : rawName;
    }

    // Only remove ordinals registered for this vendor. Unknown names remain verbatim.
    internal static (string Family, string Label) GetFamily(string device, string raw, int index)
    {
        if (string.IsNullOrWhiteSpace(raw)) return ($"#{index}", SR.GpuEngine_Unnamed((uint)index));
        if (VendorNames(device)?.Families.TryGetValue(raw, out var family) == true)
            return (family.Family, family.Label());
        return (raw, GetDisplayName(device, raw, (uint)index));
    }

    private static NameMap? VendorNames(string? deviceInstanceId)
    {
        var vendor = GpuDriverPackageResolver.ResolveVendor(deviceInstanceId, null, null, null);
        if (vendor == GpuDriverVendor.Unknown && deviceInstanceId?.Contains("4D4F4351", StringComparison.OrdinalIgnoreCase) == true)
            vendor = GpuDriverVendor.Qualcomm;
        return ByVendor.GetValueOrDefault(vendor);
    }
}
