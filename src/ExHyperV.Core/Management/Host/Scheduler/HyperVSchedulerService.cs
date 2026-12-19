using ExHyperV.Models;
using System.Diagnostics.Eventing.Reader;
using ExHyperV.Tools;
using Microsoft.Win32;

namespace ExHyperV.Services;

/// <summary>分别读取宿主当前运行的调度器和引导配置，并设置后续启动的调度器选择。</summary>
public static class HyperVSchedulerService
{
    /// <summary>读取宿主当前运行的 Hyper-V 调度器。</summary>
    /// <remarks>优先查询内核运行信息，无法识别时读取本次启动的事件日志。内核调度器字段未文档化；两种来源均无法确认时返回 Unknown。下次启动配置见 GetConfiguredSchedulerType。</remarks>
    /// <returns>当前识别出的调度器；未运行或无法确定时为 Unknown。</returns>
    public static HyperVSchedulerType GetSchedulerType()
    {
        var kernel = HypervisorSchedulerInfo.Read();
        if (kernel.Present == false) return HyperVSchedulerType.Unknown;
        var running = kernel.Present == true ? MapRuntimeType(kernel.Scheduler) : HyperVSchedulerType.Unknown;
        return running != HyperVSchedulerType.Unknown ? running : TryGetFromEventLog();
    }

    /// <summary>读取下次启动采用的调度器配置。</summary>
    /// <remarks>读取当前启动项的 BCD 配置；未配置时按当前系统产品类型和构建号确定默认值，无法确定时返回 Unknown。此配置可能与正在运行的调度器不同。</remarks>
    /// <returns>明确配置或按当前系统推定的启动调度器；无法确定时为 Unknown。</returns>
    public static HyperVSchedulerType GetConfiguredSchedulerType()
    {
        var configured = BcdStoreClient.Read(BcdSetting.HypervisorSchedulerType);
        if (!configured.Success) return HyperVSchedulerType.Unknown;
        return configured.IsEmpty ? GetDefaultSchedulerByProductType() : MapConfiguredType(configured.Data);
    }

    // 仅在内核查询不可用/无法识别时读取日志。
    // 以最新一次开机事件 12 的 RecordId 为界，排除本次启动失败事件 41，再读取本次启动的事件 2。
    private static HyperVSchedulerType TryGetFromEventLog()
    {
        try
        {
            var bootQuery = new EventLogQuery("System", PathType.LogName,
                "*[System[Provider[@Name='Microsoft-Windows-Kernel-General'] and (EventID=12)]]")
            { ReverseDirection = true };
            using var bootReader = new EventLogReader(bootQuery);
            using var boot = bootReader.ReadEvent();
            if (boot?.RecordId is not long bootId || bootId <= 0) return HyperVSchedulerType.Unknown;

            var failQuery = new EventLogQuery("System", PathType.LogName,
                $"*[System[Provider[@Name='Microsoft-Windows-Hyper-V-Hypervisor'] and (EventID=41) and (EventRecordID>{bootId})]]")
            { ReverseDirection = true };
            using var failReader = new EventLogReader(failQuery);
            using var failRecord = failReader.ReadEvent();
            if (failRecord != null) return HyperVSchedulerType.Unknown;

            string query = "*[System[Provider[@Name='Microsoft-Windows-Hyper-V-Hypervisor'] and (EventID=2)]]";
            var eventQuery = new EventLogQuery("System", PathType.LogName, query)
            {
                ReverseDirection = true
            };

            using var logReader = new EventLogReader(eventQuery);
            using var record = logReader.ReadEvent();

            if (record?.RecordId is long eventId && eventId > bootId && record.Properties.Count > 0)
            {
                return MapRuntimeType(Convert.ToUInt16(record.Properties[0].Value));
            }
        }
        catch (Exception ex)
        {
            CoreDiagnostics.Report("SchedulerEventLogQueryFailed", error: ex);
        }

        return HyperVSchedulerType.Unknown;
    }

    // 运行值与 BCD 值使用不同编号，不能混用。
    internal static HyperVSchedulerType MapRuntimeType(ushort value) => value switch
    {
        1 or 2 => HyperVSchedulerType.Classic,
        3 => HyperVSchedulerType.Core,
        4 => HyperVSchedulerType.Root,
        _ => HyperVSchedulerType.Unknown,
    };

    // BCD 的存储值与启动事件中的调度器编号不同。
    internal static HyperVSchedulerType MapConfiguredType(ulong value)
        => value switch
        {
            0 => HyperVSchedulerType.Classic,
            1 => HyperVSchedulerType.Core,
            2 => HyperVSchedulerType.Root,
            _ => HyperVSchedulerType.Unknown,
        };

    // 仅用于未显式设置的启动配置。失败不经 IsServerSystem 的 false 值误推为客户端。
    private static HyperVSchedulerType GetDefaultSchedulerByProductType()
    {
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\ProductOptions");
            string? type = key?.GetValue("ProductType") as string;
            if (string.Equals(type, "WinNT", StringComparison.OrdinalIgnoreCase)) return HyperVSchedulerType.Root;
            if (!string.Equals(type, "ServerNT", StringComparison.OrdinalIgnoreCase)
                && !string.Equals(type, "LanmanNT", StringComparison.OrdinalIgnoreCase))
                return HyperVSchedulerType.Unknown;
            int build = Environment.OSVersion.Version.Build;
            return build <= 0 ? HyperVSchedulerType.Unknown
                : build >= 17763 ? HyperVSchedulerType.Core : HyperVSchedulerType.Classic;
        }
        catch { return HyperVSchedulerType.Unknown; }
    }

    /// <summary>写入宿主引导配置中的 Hyper-V 调度器选择。</summary>
    /// <remarks>通过 BCD WMI Provider 写入并回读，需要管理员及备份、还原特权。宿主重启后生效。</remarks>
    /// <returns>引导配置写入及读回结果；Unknown 或未定义的枚举值不会提交。失败信息区分写入失败、结果未知和写入成功后读回失败。</returns>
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
