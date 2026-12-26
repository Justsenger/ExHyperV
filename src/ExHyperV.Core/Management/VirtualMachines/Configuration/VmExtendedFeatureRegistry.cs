using System;
using System.Collections.Frozen;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using ExHyperV.Models;
using ExHyperV.Tools;

namespace ExHyperV.Services;

/// <summary>扩展能力的底层实现通道。</summary>
internal enum VmFeatureChannel
{
    /// <summary>标准 root\virtualization\v2 WMI 属性或方法。</summary>
    Wmi = 0,
    /// <summary>关机状态下通过原厂 VmDataStore.dll 对 .vmcx 执行局部键值事务补丁。</summary>
    VmcxOffline = 1,
    /// <summary>运行状态下通过宿主机可选内核扩展驱动调用 winhvr.sys 接口。</summary>
    KernelRuntime = 2
}

/// <summary>实验取证与工程接线的四态准入阶段。</summary>
internal enum VmFeatureVerificationStage
{
    /// <summary>已证伪死代码、未接线遗留字段或有破坏性副作用的旧开关，永久拒绝。</summary>
    DeadOrRejected = 0,
    /// <summary>OpenHCL VTL2、TDX 机密计算或 Azure L1VH 云端专用，常规 VTL0 路线暂缓。</summary>
    CloudVtl2Deferred = 1,
    /// <summary>原生 VTL0 候选字段，尚未完成跨代静态边界核查与测试矩阵实机双验，生产默认不放行。</summary>
    CandidateUnverified = 2,
    /// <summary>已完成跨代静态边界取证与测试矩阵实机地面真实验证，允许正式接线放行。</summary>
    VerifiedReady = 3
}

/// <summary>虚拟机代数约束。</summary>
internal enum VmGenerationRequirement
{
    Any = 0,
    Generation1Only = 1,
    Generation2Only = 2
}

/// <summary>扩展字段归属的 9 大业务子系统（对齐 Management/VirtualMachines 目录）。</summary>
internal enum VmExtensionSubsystem
{
    BootAndFirmware = 0,
    Processor = 1,
    Memory = 2,
    Storage = 3,
    Network = 4,
    DisplayAndConsole = 5,
    Serial = 6,
    PcieGpuAndIommu = 7,
    SecurityMetadataAndLifecycle = 8
}

/// <summary>宿主机可选内核辅助驱动就绪状态探测接口（未安装驱动时主程序保持 100% 纯用户态正常运行）。</summary>
internal interface IHostKernelExtensionProbe
{
    bool IsCpuidInterceptDriverAvailable();
}

internal sealed class DefaultHostKernelExtensionProbe : IHostKernelExtensionProbe
{
    internal static readonly DefaultHostKernelExtensionProbe Instance = new();
    internal const string DefaultSymbolicLinkPath = @"\\.\Global\ExHyperVCpuid";

    public bool IsCpuidInterceptDriverAvailable()
    {
        try
        {
            return File.Exists(DefaultSymbolicLinkPath);
        }
        catch
        {
            return false;
        }
    }
}

/// <summary>扩展特性准入评估的上下文快照。</summary>
internal readonly record struct VmExtendedEvaluationContext(
    VmState State,
    string? VmVersion,
    int Generation,
    VmProcessorService.HostCapabilities HostCapabilities,
    byte? MemoryBackingType = null,
    int? HostBuildOverride = null,
    bool AllowUnverifiedCandidates = false);

/// <summary>单条扩展能力的元数据、底层路径与准入条件描述符。</summary>
internal sealed record VmExtendedFeatureDescriptor(
    string Id,
    VmExtensionSubsystem Subsystem,
    VmFeatureChannel Channel,
    VmFeatureVerificationStage Stage,
    string TargetPathOrProperty,
    int MinHostBuild = 0,
    string? MinVmVersion = null,
    VmGenerationRequirement Generation = VmGenerationRequirement.Any,
    VmFeatureDiagnostics.PlatformRequirement Platform = VmFeatureDiagnostics.PlatformRequirement.None,
    bool RequiresPoweredOff = true,
    bool RequiresRunning = false,
    bool RequiresVirtualBackedMemory = false);

