using System.Diagnostics;
using System.IO;
using Microsoft.Win32;

namespace ExHyperV.Services;

internal static partial class GpuWindowsPlanMergerAndExecutor
{
    internal const int Win11MinWindowsBuild = 22000;
    internal const int HevcHardwareEncodeMinWindowsBuild = 26100;
    internal const int DisplayRefreshRateMinWindowsBuild = 26100;
    internal const int SoftwareMftEncoderDefaultMinWindowsBuild = 17763;
    internal const int SafeHwEnc444PerfThresholdMs = 250;
    internal const int SafeHwEncConsecFramesForFallback = 30;
    internal const int HardwareFixedEncodeQp = 22;
    internal const int StandardRefreshRateHz = 60;
    internal const int MaxSweetSpotRefreshRateHz = 125;
    internal const int HighRefreshSweetSpotHz = 120;

    private static readonly byte[] MfVideoFormatH264Bytes =
        new Guid("34363248-0000-0010-8000-00AA00389B71").ToByteArray();
    private static readonly byte[] MfVideoFormatHevcBytes =
        new Guid("43564548-0000-0010-8000-00AA00389B71").ToByteArray();

    private const string TerminalServicesPolicySubKey = @"Policies\Microsoft\Windows NT\Terminal Services";
    private const string TerminalServicesH264EncodingSubKey = @"Policies\Microsoft\Windows NT\Terminal Services\H264Encoding";
    private const string TerminalServicesHevcEncodingSubKey = @"Policies\Microsoft\Windows NT\Terminal Services\HevcEncoding";
    private const string WindowsCurrentVersionSubKey = @"Microsoft\Windows NT\CurrentVersion";

    /// <summary>按宿主/虚拟机/显卡/来宾系统环境推导增强会话（RDP）策略所需的输入参数。</summary>
    internal sealed record EnhancedSessionRecommendationInput(
        int? GuestBuildNumber,
        int? HostDisplayRefreshRateHz,
        int? VmProcessorCount,
        GpuDriverVendor PrimaryDisplayVendor,
        bool HasHardwareAvcEncoderMft,
        bool HasNvidiaDisplayGpu = false,
        bool HasHardwareHevcEncoderMft = false,
        bool HasUnsupportedHevcDisplayGpu = false,
        bool HasAmdDisplayGpu = false);

    /// <summary>根据设备能力自动推导出的增强会话（RDP）离线策略推荐结果。</summary>
    internal sealed record EnhancedSessionPolicyRecommendation(
        bool UseDisplayRefreshRateKey,
        int TargetRefreshRateHz,
        int LegacyFrameIntervalMs,
        int ImageQuality,
        bool PreferHardwareAvcEncode,
        bool PreferAvc444,
        bool EnumerateHardwareBeforeSoftware,
        string Summary,
        bool GuestBuildKnown = true,
        bool DisableSoftwareMftEncode = false,
        bool DisableChromaForHwEncode = false,
        int? HwEnc444PerfThresholdMs = null,
        int? NumLowPerfConsecFramesForFallback = null,
        bool PreferHardwareHevcEncode = false,
        string EncodeTier = "Tier3-Software",
        int? HardwareEncodeFixedQp = null);

    /// <summary>
    /// 结合 Hyper-V 虚拟处理器数量与处理器资源百分比上限（单位 0.001%，100000 表示 100%），
    /// 计算用于推导编码与刷新率负载能力的等效 vCPU 核数。
    /// </summary>
    internal static int? ComputeEffectiveVmProcessorCount(int? rawProcessorCount, ulong? processorLimitRaw = null)
    {
        if (!rawProcessorCount.HasValue || rawProcessorCount.Value <= 0)
            return null;
        if (!processorLimitRaw.HasValue || processorLimitRaw.Value == 0 || processorLimitRaw.Value >= 100_000UL)
            return rawProcessorCount.Value;
        int scaled = (int)Math.Floor(rawProcessorCount.Value * (processorLimitRaw.Value / 100_000.0) + 1e-6);
        return Math.Max(1, scaled);
    }

