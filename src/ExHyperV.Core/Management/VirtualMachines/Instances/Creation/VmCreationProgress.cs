namespace ExHyperV.Models;

/// <summary>创建虚拟机过程中的阶段标识。</summary>
public enum VmCreationStage
{
    /// <summary>预留或生成虚拟机配置与磁盘目录。</summary>
    ReservingDirectory,

    /// <summary>向 Hyper-V 提交虚拟机定义并写入基础配置。</summary>
    WritingConfiguration,

    /// <summary>应用处理器、内存与虚拟网卡配置。</summary>
    ApplyingHardware,

    /// <summary>创建或挂接虚拟硬盘。</summary>
    CreatingDisk,

    /// <summary>挂载安装光盘镜像。</summary>
    AttachingMedia,

    /// <summary>配置安全启动、虚拟 TPM 与首次引导顺序。</summary>
    ConfiguringSecurity
}

/// <summary>单台虚拟机创建阶段的实时进度快照。</summary>
/// <param name="Stage">当前执行阶段。</param>
/// <param name="Percentage">总体进度百分比（0 至 100）。</param>
public readonly record struct VmCreationProgress(
    VmCreationStage Stage,
    int Percentage);
