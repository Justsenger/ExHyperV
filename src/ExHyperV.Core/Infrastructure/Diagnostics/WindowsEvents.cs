using System.Diagnostics.Eventing.Reader;
using System.Globalization;
using System.Text.Json;

namespace ExHyperV.Tools;

internal static class WindowsEvents
{
    internal static readonly string[] Providers =
    [
        "Microsoft-Windows-Hyper-V-VMMS", "Microsoft-Windows-Hyper-V-Worker", "Microsoft-Windows-Hyper-V-VID",
        "Microsoft-Windows-Hyper-V-VPCI", "Microsoft-Windows-Hyper-V-Compute", "Microsoft-Windows-Hyper-V-Config",
        "Microsoft-Windows-Hyper-V-StorageVSP", "Microsoft-Windows-Hyper-V-Integration", "Microsoft-Windows-Hyper-V-VSmb",
        "Microsoft-Windows-Hyper-V-Vmbus", "Microsoft-Windows-Hyper-V-VmbusVdev", "Microsoft-Windows-Hyper-V-Hypervisor",
        "Microsoft-Windows-DxgKrnl", "Microsoft-Windows-Kernel-PnP", "Microsoft-Windows-WHEA-Logger", "Microsoft-Windows-Kernel-WHEA",
        "Microsoft-Windows-PCI", "Microsoft-Windows-Kernel-Power",
        "Microsoft-Windows-WER-SystemErrorReporting", "Microsoft-Windows-Hyper-V-VmSwitch", "Microsoft-Windows-Hyper-V-VmBus",
        "Display", "nvlddmkm", "amdkmdag", "amdwddmg", "igfx", "igfxn", "qcdxkm", "vpci", "vpcivsp", "pcip", "vmbus",
        "Microsoft-Windows-Hyper-V-VirtualPCI", "Microsoft-Windows-Hyper-V-VpciVsp", "dxgkrnl", "amdkmdap", "igfxnd",
        "disk", "stornvme", "storport", "volmgr", "Service Control Manager", "Microsoft-Windows-StorPort", "Microsoft-Windows-VHDMP"
    ];
    private static readonly string[] Channels =
    [
        "System", "Microsoft-Windows-Hyper-V-VMMS-Admin", "Microsoft-Windows-Hyper-V-VMMS-Operational",
        "Microsoft-Windows-Hyper-V-VMMS-Storage", "Microsoft-Windows-Hyper-V-VMMS-Networking",
        "Microsoft-Windows-Hyper-V-Worker-Admin", "Microsoft-Windows-Hyper-V-Worker-Operational",
        "Microsoft-Windows-Hyper-V-VID-Admin", "Microsoft-Windows-Hyper-V-VPCI-Admin",
        "Microsoft-Windows-Hyper-V-Compute-Admin", "Microsoft-Windows-Hyper-V-Compute-Operational",
        "Microsoft-Windows-Hyper-V-Config-Admin", "Microsoft-Windows-Hyper-V-Hypervisor-Admin",
        "Microsoft-Windows-Hyper-V-StorageVSP-Admin", "Microsoft-Windows-Hyper-V-VmBus-Admin",
        "Microsoft-Windows-DxgKrnl-Admin", "Microsoft-Windows-DxgKrnl-Operational",
        "Microsoft-Windows-Kernel-PnP/Configuration", "Microsoft-Windows-Kernel-PnP/Driver Watchdog",
        "Microsoft-Windows-Kernel-WHEA/Errors", "Microsoft-Windows-PCI/Operational",
        "Microsoft-Windows-Hyper-V-VmSwitch-Operational"
    ];
    internal static readonly string[] Codes =
    [
        "ErrorCode", "Error", "HResult", "Status", "StatusCode", "NTStatus", "Result", "ReturnCode", "ReturnValue",
        "Win32Error", "BugcheckCode", "Problem", "ProblemStatus", "ExtendedStatus", "VmErrorCode",
        "VmErrorCode0", "VmErrorCode1", "VmErrorCode2", "VmErrorCode3", "VmErrorCode4", "WheaResult", "DdiNtStatus",
        "ReturnStatus", "EventArgumentStatus", "FailureReason", "FailureType", "VirtualFunctionIndex",
        "TdrReason", "ErrorSource", "ErrorType",
        "BugcheckParameter1", "BugcheckParameter2", "BugcheckParameter3", "BugcheckParameter4", "WmiReturnCode"
    ];
    private static readonly string[] Fields = [.. Codes, "HRESULT", "NTSTATUS", "ntStatus", "BugCheckCode", "VmId", "VMId", "VmGuid", "VirtualMachineId", "SystemId", "DeviceInstanceId", "DeviceId", "NicGuid", "SwitchId"];

    internal static bool TryCode(object? raw, out ulong value)
    {
        value = 0;
        switch (raw)
        {
            case ulong n: value = n; return true;
            case uint n: value = n; return true;
            case int n: value = unchecked((uint)n); return true;
            case ushort n: value = n; return true;
            case byte n: value = n; return true;
            case long n: value = unchecked((ulong)n); return true;
            case short n: value = unchecked((ushort)n); return true;
            case string s when s.Length is > 0 and <= 22:
                return TryCodeSpan(s.AsSpan(), out value);
            default: return false;
        }
    }