    /// <summary>检查当前合并后的 Windows 驱动部署计划中是否包含原生 64 位硬件 H.264/AVC 编码器 MFT。</summary>
    internal static bool HasHardwareAvcEncoderMft(GpuWindowsMergedPlan plan)
    {
        foreach (GpuMftRegistrationSpec spec in plan.MftSpecs)
        {
            if (spec.View != GpuRegistryView.Native64 || !spec.IsEncoder)
                continue;
            if (ContainsByteSequence(spec.OutputTypes, MfVideoFormatH264Bytes))
                return true;
            string probe = $"{spec.FriendlyName} {spec.GuestDllPath} {spec.PackageRelativeDllPath}";
            bool mentionsH264 = probe.Contains("h264", StringComparison.OrdinalIgnoreCase) ||
                                probe.Contains("h.264", StringComparison.OrdinalIgnoreCase) ||
                                probe.Contains("avc", StringComparison.OrdinalIgnoreCase);
            bool mentionsOther = probe.Contains("hevc", StringComparison.OrdinalIgnoreCase) ||
                                 probe.Contains("h265", StringComparison.OrdinalIgnoreCase) ||
                                 probe.Contains("h.265", StringComparison.OrdinalIgnoreCase) ||
                                 probe.Contains("av1", StringComparison.OrdinalIgnoreCase) ||
                                 probe.Contains("vp9", StringComparison.OrdinalIgnoreCase);
            if (mentionsH264 && !mentionsOther)
                return true;
        }
        return false;
    }

    /// <summary>检查当前合并后的 Windows 驱动部署计划中是否包含原生 64 位硬件 HEVC/H.265 编码器 MFT。</summary>
    internal static bool HasHardwareHevcEncoderMft(GpuWindowsMergedPlan plan)
    {
        foreach (GpuMftRegistrationSpec spec in plan.MftSpecs)
        {
            if (spec.View != GpuRegistryView.Native64 || !spec.IsEncoder)
                continue;
            if (ContainsByteSequence(spec.OutputTypes, MfVideoFormatHevcBytes))
                return true;
            string probe = $"{spec.FriendlyName} {spec.GuestDllPath} {spec.PackageRelativeDllPath}";
            bool mentionsHevc = probe.Contains("hevc", StringComparison.OrdinalIgnoreCase) ||
                                probe.Contains("h265", StringComparison.OrdinalIgnoreCase) ||
                                probe.Contains("h.265", StringComparison.OrdinalIgnoreCase);
            bool mentionsOther = probe.Contains("av1", StringComparison.OrdinalIgnoreCase) ||
                                 probe.Contains("vp9", StringComparison.OrdinalIgnoreCase);
            if (mentionsHevc && !mentionsOther)
                return true;
        }
        return false;
    }

    private static bool ContainsByteSequence(byte[]? buffer, byte[] pattern)
    {
        if (buffer == null || buffer.Length < pattern.Length || pattern.Length == 0)
            return false;
        return buffer.AsSpan().IndexOf(pattern) >= 0;
    }

