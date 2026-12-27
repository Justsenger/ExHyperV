using System.Diagnostics;
using ExHyperV.Models;
using System.Diagnostics.Eventing.Reader;
using System.Runtime.InteropServices;
using ExHyperV.Tools;
using Microsoft.Win32;

namespace ExHyperV.Services;

/// <summary>分别读取宿主当前运行的调度器实际状态和引导配置，并设置后续启动的调度器选择。</summary>
public static class HyperVSchedulerService
{
    internal readonly record struct EventLogObservation(bool HasLaunchFailure, ushort? SchedulerValue);

    /// <summary>读取宿主当前运行的 Hyper-V 调度器实际状态。</summary>
    /// <remarks>Build ≥ 20348 优先通过内核实时查询读取，结合本次开机启动失败事件区分 NotRunning 与 LaunchFailed；Build ≤ 19045 经本次开机系统事件日志与根分区检测判定，其中 Build ≤ 16299 运行中恒为 Classic，仅 Build 17134–19045 在 Hypervisor 运行且日志缺失时返回 Unreadable。</remarks>
    /// <returns>6 种确定状态之一：Classic、Core、Root、NotRunning、LaunchFailed 或 Unreadable。</returns>
    public static HyperVSchedulerType GetSchedulerType() => GetSchedulerTypeAsync().GetAwaiter().GetResult();

    internal static Task<HyperVSchedulerType> GetSchedulerTypeAsync()
    {
        var kernel = HypervisorSchedulerInfo.Read();
        return ResolveRuntimeStateAsync(
            Environment.OSVersion.Version.Build,
            kernel.Succeeded,
            kernel.Scheduler,
            ReadEventLogSinceLatestBoot,
            () => IsLocalHypervisorRunningAsync(HypervisorPlatformInfo.IsRootPartition));
    }

    internal static async Task<HyperVSchedulerType> ResolveRuntimeStateAsync(
        int osBuild,
        bool kernelQuerySucceeded,
        byte kernelScheduler,
        Func<EventLogObservation> readEventLog,
        Func<Task<bool>> isLocalHypervisorRunningAsync,
        Func<bool>? noSmt = null,
        Func<HyperVSchedulerType>? readConfigured = null)
    {
        HyperVSchedulerType? MapReported(ushort raw)
        {
            // hvix64 28000+ 在所有核心均无兄弟线程时，将 Classic 和 Core 都报告为 1。
            // 事件 2 也有同样的歧义。BCD 可能已为下次启动修改，只作提示，保留原始码供诊断。
            if (raw != 1 || osBuild < 28000 || !(noSmt ?? HasOnlySingleThreadedCores)())
                return TryMapRuntimeType(raw);

            var configured = (readConfigured ?? GetConfiguredSchedulerType)();
            CoreDiagnostics.Report("SchedulerClassicOrCoreAmbiguous", TraceEventType.Information,
                details: $"raw={raw},configured={configured}", metrics: new(State: (long)configured, Value: raw));
            return configured == HyperVSchedulerType.Core ? HyperVSchedulerType.Core : HyperVSchedulerType.Classic;
        }

        // 方式 1：内核实时查询（Build ≥ 20348，不依赖事件日志，不出现 Unreadable）
        if (kernelQuerySucceeded)
        {
            var mapped = MapReported(kernelScheduler);
            if (mapped is { } running) return running;
            // kernelScheduler == 0 表示本机 Hypervisor 未启动（含嵌套来宾内 ntPresent=1 但 L1 未启用的场景）
            return readEventLog().HasLaunchFailure
                ? HyperVSchedulerType.LaunchFailed
                : HyperVSchedulerType.NotRunning;
        }

        // 方式 2：系统事件日志（Build ≥ 14393），以最新开机记录为界先判启动失败再读事件 2
        if (osBuild <= 0 || osBuild >= 14393)
        {
            var ev = readEventLog();
            if (ev.HasLaunchFailure) return HyperVSchedulerType.LaunchFailed;
            if (ev.SchedulerValue is { } val && MapReported(val) is { } fromEvent)
                return fromEvent;
        }

        // 日志缺失 / 不可读 / Build ≤ 10586 无事件 2：按本机 Hypervisor 是否运行做最终闭环
        if (!await isLocalHypervisorRunningAsync().ConfigureAwait(false)) return HyperVSchedulerType.NotRunning;

        // Build ≤ 16299 仅存在 Classic 调度器，Hypervisor 运行中恒为 Classic
        if (osBuild > 0 && osBuild <= 16299) return HyperVSchedulerType.Classic;

        // Build 17134–19045（或内核查询意外失败）：Hypervisor 正在运行但事件日志缺失或不可读
        return HyperVSchedulerType.Unreadable;
    }

    /// <summary>读取下次启动采用的调度器配置。</summary>
    /// <remarks>读取当前启动项的 BCD 配置；未配置时按当前系统产品类型和构建号确定默认值，读取失败时返回 Unreadable。此配置可能与正在运行的调度器不同。</remarks>
    /// <returns>明确配置或按当前系统推定的启动调度器；读取失败时为 Unreadable。</returns>
    public static HyperVSchedulerType GetConfiguredSchedulerType()
    {
        var configured = BcdStoreClient.Read(BcdSetting.HypervisorSchedulerType);
        if (!configured.Success) return HyperVSchedulerType.Unreadable;
        return configured.IsEmpty ? GetDefaultSchedulerByProductType() : MapConfiguredType(configured.Data);
    }