/// <summary>
/// 跨子系统扩展特性准入注册表。
/// 将「静态反编译 + 测试矩阵实机验证」准入状态与宿主 Build、配置版本、代数、虚拟后备内存及可选内核驱动探测统一收口。
/// </summary>
internal static class VmExtendedFeatureRegistry
{
    private static readonly FrozenDictionary<string, VmExtendedFeatureDescriptor> BuiltInDescriptors = new VmExtendedFeatureDescriptor[]
    {
        // === 已通过静态反编译 + 测试矩阵实机验证（VerifiedReady） ===
        new(
            Id: "KernelRuntime.Processor.CpuidInterceptOverride",
            Subsystem: VmExtensionSubsystem.Processor,
            Channel: VmFeatureChannel.KernelRuntime,
            Stage: VmFeatureVerificationStage.VerifiedReady,
            TargetPathOrProperty: "winhvr.sys!WinHvRegisterInterceptResult",
            MinHostBuild: 19041,
            MinVmVersion: "8.0",
            Generation: VmGenerationRequirement.Any,
            Platform: VmFeatureDiagnostics.PlatformRequirement.RequiresX64,
            RequiresPoweredOff: false,
            RequiresRunning: true),

        // === 代表性 P0 VmcxOffline 候选桩（CandidateUnverified，待逐项双验后翻转为 VerifiedReady） ===
        new(
            Id: "Vmcx.Memory.hosting_process_name_suffix",
            Subsystem: VmExtensionSubsystem.Memory,
            Channel: VmFeatureChannel.VmcxOffline,
            Stage: VmFeatureVerificationStage.CandidateUnverified,
            TargetPathOrProperty: "/configuration/settings/memory/hosting_process_name_suffix",
            MinHostBuild: 22000,
            MinVmVersion: "10.0",
            RequiresPoweredOff: true,
            RequiresVirtualBackedMemory: true),
        new(
            Id: "Vmcx.Memory.deferred_commit",
            Subsystem: VmExtensionSubsystem.Memory,
            Channel: VmFeatureChannel.VmcxOffline,
            Stage: VmFeatureVerificationStage.CandidateUnverified,
            TargetPathOrProperty: "/configuration/settings/memory/deferred_commit",
            MinHostBuild: 19041,
            MinVmVersion: "9.0",
            RequiresPoweredOff: true,
            RequiresVirtualBackedMemory: true),
        new(
            Id: "Vmcx.Memory.pin_backing_pages",
            Subsystem: VmExtensionSubsystem.Memory,
            Channel: VmFeatureChannel.VmcxOffline,
            Stage: VmFeatureVerificationStage.CandidateUnverified,
            TargetPathOrProperty: "/configuration/settings/memory/pin_backing_pages",
            MinHostBuild: 19041,
            MinVmVersion: "9.0",
            RequiresPoweredOff: true,
            RequiresVirtualBackedMemory: true),
        new(
            Id: "Vmcx.UefiSystemInformation.Manufacturer",
            Subsystem: VmExtensionSubsystem.BootAndFirmware,
            Channel: VmFeatureChannel.VmcxOffline,
            Stage: VmFeatureVerificationStage.CandidateUnverified,
            TargetPathOrProperty: "@vdev:name=Microsoft:Hyper-V:Bios Loader/SystemInformation/Manufacturer",
            MinHostBuild: 20348,
            MinVmVersion: "10.0",
            Generation: VmGenerationRequirement.Generation2Only,
            RequiresPoweredOff: true),
        new(
            Id: "Vmcx.LinuxKernelDirect.KernelFilePath",
            Subsystem: VmExtensionSubsystem.BootAndFirmware,
            Channel: VmFeatureChannel.VmcxOffline,
            Stage: VmFeatureVerificationStage.CandidateUnverified,
            TargetPathOrProperty: "@vdev:name=Microsoft:Hyper-V:Bios Loader/LinuxKernelDirect/KernelFilePath",
            MinHostBuild: 19041,
            MinVmVersion: "8.0",
            Generation: VmGenerationRequirement.Generation2Only,
            RequiresPoweredOff: true),
        new(
            Id: "Vmcx.SyntheticVideo.SecondaryDevice",
            Subsystem: VmExtensionSubsystem.DisplayAndConsole,
            Channel: VmFeatureChannel.VmcxOffline,
            Stage: VmFeatureVerificationStage.CandidateUnverified,
            TargetPathOrProperty: "@vdev:name=Microsoft:Hyper-V:Synthetic Video/SecondaryDevice",
            MinHostBuild: 19041,
            MinVmVersion: "9.0",
            RequiresPoweredOff: true),
        new(
            Id: "Vmcx.Port.ForceEnable",
            Subsystem: VmExtensionSubsystem.Serial,
            Channel: VmFeatureChannel.VmcxOffline,
            Stage: VmFeatureVerificationStage.CandidateUnverified,
            TargetPathOrProperty: "@vdev:name=Microsoft:Hyper-V:Serial Controller/Port0/ForceEnable",
            MinHostBuild: 19041,
            MinVmVersion: "9.0",
            RequiresPoweredOff: true),

        // === 代表性 P0 Wmi 候选桩（CandidateUnverified） ===
        new(
            Id: "Wmi.KvpExchangeComponentSettingData.DisableHostKVPItems",
            Subsystem: VmExtensionSubsystem.SecurityMetadataAndLifecycle,
            Channel: VmFeatureChannel.Wmi,
            Stage: VmFeatureVerificationStage.CandidateUnverified,
            TargetPathOrProperty: "Msvm_KvpExchangeComponentSettingData.DisableHostKVPItems",
            MinHostBuild: 15063,
            RequiresPoweredOff: false),
        new(
            Id: "Wmi.StorageAllocationSettingData.IgnoreFlushes",
            Subsystem: VmExtensionSubsystem.Storage,
            Channel: VmFeatureChannel.Wmi,
            Stage: VmFeatureVerificationStage.CandidateUnverified,
            TargetPathOrProperty: "Msvm_StorageAllocationSettingData.IgnoreFlushes",
            MinHostBuild: 10240,
            RequiresPoweredOff: true),

        // === 已证伪死字段与有害旧开关黑名单锚点（DeadOrRejected，永久拦截） ===
        new(
            Id: "Wmi.ProcessorSettingData.HideHypervisorPresent",
            Subsystem: VmExtensionSubsystem.Processor,
            Channel: VmFeatureChannel.Wmi,
            Stage: VmFeatureVerificationStage.DeadOrRejected,
            TargetPathOrProperty: "Msvm_ProcessorSettingData.HideHypervisorPresent",
            MinHostBuild: 14393,
            MinVmVersion: "8.0"),
        new(
            Id: "Vmcx.Memory.consolidation_enabled",
            Subsystem: VmExtensionSubsystem.Memory,
            Channel: VmFeatureChannel.VmcxOffline,
            Stage: VmFeatureVerificationStage.DeadOrRejected,
            TargetPathOrProperty: "/configuration/settings/memory/consolidation_enabled",
            MinHostBuild: 19041)
    }.ToFrozenDictionary(d => d.Id, StringComparer.OrdinalIgnoreCase);

