using System.Globalization;
using ExHyperV.Models;
using ExHyperV.Tools;

namespace ExHyperV.Services;

/// <summary>
/// 虚拟机特性兼容性诊断模块。
/// 统一收口“设置开关可用性诊断”与“虚拟机开机失败嫌疑项排查”，共用同一份 WMI 版本基线与宿主硬件能力规则。
/// </summary>
public static class VmFeatureDiagnostics
{
    internal enum PlatformRequirement
    {
        None = 0,
        RequiresX64,
        RequiresArm64,
        RequiresIntel,
        RequiresAmd,
        RequiresHardwareIsolation,
        NestedVirtualizationX64Only
    }

    internal readonly record struct FeatureRule(
        int MinHostBuild,
        string? MinVmVersion,
        PlatformRequirement Platform = PlatformRequirement.None);

    // 源自 HyperV-WMI-Documentation/data/version_matrix.csv 与 data/db/canonical.json
    private static readonly Dictionary<string, FeatureRule> ProcessorNativeRules = new(StringComparer.OrdinalIgnoreCase)
    {
        ["LimitProcessorFeatures"] = new(9200, null, PlatformRequirement.RequiresX64),
        ["LimitCPUID"] = new(9200, null, PlatformRequirement.RequiresX64),
        ["ExposeVirtualizationExtensions"] = new(14393, "8.0"),
        ["HideHypervisorPresent"] = new(14393, "8.0"),
        ["DisableSpeculationControls"] = new(17134, null),
        ["EnablePerfmonPmu"] = new(17763, "9.0", PlatformRequirement.RequiresIntel),
        ["EnablePerfmonLbr"] = new(17763, "9.0", PlatformRequirement.RequiresIntel),
        ["EnablePerfmonPebs"] = new(17763, "9.0", PlatformRequirement.RequiresIntel),
        ["EnablePerfmonIpt"] = new(18362, "9.1", PlatformRequirement.RequiresIntel),
        ["EnablePageShattering"] = new(19041, null),
        ["AllowACountMCount"] = new(19041, null, PlatformRequirement.RequiresX64),
        ["LimitProcessorFeaturesMode"] = new(20348, "10.0", PlatformRequirement.RequiresX64),
        ["ApicMode"] = new(20348, "10.0", PlatformRequirement.RequiresX64),
        ["CpuBrandString"] = new(20348, null, PlatformRequirement.RequiresX64),
        ["PerfCpuFreqCapMhz"] = new(20348, null),
        ["MaxProcessorCountPerL3"] = new(20348, "10.0", PlatformRequirement.RequiresAmd),
        ["MaxClusterCountPerSocket"] = new(20348, "10.0", PlatformRequirement.RequiresAmd),
        ["L3CacheWays"] = new(22000, null),
        ["EnableSocketTopology"] = new(22000, "10.0"),
        ["EnablePerfmonArchPmu"] = new(22621, "10.0"),
        ["ExtendedVirtualizationExtensions"] = new(22621, null, PlatformRequirement.RequiresHardwareIsolation),
        ["MaxHwIsolatedGuests"] = new(22621, null, PlatformRequirement.RequiresHardwareIsolation),
        ["L3ProcessorDistributionPolicy"] = new(22621, "11.0", PlatformRequirement.RequiresAmd),
        ["PhysicalAddressWidth"] = new(26100, "11.1"),
        ["PerfCpuFreqMinMhz"] = new(28000, null),
        ["PerfCpuFreqDesiredMhz"] = new(28000, null),
        ["PerfCpuAutonomousActivityWindow"] = new(28000, null),
        ["PerfCpuEnergyPerformancePreference"] = new(28000, null),
        ["PerfCpuIgnoreHostMaxFrequency"] = new(28000, null),
        ["LpiMode"] = new(28000, "12.1", PlatformRequirement.RequiresArm64)
    };

