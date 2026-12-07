namespace ExHyperV.Tools;

/// <summary>GPU 设备实例 ID 与 Hyper-V 可分区路径的统一规范化辅助器（区域无关）。</summary>
internal static class GpuDeviceId
{
    private const string DeviceNamespacePrefix = @"\\?\";
    private const string GpuParavSuffix = @"\GPUPARAV";

    /// <summary>规范化为大写 '#' 分隔键：去空白与 \\?\ 前缀、截断接口 GUID、统一分隔符为 '#' 并去除首尾 '#'。</summary>
    internal static string NormalizeHash(string? deviceId)
    {
        string core = StripPrefixAndInterfaceGuid(deviceId, toUpperInvariant: true);
        return core.Length == 0 ? string.Empty : core.Replace('\\', '#').Trim('#');
    }

    /// <summary>规范化为大写 '\' 分隔 PnP 实例键：去空白与 \\?\ 前缀、截断接口 GUID、统一分隔符为 '\' 并去除首尾 '\'。</summary>
    internal static string NormalizeInstancePath(string? deviceId)
    {
        string core = StripPrefixAndInterfaceGuid(deviceId, toUpperInvariant: true);
        return core.Length == 0 ? string.Empty : core.Replace('#', '\\').Trim('\\');
    }

    /// <summary>规范化为紧凑大写键（无分隔符），与持久化元数据 ExHyperV.GpuDrivers 键格式保持兼容。</summary>
    internal static string NormalizeCompact(string? deviceId)
    {
        string hash = NormalizeHash(deviceId);
        return hash.Length == 0 ? string.Empty : hash.Replace("#", string.Empty, StringComparison.Ordinal);
    }

    /// <summary>提取保留原始大小写的 PnP 设备实例标识；非标准分区路径时返回原字符串。</summary>
    internal static string ExtractRebindDeviceInstanceId(string id)
    {
        if (string.IsNullOrEmpty(id)) return id;
        string path = id.StartsWith(DeviceNamespacePrefix, StringComparison.Ordinal) ? id[4..] : id;
        int end = path.IndexOf("#{", StringComparison.Ordinal);
        return end >= 0 ? path[..end].Replace('#', '\\') : id;
    }

    /// <summary>判断是否为 Hyper-V 半虚拟化 GPU-PV 接口路径（\GPUPARAV）。</summary>
    internal static bool IsGpuParavPath(string? path)
        => !string.IsNullOrEmpty(path) && path.EndsWith(GpuParavSuffix, StringComparison.OrdinalIgnoreCase);

    /// <summary>同一物理卡同时暴露裸 SR-IOV 与 \GPUPARAV 路径时，优先选用 \GPUPARAV。</summary>
    internal static bool ShouldPreferPartitionablePath(string candidate, string existing)
        => IsGpuParavPath(candidate) && !IsGpuParavPath(existing);

    /// <summary>按物理卡规范化键对 Msvm_PartitionableGpu 路径去重，同卡优先保留 \GPUPARAV。</summary>
    internal static Dictionary<string, string> IndexPartitionablePool(IEnumerable<string> pool)
    {
        var indexed = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (string path in pool)
        {
            if (string.IsNullOrWhiteSpace(path)) continue;
            string key = NormalizeHash(path);
            if (key.Length == 0) continue;
            if (!indexed.TryGetValue(key, out string? existing) || ShouldPreferPartitionablePath(path, existing))
                indexed[key] = path;
        }
        return indexed;
    }

    private static string StripPrefixAndInterfaceGuid(string? deviceId, bool toUpperInvariant)
    {
        if (string.IsNullOrWhiteSpace(deviceId)) return string.Empty;
        string s = deviceId.Trim();
        if (toUpperInvariant) s = s.ToUpperInvariant();
        if (s.StartsWith(DeviceNamespacePrefix, StringComparison.Ordinal)) s = s[4..];
        int suffix = s.IndexOf("#{", StringComparison.Ordinal);
        if (suffix < 0) suffix = s.IndexOf('{');
        if (suffix >= 0) s = s[..suffix];
        return s;
    }
}