    /// <summary>
    /// 结合宿主机显示器刷新率、目标虚拟机 vCPU 数量、来宾 Windows Build 号与可用硬件 AVC 编码器能力，
    /// 根据来宾版本、显示设备与编码器注册信息推导增强会话（RDP）策略。
    /// </summary>
    /// <remarks>
    /// 跨系统与实机压测及反汇编定位结论（Win10 19041、Win11 26300 x64 与 Win11 28000 ARM64，RTX 2060 / Iris Xe / Adreno X1-85）：
    /// 1. 合并计划包含原生硬件 AVC 编码器 MFT 注册时，优先硬编，来宾在会话中尝试初始化。
    ///    在 Win10 与 Win11 统一启用安全单路硬件编码组合：
    ///    - AVCHardwareEncodePreferred=1、bEnumerateHWBeforeSW=1、AVC444ModePreferred=1，配合 H264Encoding\DisableChroma=1，
    ///      规避 NVENC 单 MFT 复用 2 槽 LTR 双流（Luma+Chroma）触发的紫色宏块与残影，同时保留 AVC444 路径的 GPU D3D11 Shader 色彩转换（CSC），
    ///      避免纯 AVC420 模式下的高开销 CPU 色彩转换瓶颈。
    ///    - 同步写入 HwEnc444PerfThresholdinMilliSec=250 与 NumLowPerfConsecFramesForFallback=30，
    ///      消除 Intel QuickSync 在默认阈值下误触发 Event 170 硬件到软件回退的问题。
    ///    - Win10（Build &lt; 22000）配合 ApplySoftwareHivePlan 的通用 HasAdapterClassCategory 分类去重，消除旧版 MFTEnumEx 重复计数对 FindBestFitEncoder 的干扰。
    ///    - 严格删除 H264Encoding\DisableSoftwareMFTEncode（该键在 rdpcorets!AvcCompressor::InitializeHelper 中优先级高于 AVCHardwareEncodePreferred，
    ///      同时为 1 会覆盖硬件编码导致其失效）。
    /// 2. 合并计划中没有原生硬件 AVC 编码器 MFT 注册时，
    ///    关闭硬编（删除 AVCHardwareEncodePreferred）并清理硬编专属子键（DisableChroma、HwEnc444PerfThresholdinMilliSec、NumLowPerfConsecFramesForFallback），
    ///    以保留完整 4:4:4 软件画质，并在 GuestBuild &gt;= 17763 时写入 DisableSoftwareMFTEncode=1 切换至 rdpcorets.dll 内置 AvcSoftWareEncoder（mode=0）兜底。
    /// 3. ImageQuality=1（无损）在 Win10/Win11、软编/硬编下均不可用，永不自动写入，所有场景统一采用 ImageQuality=2（高画质）。
    /// 4. 刷新率按来宾系统版本分流：Build 26100 及以上写 DisplayRefreshRate（Hz，上限 125 Hz），更早版本回退 DWMFRAMEINTERVAL（ms，下限 8 ms）。
    /// </remarks>
    internal static bool ShouldDisableSoftwareMftEncode(bool preferHardwareAvcEncode, int? guestBuildNumber) =>
        !preferHardwareAvcEncode &&
        guestBuildNumber.HasValue &&
        guestBuildNumber.Value >= SoftwareMftEncoderDefaultMinWindowsBuild;