    internal static bool TryCodeSpan(ReadOnlySpan<char> s, out ulong value)
    {
        value = 0;
        if (s.Length is <= 0 or > 22) return false;
        if (s.StartsWith("%%", StringComparison.Ordinal))
            return s.Length > 2 && ulong.TryParse(s[2..], NumberStyles.None, CultureInfo.InvariantCulture, out value);
        if (s.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
            return s.Length > 2 && ulong.TryParse(s[2..], NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out value);
        if (int.TryParse(s, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out int signed))
        { value = unchecked((uint)signed); return true; }
        return ulong.TryParse(s, NumberStyles.None, CultureInfo.InvariantCulture, out value);
    }

    internal static void Project(Utf8JsonWriter json, PackageIds ids, string? provider, int id, DateTime? utc,
        int? task, short? opcode, byte? level, IReadOnlyDictionary<string, object?> fields)
    {
        string? known = Array.Find(Providers, p => p.Equals(provider, StringComparison.OrdinalIgnoreCase));
        if (known == null) return;
        json.WriteStartObject();
        json.WriteString("provider", known);
        json.WriteNumber("eventId", id);
        if (utc.HasValue) json.WriteString("utc", utc.Value.ToUniversalTime());
        if (task.HasValue) json.WriteNumber("task", task.Value);
        if (level.HasValue) json.WriteNumber("level", level.Value);
        if (opcode.HasValue) json.WriteNumber("opcode", opcode.Value);
        foreach (string key in Codes)
            if (fields.TryGetValue(key, out var raw) && TryCode(raw, out ulong n))
                json.WriteNumber(key, n);
        bool hasVm = false;
        foreach (string key in new[] { "VmId", "VMId", "VmGuid", "VirtualMachineId", "SystemId", "NicGuid", "SwitchId" })
        {
            if (!fields.TryGetValue(key, out var raw) || !Guid.TryParse(raw?.ToString(), out var guid)) continue;
            if (key is "NicGuid" or "SwitchId") json.WriteString(key == "NicGuid" ? "nicId" : "switchId", ids.Map(key, guid.ToString("D")));
            else if (!hasVm) { json.WriteString("vmId", DiagnosticIdentity.Vm(guid)); hasVm = true; }
        }
        if ((fields.TryGetValue("DeviceInstanceId", out var device) || fields.TryGetValue("DeviceId", out device)) && device is string instance)
            json.WriteString("deviceId", ids.Device(instance));
        json.WriteEndObject();
    }

    internal static void Collect(Utf8JsonWriter json, PackageIds ids, bool deep)
    {
        var hours = deep ? 168 : 48;
        json.WriteNumber("windowHours", hours);
        json.WriteStartArray("channels");
        // Hyper-V VMMS/Worker/Compute publish structured fields under Event/UserData/<Template>/<Key>,
        // while DxgKrnl/Kernel-PnP/System providers publish under Event/EventData/Data[@Name='<Key>'].
        using var selector = new EventLogPropertySelector(
            Fields.SelectMany(key => new[] { $"Event/EventData/Data[@Name='{key}']", $"Event/UserData/*/{key}" }));
        foreach (var channel in Channels)
        {
            json.WriteStartObject();
            json.WriteString("channel", channel);
            json.WriteStartArray("events");
            int? error = null;
            int scanned = 0, written = 0;
            try
            {
                string xpath = $"*[System[(Level=1 or Level=2 or Level=3) and TimeCreated[timediff(@SystemTime) <= {hours * 3600000}]]]";
                using var reader = new EventLogReader(new EventLogQuery(channel, PathType.LogName, xpath) { ReverseDirection = true });
                while (scanned < (deep ? 8192 : 2048) && written < (deep ? 1024 : 256))
                {
                    using var evt = reader.ReadEvent(TimeSpan.FromSeconds(1));
                    if (evt == null) break;
                    scanned++;
                    if (evt is not EventLogRecord record || !Providers.Contains(evt.ProviderName, StringComparer.OrdinalIgnoreCase)) continue;
                    var fields = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
                    try
                    {
                        var values = record.GetPropertyValues(selector);
                        for (int i = 0; i < Fields.Length && 2 * i < values.Count; i++)
                        {
                            var picked = values[2 * i] ?? (2 * i + 1 < values.Count ? values[2 * i + 1] : null);
                            if (picked != null) fields[Fields[i]] = picked;
                        }
                    }
                    catch (EventLogException e) { error = e.HResult; }
                    Project(json, ids, evt.ProviderName, evt.Id, evt.TimeCreated, evt.Task, evt.Opcode, evt.Level, fields);
                    written++;
                }
            }
            catch (Exception e) { error = e.HResult; }
            json.WriteEndArray();
            json.WriteNumber("scanned", scanned);
            if (error.HasValue) json.WriteNumber("hresult", error.Value);
            json.WriteEndObject();
        }
        json.WriteEndArray();
    }
}
