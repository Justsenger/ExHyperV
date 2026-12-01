namespace ExHyperV.Services;

/// <summary>规范化 Windows 性能计数器（PDH）实例名称并识别重复实例后缀。</summary>
internal static class PerfCounterInstanceName
{
    /// <summary>按 PDH 实例名规范转换对象或虚拟机名称中的保留字符。</summary>
    internal static string Normalize(string? name)
    {
        if (string.IsNullOrEmpty(name)) return string.Empty;
        return name
            .Replace('(', '[')
            .Replace(')', ']')
            .Replace('#', '_')
            .Replace('/', '_')
            .Replace('\\', '_');
    }

    /// <summary>判断计数器实例名是否为候选实例名对应的 PDH 重复后缀（<c>candidate#数字</c>）。</summary>
    internal static bool HasDuplicateSuffix(string? instance, string candidate)
        => !string.IsNullOrEmpty(instance)
            && !string.IsNullOrEmpty(candidate)
            && instance.StartsWith(candidate + "#", StringComparison.OrdinalIgnoreCase)
            && uint.TryParse(instance.AsSpan(candidate.Length + 1), out _);
}