    internal static EnhancedSessionPolicyRecommendation RecommendEnhancedSessionPolicy(
        EnhancedSessionRecommendationInput input)
    {
        bool useDisplayRefreshRateKey = input.GuestBuildNumber.HasValue &&
                                        input.GuestBuildNumber.Value >= DisplayRefreshRateMinWindowsBuild;

        // 三档策略推导：
        // - Tier 1 (HEVC)：需同时满足可用硬件 AVC MFT、Win11 24H2+ (Build >= 26100)、硬件 HEVC MFT、NVIDIA/AMD 显示 GPU 且无不兼容 HEVC 的其他显示 GPU（如 Intel）。
        // - Tier 2 (AVC)：存在可用原生 64 位硬件 AVC 编码器 MFT，采用安全单路硬编组合（同时作为 Tier 1 降级兜底）。
        // - Tier 3 (Software)：无可用硬件 AVC 编码器 MFT，切回内置 AvcSoftWareEncoder（Build >= 17763）保留完整 4:4:4 画质。
        bool preferHardwareAvcEncode = input.HasHardwareAvcEncoderMft;
        bool hasSupportedHevcDisplayGpu = input.HasNvidiaDisplayGpu || input.HasAmdDisplayGpu;
        bool preferHardwareHevcEncode = preferHardwareAvcEncode &&
                                        input.GuestBuildNumber.HasValue &&
                                        input.GuestBuildNumber.Value >= HevcHardwareEncodeMinWindowsBuild &&
                                        input.HasHardwareHevcEncoderMft &&
                                        hasSupportedHevcDisplayGpu &&
                                        !input.HasUnsupportedHevcDisplayGpu;
        bool disableSoftwareMftEncode = ShouldDisableSoftwareMftEncode(preferHardwareAvcEncode, input.GuestBuildNumber);
        bool disableChromaForHwEncode = preferHardwareAvcEncode;
        int? hwEnc444PerfThresholdMs = preferHardwareAvcEncode ? SafeHwEnc444PerfThresholdMs : null;
        int? numLowPerfConsecFramesForFallback = preferHardwareAvcEncode ? SafeHwEncConsecFramesForFallback : null;
        // 本机 VMBus 带宽充裕，硬编分支统一锁定单遍固定 QP（SetMaxQP = SetMinQP = 22），
        // 关闭微软默认 MaxQP=35/MinQP=18 的公网多遍渐进重编，避免 120 Hz 虚飙 200+ FPS 与额外 NVENC/解码开销。
        int? hardwareEncodeFixedQp = preferHardwareAvcEncode ? HardwareFixedEncodeQp : null;

        int targetRefreshRateHz = ComputeTargetRefreshRateHz(input.HostDisplayRefreshRateHz);

        // Build < 26100 回退 DWMFRAMEINTERVAL（毫秒）：60Hz->16ms(62.5Hz), 75Hz->13ms, 90Hz->11ms, 100Hz->10ms, 120Hz->8ms(125Hz)。
        int legacyFrameIntervalMs = Math.Clamp((int)Math.Floor(1000.0 / targetRefreshRateHz), 8, 16);

        // 统一采用 ImageQuality=2（高画质，Profile 2048），不按 vCPU 核数降画质或限刷新率。
        const int imageQuality = 2;

        string encodeTier = preferHardwareHevcEncode
            ? "Tier1-HEVC"
            : preferHardwareAvcEncode
                ? "Tier2-AVC"
                : "Tier3-Software";
        string refreshDesc = useDisplayRefreshRateKey
            ? $"DisplayRefreshRate={targetRefreshRateHz}Hz"
            : $"DWMFRAMEINTERVAL={legacyFrameIntervalMs}ms (target={targetRefreshRateHz}Hz)";
        string hostHzDesc = input.HostDisplayRefreshRateHz.HasValue ? $"{input.HostDisplayRefreshRateHz.Value}Hz" : "Unknown";
        string vcpuDesc = input.VmProcessorCount.HasValue ? input.VmProcessorCount.Value.ToString(System.Globalization.CultureInfo.InvariantCulture) : "Unknown";
        string buildDesc = input.GuestBuildNumber.HasValue ? input.GuestBuildNumber.Value.ToString(System.Globalization.CultureInfo.InvariantCulture) : "Unknown";
        string encodeDesc = preferHardwareHevcEncode
            ? $"Tier={encodeTier}, HEVC=1, HWEncode=1, FixedQP={HardwareFixedEncodeQp}, DisableChroma=1, HwPerfMs={SafeHwEnc444PerfThresholdMs}, FallbackFrames={SafeHwEncConsecFramesForFallback}, DisableSwMFT=0"
            : preferHardwareAvcEncode
                ? $"Tier={encodeTier}, HEVC=0, HWEncode=1, FixedQP={HardwareFixedEncodeQp}, DisableChroma=1, HwPerfMs={SafeHwEnc444PerfThresholdMs}, FallbackFrames={SafeHwEncConsecFramesForFallback}, DisableSwMFT=0"
                : $"Tier={encodeTier}, HEVC=0, HWEncode=0, DisableSwMFT={(disableSoftwareMftEncode ? 1 : 0)}";
        string summary =
            $"增强会话自适应策略：{refreshDesc}, ImageQuality={imageQuality}, AVC444={(preferHardwareAvcEncode ? 1 : 0)}, {encodeDesc} " +
            $"(HostDisplay={hostHzDesc}, VMvCPU={vcpuDesc}, PrimaryGpu={input.PrimaryDisplayVendor}, HwAvcMft={(input.HasHardwareAvcEncoderMft ? 1 : 0)}, HwHevcMft={(input.HasHardwareHevcEncoderMft ? 1 : 0)}, GuestBuild={buildDesc})";

        return new EnhancedSessionPolicyRecommendation(
            UseDisplayRefreshRateKey: useDisplayRefreshRateKey,
            TargetRefreshRateHz: targetRefreshRateHz,
            LegacyFrameIntervalMs: legacyFrameIntervalMs,
            ImageQuality: imageQuality,
            PreferHardwareAvcEncode: preferHardwareAvcEncode,
            PreferAvc444: preferHardwareAvcEncode,
            EnumerateHardwareBeforeSoftware: true,
            Summary: summary,
            GuestBuildKnown: input.GuestBuildNumber.HasValue,
            DisableSoftwareMftEncode: disableSoftwareMftEncode,
            DisableChromaForHwEncode: disableChromaForHwEncode,
            HwEnc444PerfThresholdMs: hwEnc444PerfThresholdMs,
            NumLowPerfConsecFramesForFallback: numLowPerfConsecFramesForFallback,
            PreferHardwareHevcEncode: preferHardwareHevcEncode,
            EncodeTier: encodeTier,
            HardwareEncodeFixedQp: hardwareEncodeFixedQp);
    }

