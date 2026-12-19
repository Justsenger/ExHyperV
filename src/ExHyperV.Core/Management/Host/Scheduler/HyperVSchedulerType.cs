namespace ExHyperV.Models;

/// <summary>Hyper-V 调度器运行态与引导配置枚举，覆盖全部 6 种确定状态。</summary>
public enum HyperVSchedulerType
{
    /// <summary>Classic 经典调度器：Hypervisor 正在运行，按单逻辑处理器独立调度。</summary>
    Classic,
    /// <summary>Core 核心调度器：Hypervisor 正在运行，按物理核心成对协调同核超线程。</summary>
    Core,
    /// <summary>Root 根调度器：Hypervisor 正在运行，交由根分区 Windows 内核调度器排程。</summary>
    Root,
    /// <summary>未运行：Hypervisor 未启动，且本次开机未发生启动失败。</summary>
    NotRunning,
    /// <summary>启动失败：Hypervisor 未启动，且本次开机发生过启动失败（事件 41）。</summary>
    LaunchFailed,
    /// <summary>无法读取：运行态仅限 Windows Build 17134–19045 Hypervisor 运行中但系统事件日志缺失或不可读；配置态表示引导配置读取失败。</summary>
    Unreadable
}