    // 以最新一次开机事件 12 的 RecordId 为界，检查本次开机是否出现启动失败事件 41，再读取本次启动的事件 2。
    internal static EventLogObservation ReadEventLogSinceLatestBoot()
    {
        try
        {
            var bootQuery = new EventLogQuery("System", PathType.LogName,
                "*[System[Provider[@Name='Microsoft-Windows-Kernel-General'] and (EventID=12)]]")
            { ReverseDirection = true };
            using var bootReader = new EventLogReader(bootQuery);
            using var boot = bootReader.ReadEvent();
            if (boot?.RecordId is not long bootId || bootId <= 0)
                return new EventLogObservation(false, null);

            var failQuery = new EventLogQuery("System", PathType.LogName,
                $"*[System[Provider[@Name='Microsoft-Windows-Hyper-V-Hypervisor'] and (EventID=41) and (EventRecordID>{bootId})]]")
            { ReverseDirection = true };
            using var failReader = new EventLogReader(failQuery);
            using var failRecord = failReader.ReadEvent();
            if (failRecord != null)
                return new EventLogObservation(true, null);

            string query = "*[System[Provider[@Name='Microsoft-Windows-Hyper-V-Hypervisor'] and (EventID=2)]]";
            var eventQuery = new EventLogQuery("System", PathType.LogName, query)
            {
                ReverseDirection = true
            };

            using var logReader = new EventLogReader(eventQuery);
            using var record = logReader.ReadEvent();

            if (record?.RecordId is long eventId && eventId > bootId && record.Properties.Count > 0)
            {
                return new EventLogObservation(false, Convert.ToUInt16(record.Properties[0].Value));
            }
        }
        catch (Exception ex)
        {
            CoreDiagnostics.Report("SchedulerEventLogQueryFailed", error: ex);
        }

        return new EventLogObservation(false, null);
    }

    private static bool HasOnlySingleThreadedCores()
    {
        if (RuntimeInformation.OSArchitecture != Architecture.X64) return false;
        var cores = HostCpuEtwNative.ReadPhysicalCores();
        return cores.Count > 0 && cores.All(core => core.Threads == 1);
    }

    internal static Task<bool> IsLocalHypervisorRunningAsync(Func<bool?> readRoot)
    {
        try { return Task.FromResult(readRoot() == true); }
        catch (Exception ex)
        {
            CoreDiagnostics.Report("HypervisorStateProbeFailed", error: ex);
            return Task.FromResult(false);
        }
    }

    internal static HyperVSchedulerType? TryMapRuntimeType(ushort value) => value switch
    {
        1 or 2 => HyperVSchedulerType.Classic,
        3 => HyperVSchedulerType.Core,
        4 => HyperVSchedulerType.Root,
        _ => null,
    };

    // 运行值与 BCD 值使用不同编号，不能混用。
    internal static HyperVSchedulerType MapRuntimeType(ushort value)
        => TryMapRuntimeType(value) ?? HyperVSchedulerType.Unreadable;

    // BCD 的存储值与启动事件中的调度器编号不同。
    internal static HyperVSchedulerType MapConfiguredType(ulong value)
        => value switch
        {
            0 => HyperVSchedulerType.Classic,
            1 => HyperVSchedulerType.Core,
            2 => HyperVSchedulerType.Root,
            _ => HyperVSchedulerType.Unreadable,
        };

    // 仅用于未显式设置的启动配置。失败不经 IsServerSystem 的 false 值误推为客户端。
    private static HyperVSchedulerType GetDefaultSchedulerByProductType()
        => GetDefaultSchedulerByProductType(Environment.OSVersion.Version.Build, BcdStoreClient.ReadString(),
            static () =>
            {
                using var key = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\ProductOptions");
                return key?.GetValue("ProductType") as string;
            });

    // winload / hvloader 优先使用当前启动项的 0x22000112。仅确认元素缺省才采用注册表值。
    internal static HyperVSchedulerType GetDefaultSchedulerByProductType(
        int build, ApiResponse<string> bcd, Func<string?> readRegistry)
    {
        if (!bcd.Success) return HyperVSchedulerType.Unreadable;
        try
        {
            string? type = bcd.IsEmpty ? readRegistry() : bcd.Data;
            if (string.Equals(type, "WinNT", StringComparison.OrdinalIgnoreCase)) return HyperVSchedulerType.Root;
            if (!string.Equals(type, "ServerNT", StringComparison.OrdinalIgnoreCase)
                && !string.Equals(type, "LanmanNT", StringComparison.OrdinalIgnoreCase))
                return HyperVSchedulerType.Unreadable;
            return build <= 0 ? HyperVSchedulerType.Unreadable
                : build >= 17763 ? HyperVSchedulerType.Core : HyperVSchedulerType.Classic;
        }
        catch (Exception ex)
        {
            CoreDiagnostics.Report("SchedulerDefaultProbeFailed", TraceEventType.Verbose, error: ex);
            return HyperVSchedulerType.Unreadable;
        }
    }

    /// <summary>写入宿主引导配置中的 Hyper-V 调度器选择。</summary>
    /// <remarks>通过 BCD WMI Provider 写入并回读，需要管理员及备份、还原特权。宿主重启后生效。</remarks>
    /// <returns>引导配置写入及读回结果；非 Classic / Core / Root 值不会提交。失败信息区分写入失败、结果未知和写入成功后读回失败。</returns>
    /// <param name="type">要写入的调度器模式。</param>
    public static Task<ApiResponse> SetSchedulerTypeAsync(HyperVSchedulerType type)
        => type is HyperVSchedulerType.Classic or HyperVSchedulerType.Core or HyperVSchedulerType.Root
            ? BcdStoreClient.SetAsync(BcdSetting.HypervisorSchedulerType, type switch
            {
                HyperVSchedulerType.Classic => 0,
                HyperVSchedulerType.Core => 1,
                _ => 2ul,
            })
            : Task.FromResult(ApiResponse.Fail(SR.Scheduler_WritableModeRequired, kind: ApiErrorKind.InvalidArgument));
}