    private static int ComputeTargetRefreshRateHz(int? hostDisplayRefreshRateHz)
    {
        // 60 Hz 屏或无头宿主回退标准 60 Hz；高刷屏按服务端 8 ms（125 Hz）硬上限匹配最佳刷新率。
        if (!hostDisplayRefreshRateHz.HasValue || hostDisplayRefreshRateHz.Value <= 65)
            return StandardRefreshRateHz;

        int hostHz = hostDisplayRefreshRateHz.Value;
        if (hostHz <= MaxSweetSpotRefreshRateHz)
            return hostHz;

        // 高于 125 Hz 的高刷屏（144/165/180/200/240/360/480 Hz）：优先匹配 [90, 125] 内的最大整数分频，消除拍频抖动。
        for (int divisor = 2; divisor <= 8; divisor++)
        {
            if (hostHz % divisor != 0)
                continue;
            int candidate = hostHz / divisor;
            if (candidate is >= 90 and <= MaxSweetSpotRefreshRateHz)
                return candidate;
        }

        return HighRefreshSweetSpotHz;
    }

    /// <summary>
    /// 从已挂载的离线 SOFTWARE Hive 读取来宾 Windows Build 号（如 19041 / 22631 / 26100 / 26300 / 28000）。
    /// </summary>
    internal static int? TryReadGuestWindowsBuildNumber(RegistryKey mountedSoftwareRoot, string mountKeyName)
    {
        using var cvKey = SafeOfflineRegistry.OpenVerifiedSubKey(
            mountedSoftwareRoot,
            mountKeyName,
            WindowsCurrentVersionSubKey,
            writable: false);
        if (cvKey == null)
            return null;

        foreach (string valueName in new[] { "CurrentBuildNumber", "CurrentBuild" })
        {
            object? raw = cvKey.GetValue(valueName, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
            if (raw is int intBuild && intBuild > 0)
                return intBuild;
            if (raw is string strBuild &&
                int.TryParse(strBuild.Trim(), System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out int parsed) &&
                parsed > 0)
            {
                return parsed;
            }
        }

        return null;
    }

    /// <summary>
    /// 按设备自适应推荐结果为部署了显示 GPU 的 Windows 来宾强制写入增强会话（RDP）软件策略，
    /// 严格维护硬编专属参数与软编内置 AvcSoftWareEncoder（DisableSoftwareMFTEncode=1）的互斥边界，
    /// 并显式清理反向切换时的残留旧键。
    /// </summary>
    internal static void ApplyEnhancedSessionSoftwarePolicies(
        RegistryKey mountedSoftwareRoot,
        string mountKeyName,
        EnhancedSessionPolicyRecommendation recommendation)
    {
        using var tsPolicyKey = SafeOfflineRegistry.CreateVerifiedSubKey(
            mountedSoftwareRoot,
            mountKeyName,
            TerminalServicesPolicySubKey);

        SetOrDeleteDwordPolicy(
            tsPolicyKey,
            "bEnumerateHWBeforeSW",
            recommendation.EnumerateHardwareBeforeSoftware ? 1 : null);
        SetOrDeleteDwordPolicy(
            tsPolicyKey,
            "AVC444ModePreferred",
            recommendation.PreferAvc444 ? 1 : null);
        SetOrDeleteDwordPolicy(
            tsPolicyKey,
            "ImageQuality",
            recommendation.ImageQuality);
        SetOrDeleteDwordPolicy(
            tsPolicyKey,
            "AVCHardwareEncodePreferred",
            recommendation.PreferHardwareAvcEncode ? 1 : null);
        SetOrDeleteDwordPolicy(
            tsPolicyKey,
            "HEVCModePreferred",
            recommendation.PreferHardwareHevcEncode ? 1 : null);

        if (recommendation.PreferHardwareHevcEncode)
        {
            using var hevcKey = SafeOfflineRegistry.CreateVerifiedSubKey(
                mountedSoftwareRoot,
                mountKeyName,
                TerminalServicesHevcEncodingSubKey);
            SetOrDeleteDwordPolicy(hevcKey, "EnableHevcHWEncode", 1);
            SetOrDeleteDwordPolicy(hevcKey, "SetMaxQP", recommendation.HardwareEncodeFixedQp);
            SetOrDeleteDwordPolicy(hevcKey, "SetMinQP", recommendation.HardwareEncodeFixedQp);
        }
        else
        {
            using var hevcKey = SafeOfflineRegistry.OpenVerifiedSubKey(
                mountedSoftwareRoot,
                mountKeyName,
                TerminalServicesHevcEncodingSubKey,
                writable: true);
            if (hevcKey != null)
            {
                hevcKey.DeleteValue("EnableHevcHWEncode", throwOnMissingValue: false);
                hevcKey.DeleteValue("SetMaxQP", throwOnMissingValue: false);
                hevcKey.DeleteValue("SetMinQP", throwOnMissingValue: false);
            }
        }

        // 严格互斥边界：
        // - 开启硬编时：写入 DisableChroma / HwEnc444PerfThresholdinMilliSec / NumLowPerfConsecFramesForFallback 及固定单遍 SetMaxQP / SetMinQP，
        //   并始终显式删除 DisableSoftwareMFTEncode（后者在 rdpcorets!AvcCompressor::InitializeHelper 中优先级更高，会覆盖硬编）。
        // - 软编兜底时：显式清理上述硬编专属子键以保留完整 4:4:4 清晰度与动态 QP 保护，仅当策略要求启用内置 AvcSoftWareEncoder 时写入 DisableSoftwareMFTEncode=1。
        bool preferHardware = recommendation.PreferHardwareAvcEncode;
        int? disableSoftwareMftValue = !preferHardware && recommendation.DisableSoftwareMftEncode ? 1 : null;
        int? disableChromaValue = preferHardware && recommendation.DisableChromaForHwEncode ? 1 : null;
        int? perfThresholdValue = preferHardware ? recommendation.HwEnc444PerfThresholdMs : null;
        int? fallbackFramesValue = preferHardware ? recommendation.NumLowPerfConsecFramesForFallback : null;
        int? fixedQpValue = preferHardware ? recommendation.HardwareEncodeFixedQp : null;

        bool needH264SubKey =
            disableSoftwareMftValue.HasValue ||
            disableChromaValue.HasValue ||
            perfThresholdValue.HasValue ||
            fallbackFramesValue.HasValue ||
            fixedQpValue.HasValue;

        if (needH264SubKey)
        {
            using var h264Key = SafeOfflineRegistry.CreateVerifiedSubKey(
                mountedSoftwareRoot,
                mountKeyName,
                TerminalServicesH264EncodingSubKey);
            SetOrDeleteDwordPolicy(h264Key, "DisableSoftwareMFTEncode", disableSoftwareMftValue);
            SetOrDeleteDwordPolicy(h264Key, "DisableChroma", disableChromaValue);
            SetOrDeleteDwordPolicy(h264Key, "HwEnc444PerfThresholdinMilliSec", perfThresholdValue);
            SetOrDeleteDwordPolicy(h264Key, "NumLowPerfConsecFramesForFallback", fallbackFramesValue);
            SetOrDeleteDwordPolicy(h264Key, "SetMaxQP", fixedQpValue);
            SetOrDeleteDwordPolicy(h264Key, "SetMinQP", fixedQpValue);
        }
        else
        {
            using var h264Key = SafeOfflineRegistry.OpenVerifiedSubKey(
                mountedSoftwareRoot,
                mountKeyName,
                TerminalServicesH264EncodingSubKey,
                writable: true);
            if (h264Key != null)
            {
                h264Key.DeleteValue("DisableSoftwareMFTEncode", throwOnMissingValue: false);
                h264Key.DeleteValue("DisableChroma", throwOnMissingValue: false);
                h264Key.DeleteValue("HwEnc444PerfThresholdinMilliSec", throwOnMissingValue: false);
                h264Key.DeleteValue("NumLowPerfConsecFramesForFallback", throwOnMissingValue: false);
                h264Key.DeleteValue("SetMaxQP", throwOnMissingValue: false);
                h264Key.DeleteValue("SetMinQP", throwOnMissingValue: false);
            }
        }
    }

    /// <summary>
    /// 按设备自适应推荐结果为部署了显示 GPU 的 Windows 来宾强制写入刷新率策略以解除默认 32 Hz 上限，
    /// 并清理另一版本分支的冲突旧键（Win11 保留 DisplayRefreshRate 并删除 DWMFRAMEINTERVAL，旧系统反之）。
    /// </summary>
    internal static void ApplyEnhancedSessionSystemPolicies(
        RegistryKey mountedSystemRoot,
        string mountKeyName,
        EnhancedSessionPolicyRecommendation recommendation)
    {
        IReadOnlyCollection<string> controlSets = GetExistingOfflineControlSetNames(mountedSystemRoot, mountKeyName);
        bool highRefresh = recommendation.TargetRefreshRateHz > StandardRefreshRateHz;
        foreach (string cs in controlSets)
        {
            using var winStationsKey = SafeOfflineRegistry.CreateVerifiedSubKey(
                mountedSystemRoot,
                mountKeyName,
                $@"{cs}\Control\Terminal Server\WinStations");

            ApplyRefreshPolicy(winStationsKey, recommendation);
            SetOrDeleteDwordPolicy(winStationsKey, "ThrottlingDisabled", highRefresh ? 1 : null);

            string kernelPath = $@"{cs}\Control\Session Manager\kernel";
            if (highRefresh)
            {
                using var kernelKey = SafeOfflineRegistry.CreateVerifiedSubKey(
                    mountedSystemRoot,
                    mountKeyName,
                    kernelPath);
                SetOrDeleteDwordPolicy(kernelKey, "GlobalTimerResolutionRequests", 1);
            }
            else
            {
                using var kernelKey = SafeOfflineRegistry.OpenVerifiedSubKey(
                    mountedSystemRoot,
                    mountKeyName,
                    kernelPath,
                    writable: true);
                kernelKey?.DeleteValue("GlobalTimerResolutionRequests", throwOnMissingValue: false);
            }

            string terminalServerPath = $@"{cs}\Control\Terminal Server";
            if (recommendation.PreferHardwareHevcEncode)
            {
                using var terminalServerKey = SafeOfflineRegistry.CreateVerifiedSubKey(
                    mountedSystemRoot,
                    mountKeyName,
                    terminalServerPath);
                SetOrDeleteDwordPolicy(terminalServerKey, "AllowReverseConnectGraphicsCaps", 1);
            }
            else
            {
                using var terminalServerKey = SafeOfflineRegistry.OpenVerifiedSubKey(
                    mountedSystemRoot,
                    mountKeyName,
                    terminalServerPath,
                    writable: true);
                terminalServerKey?.DeleteValue("AllowReverseConnectGraphicsCaps", throwOnMissingValue: false);
            }
        }
    }

    private static void SetOrDeleteDwordPolicy(RegistryKey targetKey, string valueName, int? desiredValue)
    {
        if (desiredValue.HasValue)
            targetKey.SetValue(valueName, desiredValue.Value, RegistryValueKind.DWord);
        else
            targetKey.DeleteValue(valueName, throwOnMissingValue: false);
    }

    private static void ApplyRefreshPolicy(
        RegistryKey winStationsKey,
        EnhancedSessionPolicyRecommendation recommendation)
    {
        // 若单次同步因 SOFTWARE Hive 挂载失败导致来宾 Build 未知，但来宾已存在 DisplayRefreshRate，
        // 保持 Win11 键名不误降级为 DWMFRAMEINTERVAL。
        bool existingDisplayRefresh =
            winStationsKey.GetValue("DisplayRefreshRate", null, RegistryValueOptions.DoNotExpandEnvironmentNames) != null &&
            winStationsKey.GetValueKind("DisplayRefreshRate") == RegistryValueKind.DWord;

        bool useDisplayRefreshRateKey = recommendation.GuestBuildKnown
            ? recommendation.UseDisplayRefreshRateKey
            : existingDisplayRefresh || recommendation.UseDisplayRefreshRateKey;

        if (useDisplayRefreshRateKey)
        {
            winStationsKey.DeleteValue("DWMFRAMEINTERVAL", throwOnMissingValue: false);
            winStationsKey.SetValue("DisplayRefreshRate", recommendation.TargetRefreshRateHz, RegistryValueKind.DWord);
        }
        else
        {
            winStationsKey.DeleteValue("DisplayRefreshRate", throwOnMissingValue: false);
            winStationsKey.SetValue("DWMFRAMEINTERVAL", recommendation.LegacyFrameIntervalMs, RegistryValueKind.DWord);
        }
    }
}
