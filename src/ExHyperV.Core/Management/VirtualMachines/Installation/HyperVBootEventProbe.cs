using System.Runtime.InteropServices;
using System.Text;
using System.Xml.Linq;

namespace ExHyperV.Services;

internal sealed record BootFailureDetail(string Status, string ExtendedStatus, string DevicePath);

internal sealed record BootFailureEvent(ulong RecordId, IReadOnlyList<BootFailureDetail> Details)
{
    public bool IsSecureBootViolation => Details.Any(d =>
        d.Status.Equals("0x00010005", StringComparison.OrdinalIgnoreCase) ||
        d.ExtendedStatus.Equals("0x0000001A", StringComparison.OrdinalIgnoreCase));
}

internal static partial class HyperVBootEventProbe
{
    private const string WorkerAdminChannel = "Microsoft-Windows-Hyper-V-Worker-Admin";
    private const uint EvtQueryChannelPath = 0x1;
    private const uint EvtQueryReverseDirection = 0x200;
    private const uint EvtRenderEventXml = 1;
    private const int ErrorInsufficientBuffer = 122;

    /// <summary>查询指定虚拟机在指定时间点与记录号之后最新的 Hyper-V 固件引导失败事件（Event ID 18603）。</summary>
    internal static BootFailureEvent? TryReadLatestBootFailure(Guid vmId, DateTime sinceUtc, ulong minRecordId = 0)
    {
        if (vmId == Guid.Empty) return null;
        string xpath = $"*[System[(EventID=18603) and TimeCreated[@SystemTime>='{sinceUtc.ToUniversalTime():yyyy-MM-ddTHH:mm:ss.fffZ}']]]";
        IntPtr query = EvtQuery(IntPtr.Zero, WorkerAdminChannel, xpath, EvtQueryChannelPath | EvtQueryReverseDirection);
        if (query == IntPtr.Zero) return null;
        try
        {
            var batch = new IntPtr[16];
            int scanned = 0;
            while (scanned < 64 && EvtNext(query, (uint)batch.Length, batch, 1000, 0, out uint returned) && returned > 0)
            {
                try
                {
                    for (int i = 0; i < returned; i++)
                    {
                        scanned++;
                        string? xml = RenderEventXml(batch[i]);
                        if (string.IsNullOrEmpty(xml)) continue;
                        if (TryParseBootFailureEventXml(xml, vmId, minRecordId, out var parsed, out ulong recordId))
                            return parsed;
                        // 反向遍历按 EventRecordID 递减，早于已处理记录号时可提前终止。
                        if (recordId > 0 && recordId <= minRecordId)
                            return null;
                    }
                }
                finally
                {
                    for (int i = 0; i < returned; i++)
                        if (batch[i] != IntPtr.Zero) EvtClose(batch[i]);
                }
            }
        }
        catch
        {
            // 事件日志通道不可用时静默降级，不阻断主引导流程。
        }
        finally
        {
            EvtClose(query);
        }
        return null;
    }

    internal static bool TryParseBootFailureEventXml(string xml, Guid targetVmId, ulong minRecordId,
        out BootFailureEvent? failure, out ulong recordId)
    {
        failure = null;
        recordId = 0;
        try
        {
            var doc = XDocument.Parse(xml);
            var root = doc.Root;
            if (root == null) return false;
            var sysNs = root.Name.Namespace;
            var recordText = root.Element(sysNs + "System")?.Element(sysNs + "EventRecordID")?.Value;
            if (!ulong.TryParse(recordText, out recordId) || recordId <= minRecordId)
                return false;

            var vml = root.Descendants().FirstOrDefault(e => e.Name.LocalName == "VmlEventLog");
            if (vml == null) return false;
            var vmIdText = vml.Elements().FirstOrDefault(e => e.Name.LocalName == "VmId")?.Value;
            if (!Guid.TryParse(vmIdText, out var eventVmId) || eventVmId != targetVmId)
                return false;

            var details = new List<BootFailureDetail>();
            foreach (var raw in vml.Elements().Where(e => e.Name.LocalName == "VmBootSourceResult"))
            {
                string inner = raw.Value;
                if (string.IsNullOrWhiteSpace(inner)) continue;
                try
                {
                    var detailDoc = XElement.Parse(inner);
                    string status = detailDoc.Elements().FirstOrDefault(e => e.Name.LocalName == "Status")?.Value?.Trim() ?? "";
                    string ext = detailDoc.Elements().FirstOrDefault(e => e.Name.LocalName == "ExtendedStatus")?.Value?.Trim() ?? "";
                    string path = detailDoc.Elements().FirstOrDefault(e => e.Name.LocalName == "DevicePath")?.Value?.Trim() ?? "";
                    details.Add(new BootFailureDetail(status, ext, path));
                }
                catch
                {
                    // 忽略非预期格式的单个启动项明细，仍保留事件本身作为失败信号。
                }
            }

            failure = new BootFailureEvent(recordId, details);
            return true;
        }
        catch
        {
            return false;
        }
    }

    internal static string FormatFailureReason(BootFailureEvent evt, bool afterInstallBoot)
    {
        if (evt.IsSecureBootViolation)
            return "安全启动拦截了安装介质的引导程序（EFI_SECURITY_VIOLATION），请检查镜像签名或安全启动设置。";
        if (afterInstallBoot)
            return "虚拟机重启后未能从系统盘引导（Hyper-V 固件事件 18603），自动安装未能完成。";
        return "虚拟机未能从安装光盘引导（Hyper-V 固件事件 18603），请检查安装镜像架构、完整性或安全启动设置。";
    }

    private static string? RenderEventXml(IntPtr eventHandle)
    {
        uint bufferUsed = 0;
        if (EvtRender(IntPtr.Zero, eventHandle, EvtRenderEventXml, 0, null, out bufferUsed, out _))
            return null;
        if (Marshal.GetLastWin32Error() != ErrorInsufficientBuffer || bufferUsed == 0 || bufferUsed > 1024 * 1024)
            return null;
        var buffer = new byte[bufferUsed];
        if (!EvtRender(IntPtr.Zero, eventHandle, EvtRenderEventXml, bufferUsed, buffer, out bufferUsed, out _))
            return null;
        int charBytes = (int)Math.Min(bufferUsed, (uint)buffer.Length);
        return Encoding.Unicode.GetString(buffer, 0, charBytes).TrimEnd('\0');
    }

    [LibraryImport("wevtapi.dll", EntryPoint = "EvtQuery", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    private static partial IntPtr EvtQuery(IntPtr session, string path, string query, uint flags);

    [LibraryImport("wevtapi.dll", EntryPoint = "EvtNext", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool EvtNext(IntPtr resultSet, uint eventArraySize, [Out] IntPtr[] eventArray, uint timeout, uint flags, out uint returned);

    [LibraryImport("wevtapi.dll", EntryPoint = "EvtRender", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool EvtRender(IntPtr context, IntPtr fragment, uint flags, uint bufferSize, [Out] byte[]? buffer, out uint bufferUsed, out uint propertyCount);

    [LibraryImport("wevtapi.dll", EntryPoint = "EvtClose", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool EvtClose(IntPtr handle);
}