    private static readonly Dictionary<string, FeatureRule> MemoryNativeRules = new(StringComparer.OrdinalIgnoreCase)
    {
        ["SgxEnabled"] = new(15063, "8.1", PlatformRequirement.RequiresIntel),
        ["SgxSize"] = new(15063, "8.1", PlatformRequirement.RequiresIntel),
        ["SgxLaunchControlMode"] = new(17134, "8.3", PlatformRequirement.RequiresIntel),
        ["SgxLaunchControlDefault"] = new(17134, "8.3", PlatformRequirement.RequiresIntel),
        ["HugePagesEnabled"] = new(17134, "8.3"),
        ["MemoryEncryptionPolicy"] = new(20348, "10.0"),
        ["BackingType"] = new(26100, "12.0"),
        ["BackingPageSize"] = new(26100, null),
        ["EnableHotHint"] = new(26100, "12.0"),
        ["EnableColdHint"] = new(26100, "12.0"),
        ["EnableEpf"] = new(26100, "12.0"),
        ["EnablePrivateCompressionStore"] = new(26100, "12.0"),
        ["MemoryAccessTrackingPolicy"] = new(26100, "12.0"),
        ["CxlEnabled"] = new(28000, "12.2"),
        ["DynMemOperationAlignment"] = new(29617, "12.0"),
        ["EnableGpaPinning"] = new(29617, "12.5")
    };

    [ThreadStatic]
    private static int? _scopedHostBuildOverride;

    /// <summary>在当前线程作用域内临时覆盖宿主机 Build 号，供确定性离线夹具生成与跨版本回归测试使用。</summary>
    internal static IDisposable PushHostBuildOverride(int hostBuild)
    {
        int? previous = _scopedHostBuildOverride;
        _scopedHostBuildOverride = hostBuild;
        return new HostBuildOverrideScope(previous);
    }

