using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace ExHyperV.Tools;

internal static class DiagnosticIdentity
{
    // A VM GUID has high entropy. Lower-entropy paths and device IDs need a private key.
    internal static string Vm(Guid id) => Convert.ToHexString(SHA256.HashData(id.ToByteArray()).AsSpan(0, 16));
}

internal sealed class PackageIds
{
    private readonly byte[] key;
    internal PackageIds() : this(RandomNumberGenerator.GetBytes(32)) { }
    private PackageIds(byte[] key) => this.key = key;

    // Random per log directory. Keep this file out of snapshots and the archive, even on clear.
    internal static PackageIds ForLogs(string directory)
    {
        try
        {
            Directory.CreateDirectory(directory);
            var path = Path.Combine(directory, ".identity");
            byte[] key = RandomNumberGenerator.GetBytes(32);
            if (!File.Exists(path))
            {
                try
                {
                    using var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                    output.Write(key);
                    output.Flush(true);
                    return new(key);
                }
                catch (IOException) when (File.Exists(path)) { }
            }
            if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0) return new();
            using var input = File.OpenRead(path);
            if (input.Length != key.Length) return new();
            input.ReadExactly(key);
            return new(key);
        }
        catch (Exception) { return new(); }
    }
    internal string? Device(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        string candidate = VmTopology.Reference(raw, "DeviceID")
            ?? VmTopology.Reference(raw, "Name")
            ?? raw.Trim();
        if (candidate.StartsWith("Microsoft:", StringComparison.OrdinalIgnoreCase) &&
            candidate.IndexOf('\\') is int slash && slash >= 0)
        {
            candidate = candidate[(slash + 1)..];
        }
        var id = GpuDeviceId.NormalizeInstancePath(candidate);
        if (id.StartsWith(@"PCIP\", StringComparison.Ordinal)) id = "PCI" + id[4..];
        else if (id.StartsWith("VEN_", StringComparison.Ordinal)) id = @"PCI\" + id;
        return Map("device", id);
    }

    internal string? Map(string kind, string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        byte[] bytes = Encoding.UTF8.GetBytes(kind + "\0" + value.Trim().ToUpperInvariant());
        return Convert.ToHexString(HMACSHA256.HashData(key, bytes).AsSpan(0, 16));
    }
}

internal static partial class LogRecord
{
    internal static bool IsRegisteredLabel(string? value) => value != null && Labels.Contains(value);
    private static string Label(string? value) => value != null && Labels.Contains(value) ? value : "Other";

    internal static string Format(DateTimeOffset at, TraceEventType level, string session, string module,
        string name, string? fields, CoreDiagnosticEvent? item)
    {
        var line = new StringBuilder(256);
        line.Append(CultureInfo.InvariantCulture, $"v2 utc={at.UtcTicks} pid={Environment.ProcessId} session={session} level={(int)level} module={Label(module)} event={Label(name)}");
        if (item != null)
        {
            line.Append($" caller={Label(item.Caller)}");
            if (item.OperationId is Guid op)
                line.Append($" opId={op:N} entry={Label(item.Entry)} entryModule={Label(item.EntryModule)}");
            if (item.VmId is Guid vm) line.Append($" vmId={DiagnosticIdentity.Vm(vm)}");
            if (item.Resource is { } resource)
            {
                string key = resource.Kind switch
                {
                    ResourceKind.Device => "deviceId", ResourceKind.Nic => "nicId",
                    ResourceKind.Switch => "switchId", _ => "diskId"
                };
                line.Append($" {key}={resource.Id.ToString("N").ToUpperInvariant()}");
            }
            if (item.ExceptionType != null) line.Append($" exception={Label(item.ExceptionType)}");
            if (item.HResult is int hr) line.Append($" hresult=0x{hr:X8}");
            if (item.ErrorCode is int code) line.Append(CultureInfo.InvariantCulture, $" errorCode={code}");
            if (item.ErrorKind is { } kind) line.Append(CultureInfo.InvariantCulture, $" errorKind={(int)kind}");
            if (item.ErrorSource is { } source) line.Append(CultureInfo.InvariantCulture, $" errorSource={(int)source}");
            if (item.Diagnostic is { } diagnostic) line.Append(CultureInfo.InvariantCulture, $" diagnostic={(int)diagnostic}");
            if (item.Metrics.State is long state) line.Append(CultureInfo.InvariantCulture, $" state={state}");
            if (item.Metrics.Value is long value) line.Append(CultureInfo.InvariantCulture, $" value={value}");
            if (item.Metrics.ElapsedUs is long us) line.Append(CultureInfo.InvariantCulture, $" elapsedUs={us}");
        }
        // Legacy UI call sites have a closed list of numeric fields. No trace text, stack, Details or argument is copied.
        if (fields is { Length: <= 512 })
        {
            foreach (string token in fields.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            {
                int eq = token.IndexOf('=');
                if (eq <= 0) continue;
                var key = token[..eq];
                var value = token[(eq + 1)..];
                if (key == "vmId" && Guid.TryParseExact(value, "D", out Guid id))
                    line.Append($" vmId={DiagnosticIdentity.Vm(id)}");
                else if (key is "codecs" or "hr" or "lastHr" or "code" && value.StartsWith("0x", StringComparison.Ordinal) &&
                    uint.TryParse(value.AsSpan(2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out uint number))
                    line.Append($" {key}=0x{number:X8}");
                else if (key is "elapsedMs" or "count" or "timeoutMs" or "id" or "attempt" or "mode" &&
                    int.TryParse(value, CultureInfo.InvariantCulture, out int num))
                    line.Append(CultureInfo.InvariantCulture, $" {key}={num}");
                else if (key is "path" or "prevPath" or "quality" or "backend" && value is
                    "CpuShared" or "GpuShared" or "RdpBasic" or "RdpEnhanced" or "External" or "Quality" or "Balanced" or "FrameRate" or "Unknown")
                    line.Append($" {key}={Label(value)}");
            }
        }
        return line.ToString();
    }

    // Validate the complete on-disk grammar, including every optional token. Never export raw log files.
    internal static bool Valid(string line)
    {
        if (line.Length > 1536 || !line.StartsWith("v2 utc=", StringComparison.Ordinal)) return false;
        var tokens = line.Split(' ');
        if (tokens.Length is < 7 or > 32) return false;
        for (int i = 1; i < tokens.Length; i++)
        {
            int eq = tokens[i].IndexOf('=');
            if (eq <= 0) return false;
            var key = tokens[i][..eq];
            var value = tokens[i][(eq + 1)..];
            if (!(key switch
            {
                "module" or "event" or "caller" or "entry" or "entryModule" or "exception" or "path" or "prevPath" or "quality" or "backend" => Labels.Contains(value),
                "session" or "opId" or "vmId" or "deviceId" or "nicId" or "switchId" or "diskId" => value.Length == 32 && value.All(char.IsAsciiHexDigit),
                "hr" or "lastHr" or "hresult" or "codecs" or "code" => value.Length == 10 && value.StartsWith("0x", StringComparison.Ordinal) && value[2..].All(char.IsAsciiHexDigit),
                "pid" or "utc" or "level" or "errorCode" or "errorKind" or "errorSource" or "diagnostic" or "state" or
                    "value" or "elapsedUs" or "elapsedMs" or "timeoutMs" or "id" or "count" or "attempt" or "mode" =>
                    long.TryParse(value, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out long n)
                    && n.ToString(CultureInfo.InvariantCulture) == value,
                _ => false
            })) return false;
        }
        return true;
    }
}
