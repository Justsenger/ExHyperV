using ExHyperV.Services;
using ExHyperV.Tools;

namespace ExHyperV.Models;

/// <summary>工作区单个设置项在当前虚拟机上下文下的修改条件快照。</summary>
/// <param name="Available">当前宿主与虚拟机配置是否提供且成功读取了该设置项。</param>
/// <param name="CanModify">是否允许在当前状态下修改该设置项。</param>
/// <param name="ReasonCode">语言无关的前置条件原因码，允许修改时为 None。</param>
/// <param name="ReasonArgs">配合 ReasonCode 使用的可选格式化参数。</param>
/// <param name="Reason">按当前界面语言清洗后的不可修改原因，允许修改时为 null。</param>
/// <param name="RequiredState">修改前需要达到的电源状态，无电源状态要求时为 null。</param>
/// <param name="IsHardUnsupported">是否属于属性缺失、硬件架构、代数或版本限制导致的硬不支持。</param>
public sealed record VmFieldConditionSnapshot(
    bool Available,
    bool CanModify,
    ConditionReasonCode ReasonCode,
    IReadOnlyList<string> ReasonArgs,
    string? Reason,
    VmState? RequiredState,
    bool IsHardUnsupported)
{
    internal static VmFieldConditionSnapshot FromCondition(VmModificationCondition condition, bool available = true)
    {
        ArgumentNullException.ThrowIfNull(condition);
        var effective = !available && condition.CanModify
            ? VmModificationCondition.Unsupported()
            : condition;
        bool canModify = available && effective.CanModify;
        if (!canModify && effective.CanModify)
            effective = VmModificationCondition.Unsupported();

        bool isHardUnsupported = !canModify && (
            !available
            || effective.ReasonCode is ConditionReasonCode.HostSettingMissing
                or ConditionReasonCode.HostOsVersionTooLow
                or ConditionReasonCode.VmConfigVersionTooLow
                or ConditionReasonCode.UnsupportedVmVersion
                or ConditionReasonCode.RequiresGeneration2
                or ConditionReasonCode.RequiresGeneration1
                or ConditionReasonCode.RequiresX64
                or ConditionReasonCode.RequiresArm64
                or ConditionReasonCode.RequiresIntel
                or ConditionReasonCode.RequiresAmd
                or ConditionReasonCode.RequiresHardwareIsolation
                or ConditionReasonCode.NestedVirtualizationUnsupportedOnArm64
                or ConditionReasonCode.UnsupportedBackingTypeHybrid
                or ConditionReasonCode.UnsupportedTrackingPerNuma
                or ConditionReasonCode.UnknownSetting
            || effective.ErrorKind == ApiErrorKind.Unsupported);

        return new VmFieldConditionSnapshot(
            Available: available,
            CanModify: canModify,
            ReasonCode: canModify ? ConditionReasonCode.None : effective.ReasonCode,
            ReasonArgs: canModify ? Array.Empty<string>() : effective.ReasonArgs,
            Reason: canModify ? null : CoreErrorPresenter.ResolveConditionReason(effective),
            RequiredState: canModify ? null : effective.RequiredState,
            IsHardUnsupported: isHardUnsupported);
    }
}

/// <summary>单台虚拟机工作区页面级修改条件快照与确定性修订摘要。</summary>
/// <param name="VmId">目标虚拟机的稳定 GUID。</param>
/// <param name="State">本次评估使用的规范化虚拟机电源状态。</param>
/// <param name="Generation">虚拟机代数，常见值为 1 或 2，未识别时为 0。</param>
/// <param name="ConfigurationVersion">虚拟机配置版本文本，例如 12.0，未知时为空字符串。</param>
/// <param name="VmRevision">基于虚拟机状态、宿主能力与关键配置计算的 16 位小写十六进制 SHA-256 内容摘要。</param>
/// <param name="Fields">按规范化条件键索引的字段级修改条件字典。</param>
public sealed record VmWorkspaceConditionsSnapshot(
    Guid VmId,
    VmState State,
    int Generation,
    string ConfigurationVersion,
    string VmRevision,
    IReadOnlyDictionary<string, VmFieldConditionSnapshot> Fields);

/// <summary>用于离线或实时评估虚拟机工作区修改条件快照的输入上下文。</summary>
/// <remarks>提供无参构造函数与可写属性以便通过 Server 与 MCP 网关直接进行 JSON 序列化。未提供的可选能力默认按安全关闭策略处理。</remarks>
public sealed class VmWorkspaceConditionInput
{
    /// <summary>创建默认的工作区条件评估输入上下文。</summary>
    public VmWorkspaceConditionInput() { }

    /// <summary>目标虚拟机的稳定 GUID。</summary>
    public Guid VmId { get; set; }

    /// <summary>当前虚拟机电源状态，默认为 Unknown。</summary>
    public VmState State { get; set; } = VmState.Unknown;

    /// <summary>虚拟机代数，默认为 2。</summary>
    public int Generation { get; set; } = 2;

    /// <summary>虚拟机配置版本文本，例如 12.0，未知时为 null。</summary>
    public string? ConfigurationVersion { get; set; }

    /// <summary>宿主是否为 Intel 处理器平台，为 null 时按本机原生架构与厂商同步推断。</summary>
    public bool? IsIntelHost { get; set; }

    /// <summary>宿主是否为 ARM64 处理器平台，为 null 时按本机原生架构推断。</summary>
    public bool? IsArm64Host { get; set; }

    /// <summary>宿主是否支持 SNP 或 TDX 硬件隔离，为 null 时默认按不支持处理。</summary>
    public bool? HardwareIsolationSupported { get; set; }

