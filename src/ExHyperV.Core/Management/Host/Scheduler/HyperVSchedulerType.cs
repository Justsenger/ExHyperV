namespace ExHyperV.Models;

/// <summary>Hyper-V 调度器模式；Unknown 表示未识别的结果。</summary>
public enum HyperVSchedulerType
{
    /// <summary>Classic 传统调度器，由监控程序调度来宾虚拟处理器。</summary>
    Classic,
    /// <summary>Core 核心调度器，按物理核心的 SMT 拓扑协调同一虚拟机的虚拟处理器。</summary>
    Core,
    /// <summary>Root 根分区调度器，由根分区的 Windows 调度器安排处理器工作。</summary>
    Root,
    /// <summary>无法确定调度器类型。</summary>
    Unknown
}
