using System.Diagnostics;
using ExHyperV.Tools;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using System.Xml.Linq;

namespace ExHyperV.Services;

internal sealed record BootFailureDetail(string Status, string ExtendedStatus, string DevicePath);

internal sealed record BootFailureEvent(ulong RecordId, IReadOnlyList<BootFailureDetail> Details, string? GuestStopCode = null)
{
    public bool IsSecureBootViolation => Details.Any(d =>
        d.Status.Equals("0x00010005", StringComparison.OrdinalIgnoreCase) ||
        d.ExtendedStatus.Equals("0x0000001A", StringComparison.OrdinalIgnoreCase));
    internal bool IsDefinitive => GuestStopCode != null || IsSecureBootViolation;
}

internal readonly record struct BootEventObservation(ulong OsStartedRecordId, BootFailureEvent? Failure)
{
    internal ulong NewestRecordId => Failure?.RecordId ?? OsStartedRecordId;
}

internal static partial class HyperVBootEventProbe
{
    private const string WorkerAdminChannel = "Microsoft-Windows-Hyper-V-Worker-Admin";
    private const uint EvtQueryChannelPath = 0x1;
    private const uint EvtQueryReverseDirection = 0x200;
    private const uint EvtRenderEventXml = 1;
    private const int ErrorInsufficientBuffer = 122;

    /// <summary>读取本轮最近的系统启动回执及其后发生的失败。null 表示日志不可用。</summary>
    internal static BootEventObservation? TryReadBootEvents(Guid vmId, DateTime sinceUtc, ulong minRecordId = 0)
    {
        if (vmId == Guid.Empty) return null;
        string xpath = FormattableString.Invariant($"*[System[(EventID=18590 or EventID=18601 or EventID=18603) and EventRecordID>{minRecordId} and TimeCreated[@SystemTime>='{sinceUtc.ToUniversalTime():yyyy-MM-ddTHH:mm:ss.fffZ}']]]");
        IntPtr query = EvtQuery(IntPtr.Zero, WorkerAdminChannel, xpath, EvtQueryChannelPath | EvtQueryReverseDirection);
        if (query == IntPtr.Zero) return null;
        try
        {
            return SelectBootEvents(ReadNewestFirst(query), vmId, minRecordId);
        }
        catch (Exception ex)
        {
            CoreDiagnostics.Report("BootEventQueryFailed", TraceEventType.Verbose, error: ex);
            // 事件日志通道不可用时降级，不阻断主引导流程。
        }
        finally
        {
            EvtClose(query);
        }
        return null;
    }

    private static IEnumerable<string> ReadNewestFirst(IntPtr query)
    {
        var batch = new IntPtr[16];
        while (true)
        {
            if (!EvtNext(query, (uint)batch.Length, batch, 1000, 0, out uint returned))
            {
                int error = Marshal.GetLastWin32Error();
                if (error == 259) yield break; // ERROR_NO_MORE_ITEMS
                throw new System.ComponentModel.Win32Exception(error);
            }
            if (returned == 0) yield break;
            try
            {
                for (int i = 0; i < returned; i++)
                    if (RenderEventXml(batch[i]) is { Length: > 0 } xml) yield return xml;
            }
            finally
            {
                for (int i = 0; i < returned; i++)
                    if (batch[i] != IntPtr.Zero) EvtClose(batch[i]);
            }
        }
    }

    internal static BootEventObservation SelectBootEvents(IEnumerable<string> newestFirst, Guid vmId, ulong minRecordId)
    {
        BootFailureEvent? failure = null;
        foreach (var xml in newestFirst)
        {
            bool failed = TryParseEvent(xml, vmId, minRecordId, out var evt, out ulong record, out bool osStarted);
            if (osStarted) return new(record, failure);
            if (record > 0 && record <= minRecordId) break;
            if (!failed || evt == null) continue;
            // A guest bugcheck can be followed by a reset and a derivative "no OS" firmware
            // summary. Keep the stop code, bounded by the latest successful OS start.
            if (failure == null) failure = evt;
            else if (!failure.IsDefinitive && evt.IsDefinitive) failure = evt with { RecordId = failure.RecordId };
        }
        return new(0, failure);
    }

    internal static bool TryParseBootFailureEventXml(string xml, Guid targetVmId, ulong minRecordId,
        out BootFailureEvent? failure, out ulong recordId)
        => TryParseEvent(xml, targetVmId, minRecordId, out failure, out recordId, out _);

    private static bool TryParseEvent(string xml, Guid targetVmId, ulong minRecordId,
        out BootFailureEvent? failure, out ulong recordId, out bool osStarted)
    {
        failure = null;
        recordId = 0;
        osStarted = false;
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

            string? id = root.Element(sysNs + "System")?.Element(sysNs + "EventID")?.Value;
            if (id == "18601") { osStarted = true; return false; }
            if (id == "18590")
            {
                uint? ReadCode(string key)
                {
                    string? raw = vml.Elements().FirstOrDefault(e => e.Name.LocalName == key)?.Value;
                    return raw?.StartsWith("0x", StringComparison.OrdinalIgnoreCase) == true
                        && uint.TryParse(raw.AsSpan(2), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out uint code)
                        ? code : null;
                }
                if (ReadCode("VmErrorCode0") is not { } code || code == 0) return false;
                string stop = $"0x{code:X}";
                if (code == 0xA5 && ReadCode("VmErrorCode1") == 0x0D)
                {
                    string? method = ReadCode("VmErrorCode3") switch { 0x5244415F => "_ADR", 0x4449485F => "_HID", _ => null };
                    stop += method == null ? " ACPI_BIOS_ERROR" : $" ACPI_BIOS_ERROR ({method})";
                }
                failure = new(recordId, [], stop);
                return true;
            }
            if (id != "18603") return false;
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
                catch (Exception ex)
                {
                    CoreDiagnostics.Report("BootEventDetailParseFailed", TraceEventType.Verbose, error: ex);
                    // 忽略非预期格式的单个启动项明细，仍保留事件本身作为失败信号。
                }
            }

            failure = new BootFailureEvent(recordId, details);
            return true;
        }
        catch (Exception ex)
        {
            CoreDiagnostics.Report("BootEventParseFailed", TraceEventType.Verbose, error: ex);
            return false;
        }
    }

    internal static string FormatFailureReason(BootFailureEvent evt, bool afterInstallBoot)
    {
        if (evt.GuestStopCode != null)
            return SR.Install_GuestStopCode(evt.GuestStopCode);
        if (evt.IsSecureBootViolation)
            return SR.Install_SecureBootBlockedMedia;
        if (afterInstallBoot)
            return SR.Install_SystemDiskBootFailed;
        return SR.Install_MediaBootFailed;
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