    /// <summary>来宾休眠开关属性是否可用。</summary>
    public bool HibernationAvailable { get; set; }

    /// <summary>来宾重启时关机开关属性是否可用。</summary>
    public bool TurnOffOnGuestRestartAvailable { get; set; }

    /// <summary>虚拟电池设备模板与开关是否可用。</summary>
    public bool BatteryAvailable { get; set; }

    /// <summary>基本控制台开关状态是否已成功读取且可用。</summary>
    public bool ConsoleAvailable { get; set; }

    /// <summary>基本控制台合成显示控制器当前是否已启用，未读取或未知时为 null。</summary>
    public bool? ConsoleEnabled { get; set; }

    /// <summary>控制台断开时锁定开关属性是否可用。</summary>
    public bool LockOnDisconnectAvailable { get; set; }

    /// <summary>虚拟显示分辨率设置属性是否可用。</summary>
    public bool ResolutionAvailable { get; set; }

    /// <summary>当前读取到的分辨率策略是否为已知编码（2、3 或 4）。</summary>
    public bool ResolutionKnown { get; set; }

    /// <summary>增强会话剪贴板共享偏好是否可用。</summary>
    public bool EnhancedClipboardAvailable { get; set; }

    /// <summary>增强会话声音输出偏好是否可用。</summary>
    public bool EnhancedAudioOutputAvailable { get; set; }

    /// <summary>增强会话麦克风输入偏好是否可用。</summary>
    public bool EnhancedAudioInputAvailable { get; set; }

    /// <summary>PCIe 启动开关属性是否可用。</summary>
    public bool BootPciExpressAvailable { get; set; }

    /// <summary>完整 SCSI 命令集开关属性是否可用。</summary>
    public bool FullScsiAvailable { get; set; }

    /// <summary>完整 SCSI 命令集当前是否已启用。</summary>
    public bool FullScsiEnabled { get; set; }

    /// <summary>启动 Num Lock 开关属性是否可用。</summary>
    public bool NumLockAvailable { get; set; }

    /// <summary>虚拟机安全设置是否已成功读取且可用。</summary>
    public bool SecurityAvailable { get; set; }

    /// <summary>已读取的安全配置视图，包含安全启动、模板、TPM、加密与屏蔽标记。</summary>
    public VmSecurityService.VmSecurityInfo? Security { get; set; }

    /// <summary>屏蔽保护请求标记，未单独提供时回退到 Security.Shielded。</summary>
    public bool? Shielded { get; set; }

    /// <summary>禁用 VBS 策略标记，未读取或未知时为 null。</summary>
    public bool? VbsOptOut { get; set; }

    /// <summary>虚拟 TPM 启用标记，未单独提供时回退到 Security.TpmEnabled。</summary>
    public bool? TpmEnabled { get; set; }

    /// <summary>宿主是否提供可识别的物理 TPM 绑定策略属性。</summary>
    public bool? BindToHostTpmAvailable { get; set; }

    /// <summary>宿主是否提供可识别的禁用 VBS 策略属性。</summary>
    public bool? VbsOptOutAvailable { get; set; }

    /// <summary>宿主是否提供可识别的迁移限制策略属性（0 或 1）。</summary>
    public bool? MigratableAvailable { get; set; }

    /// <summary>检查点总开关属性是否可用。</summary>
    public bool CheckpointsEnabledAvailable { get; set; }

    /// <summary>检查点操作是否可用，默认 true。</summary>
    public bool CheckpointsAvailable { get; set; } = true;

    /// <summary>虚拟机标识与分组操作是否可用，默认 true。</summary>
    public bool IdentityAvailable { get; set; } = true;

    /// <summary>虚拟机自定义元数据操作是否可用，默认 true。</summary>
    public bool MetadataAvailable { get; set; } = true;

    /// <summary>处理器亲和性偏好配置是否可用，默认 true。</summary>
    public bool AffinityAvailable { get; set; } = true;

    /// <summary>存储介质配置是否可用，默认 true。</summary>
    public bool StorageAvailable { get; set; } = true;

    /// <summary>串行端口配置是否可用，默认 true。</summary>
    public bool SerialAvailable { get; set; } = true;

    /// <summary>网络适配器配置是否可用，默认 true。</summary>
    public bool NetworkAvailable { get; set; } = true;

    /// <summary>当前评估的网络适配器是否为旧版仿真网卡。</summary>
    public bool NetworkAdapterIsLegacy { get; set; }

    /// <summary>PCIe 模拟开关系统属性是否可用。</summary>
    public bool PcieEmulationAvailable { get; set; }

    /// <summary>PCIe 模拟当前是否已启用，已启用时不可再关闭。</summary>
    public bool PcieEmulationEnabled { get; set; }

    /// <summary>PCIe 拓扑系统属性是否可用。</summary>
    public bool PcieTopologyAvailable { get; set; }

    /// <summary>已分配 PCIe 设备的来宾呈现模式属性是否可用。</summary>
    public bool PcieDeviceAvailable { get; set; }

    /// <summary>MMIO 内存映射空间配置是否可用，默认 true。</summary>
    public bool MmioAvailable { get; set; } = true;

    /// <summary>GPU 分区配置是否可用，默认 true。</summary>
    public bool GpuAvailable { get; set; } = true;

    /// <summary>已读取的处理器配置与支持属性集合，为 null 时处理器字段全部标记为不可用。</summary>
    public VmProcessorSettings? ProcessorSettings { get; set; }

    /// <summary>已读取的内存配置与支持属性集合，为 null 时内存字段全部标记为不可用。</summary>
    public VmMemorySettings? MemorySettings { get; set; }
}