    internal static IReadOnlyCollection<VmExtendedFeatureDescriptor> All => BuiltInDescriptors.Values;

    internal static VmExtendedFeatureDescriptor? Find(string id)
        => string.IsNullOrWhiteSpace(id) ? null : BuiltInDescriptors.GetValueOrDefault(id);

    internal static VmModificationCondition Evaluate(
        string featureId,
        in VmExtendedEvaluationContext context,
        IHostKernelExtensionProbe? kernelProbe = null)
    {
        var descriptor = Find(featureId);
        if (descriptor is null)
            return VmModificationCondition.Denied("Unknown extended VM feature.", ApiErrorKind.Unsupported, ConditionReasonCode.UnknownSetting);
        return Evaluate(descriptor, in context, kernelProbe);
    }

    internal static VmModificationCondition Evaluate(
        VmExtendedFeatureDescriptor descriptor,
        in VmExtendedEvaluationContext context,
        IHostKernelExtensionProbe? kernelProbe = null)
    {
        ArgumentNullException.ThrowIfNull(descriptor);

        // 1. 准入阶段门禁：已淘汰死代码与云端 VTL2 暂缓项一律拒绝；未完成双门禁验证的候选默认不放行。
        if (descriptor.Stage == VmFeatureVerificationStage.DeadOrRejected)
            return VmModificationCondition.Denied("Feature has been rejected due to dead code or destructive side effects.", ApiErrorKind.Unsupported);
        if (descriptor.Stage == VmFeatureVerificationStage.CloudVtl2Deferred)
            return VmModificationCondition.Denied("Feature targets OpenHCL VTL2 or confidential cloud partitions only.", ApiErrorKind.Unsupported);
        if (descriptor.Stage == VmFeatureVerificationStage.CandidateUnverified && !context.AllowUnverifiedCandidates)
            return VmModificationCondition.Denied("Feature is pending cross-build static and live test-matrix verification.", ApiErrorKind.Unsupported);

        // 2. 宿主机架构与处理器厂商门禁。
        var platformCondition = VmFeatureDiagnostics.EvaluatePlatformRequirement(descriptor.Platform, context.HostCapabilities);
        if (!platformCondition.CanModify)
            return platformCondition;

        // 3. 宿主机 Windows Build 下限门禁。
        int hostBuild = context.HostBuildOverride ?? VmFeatureDiagnostics.GetCurrentHostBuild();
        if (hostBuild > 0 && descriptor.MinHostBuild > 0 && hostBuild < descriptor.MinHostBuild)
        {
            return VmModificationCondition.HostOsVersionTooLow(
                descriptor.MinHostBuild,
                VmFeatureDiagnostics.FormatHostBuildOsName(descriptor.MinHostBuild));
        }

        // 4. 虚拟机代数门禁（Gen 1 vs Gen 2）。
        if (descriptor.Generation == VmGenerationRequirement.Generation2Only && context.Generation == 1)
            return VmModificationCondition.RequiresGeneration2();
        if (descriptor.Generation == VmGenerationRequirement.Generation1Only && context.Generation == 2)
            return VmModificationCondition.RequiresGeneration1();

        // 5. 虚拟机配置版本（VmVersion）下限门禁。
        if (!string.IsNullOrWhiteSpace(descriptor.MinVmVersion)
            && VmFeatureDiagnostics.TryParseVmVersion(context.VmVersion, out var currentVer)
            && VmFeatureDiagnostics.TryParseVmVersion(descriptor.MinVmVersion, out var requiredVer)
            && currentVer < requiredVer)
        {
            return VmModificationCondition.VmConfigVersionTooLow(descriptor.MinVmVersion, context.VmVersion!.Trim());
        }

        // 6. 虚拟后备内存底盘前置门禁（WMI BackingType: 0=物理映射, 1=虚拟映射, 2=混合映射）。
        if (descriptor.RequiresVirtualBackedMemory && context.MemoryBackingType == 0)
        {
            return VmModificationCondition.Denied(
                "Requires virtual-backed memory mode before enabling this memory option.",
                ApiErrorKind.InvalidState);
        }

        // 7. 可选内核扩展组件门禁（未安装可选驱动时优雅提示，不报错崩溃）。
        if (descriptor.Channel == VmFeatureChannel.KernelRuntime)
        {
            var probe = kernelProbe ?? DefaultHostKernelExtensionProbe.Instance;
            if (!probe.IsCpuidInterceptDriverAvailable())
            {
                return VmModificationCondition.Denied(
                    "Optional host kernel extension driver is not installed or loaded.",
                    ApiErrorKind.Unsupported);
            }
        }

        // 8. 虚拟机运行电源状态门禁。
        if (descriptor.RequiresPoweredOff && context.State != VmState.PoweredOff)
            return VmModificationCondition.PoweredOff(context.State);
        if (descriptor.RequiresRunning && context.State != VmState.Running)
            return VmModificationCondition.Denied("Virtual machine must be running to apply this runtime intercept.", ApiErrorKind.InvalidState);

        return VmModificationCondition.Allowed;
    }
}