    private sealed class HostBuildOverrideScope(int? previous) : IDisposable
    {
        private bool _disposed;
        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            _scopedHostBuildOverride = previous;
        }
    }

    /// <summary>返回当前宿主机 Windows Build 号。</summary>
    internal static int GetCurrentHostBuild() => _scopedHostBuildOverride ?? Environment.OSVersion.Version.Build;

    /// <summary>将已知 Windows Build 映射为面向用户的系统版本名称。</summary>
    internal static string FormatHostBuildOsName(int build) => build switch
    {
        <= 14393 => "Windows 10 1607 / Server 2016",
        <= 15063 => "Windows 10 1703",
        <= 17134 => "Windows 10 1803",
        <= 17763 => "Windows 10 1809 / Server 2019",
        <= 18362 => "Windows 10 1903",
        <= 19041 => "Windows 10 2004",
        <= 20348 => "Windows Server 2022",
        <= 22000 => "Windows 11 21H2",
        <= 22621 => "Windows 11 22H2",
        <= 26100 => "Windows 11 24H2 / Server 2025",
        <= 28000 => "Windows 11 26H1",
        _ => $"Windows Build {build}"
    };

    /// <summary>尝试解析虚拟机配置版本（如 "12.0"、"9.2"）。</summary>
    internal static bool TryParseVmVersion(string? raw, out Version version)
    {
        version = new Version(0, 0);
        if (string.IsNullOrWhiteSpace(raw)) return false;
        string trimmed = raw.Trim();
        if (Version.TryParse(trimmed, out var parsed) && parsed.Major > 0)
        {
            version = new Version(parsed.Major, Math.Max(0, parsed.Minor));
            return true;
        }
        return false;
    }

    internal static VmModificationCondition EvaluateMissingProperty(
        string nativeName,
        bool isMemory,
        string? vmVersion,
        int? hostBuildOverride = null)
    {
        var table = isMemory ? MemoryNativeRules : ProcessorNativeRules;
        if (table.TryGetValue(nativeName, out var rule))
        {
            int hostBuild = hostBuildOverride ?? GetCurrentHostBuild();
            if (hostBuild > 0 && rule.MinHostBuild > 0 && hostBuild < rule.MinHostBuild)
                return VmModificationCondition.HostOsVersionTooLow(rule.MinHostBuild, FormatHostBuildOsName(rule.MinHostBuild));

            if (!string.IsNullOrWhiteSpace(rule.MinVmVersion)
                && TryParseVmVersion(vmVersion, out var curVer)
                && TryParseVmVersion(rule.MinVmVersion, out var minVer)
                && curVer < minVer)
            {
                return VmModificationCondition.VmConfigVersionTooLow(rule.MinVmVersion, vmVersion!.Trim());
            }
        }
        return VmModificationCondition.MissingOnHost();
    }

    internal static VmModificationCondition EvaluateVmVersionRequirement(
        string nativeName,
        bool isMemory,
        string? vmVersion)
    {
        var table = isMemory ? MemoryNativeRules : ProcessorNativeRules;
        if (!table.TryGetValue(nativeName, out var rule) || string.IsNullOrWhiteSpace(rule.MinVmVersion))
            return VmModificationCondition.Allowed;

        if (TryParseVmVersion(vmVersion, out var curVer)
            && TryParseVmVersion(rule.MinVmVersion, out var minVer)
            && curVer < minVer)
        {
            return VmModificationCondition.VmConfigVersionTooLow(rule.MinVmVersion, vmVersion!.Trim());
        }

        return VmModificationCondition.Allowed;
    }

    internal static VmModificationCondition EvaluatePlatformRequirement(
        PlatformRequirement requirement,
        VmProcessorService.HostCapabilities host) => requirement switch
    {
        PlatformRequirement.RequiresX64 => host.IsX64 ? VmModificationCondition.Allowed : VmModificationCondition.RequiresX64(),
        PlatformRequirement.RequiresArm64 => host.IsArm64 ? VmModificationCondition.Allowed : VmModificationCondition.RequiresArm64(),
        PlatformRequirement.RequiresIntel => host.IsIntel ? VmModificationCondition.Allowed : VmModificationCondition.RequiresIntel(),
        PlatformRequirement.RequiresAmd => host.IsX64 && !host.IsIntel ? VmModificationCondition.Allowed : VmModificationCondition.RequiresAmd(),
        PlatformRequirement.RequiresHardwareIsolation => host.HardwareIsolationSupported ? VmModificationCondition.Allowed : VmModificationCondition.RequiresHardwareIsolation(),
        PlatformRequirement.NestedVirtualizationX64Only => host.IsArm64 ? VmModificationCondition.NestedVirtualizationUnsupportedOnArm64() : VmModificationCondition.Allowed,
        _ => VmModificationCondition.Allowed
    };

    internal static VmModificationCondition EvaluateProcessorPlatform(
        string nativeName,
        VmProcessorService.HostCapabilities host)
    {
        if (!ProcessorNativeRules.TryGetValue(nativeName, out var rule))
            return VmModificationCondition.Allowed;
        return EvaluatePlatformRequirement(rule.Platform, host);
    }

    /// <summary>
    /// 事后诊断：扫描虚拟机已启用的处理器与内存特性，结合同一套宿主能力规则与运行期已知风险项，
    /// 返回可能导致当前宿主机无法启动该虚拟机的嫌疑特性键列表。
    /// </summary>
    internal static string[] DetectUnsupportedStartFeatures(
        VmProcessorSettings? proc,
        VmMemorySettings? mem,
        VmProcessorService.HostCapabilities? host)
    {
        var suspects = new List<string>();

        // 1. 与开关诊断共享的静态平台规则（专门捕捉导入或外部修改的已启用项）
        if (proc != null && host != null)
        {
            // 部分 ARM64 宿主机尚不支持嵌套虚拟化，仅在开机实际失败时纳入事后排查，不提前硬拦开关。
            if (proc.ExposeVirtualizationExtensions == true && host.IsArm64)
            {
                suspects.Add("NestedVirt");
            }

            if ((proc.EnablePerfmonPmu == true || proc.EnablePerfmonLbr == true || proc.EnablePerfmonPebs == true || proc.EnablePerfmonIpt == true)
                && !EvaluateProcessorPlatform("EnablePerfmonPmu", host).CanModify)
            {
                suspects.Add("IntelPerfmon");
            }

            if (proc.HardwareIsolationExtensionsEnabled == true
                && !EvaluateProcessorPlatform("ExtendedVirtualizationExtensions", host).CanModify)
            {
                suspects.Add("HwIsolation");
            }

            if (proc.ApicMode is not null and not VmApicMode.Default
                && !EvaluateProcessorPlatform("ApicMode", host).CanModify)
            {
                suspects.Add("ApicMode");
            }

            if (proc.LpiMode is not null and not LpiMode.Default
                && !EvaluateProcessorPlatform("LpiMode", host).CanModify)
            {
                suspects.Add("LpiMode");
            }
        }

        // 2. 运行期硬件兜底项（WMI 允许写入但具体物理机启动时可能拒绝的特性）
        if (mem != null)
        {
            // 部分 Intel 机型（如 11 代及以上酷睿）无 SGX，开启后开机报 0xC0350005。
            if (mem.SgxEnabled == true)
                suspects.Add("SGX");
            if (mem.CxlEnabled == true)
                suspects.Add("CXL");
            if (mem.BackingPageSize == 2)
                suspects.Add("HugePages1Gb");
            if (mem.MemoryEncryptionPolicy == 2)
                suspects.Add("MemEncryption");
        }

        return suspects.ToArray();
    }
}
