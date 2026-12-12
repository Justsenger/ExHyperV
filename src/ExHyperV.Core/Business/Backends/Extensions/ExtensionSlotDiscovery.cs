using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.Principal;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;

namespace ExHyperV.Extensions;

internal class ExtensionSlotDiscovery
{
    internal const string LegacyExternalSlotId = "External";
    internal const string LegacyProtocolFamily = "console.ipc.v1";
    internal const string DefaultProtocolFamily = "extension.ipc.v2";
    internal const string LegacySubkey = @"SOFTWARE\ExHyperV\ConsoleExtensions\External";
    internal const string MultiSlotRootSubkey = @"SOFTWARE\ExHyperV\Extensions";
    internal const string PipePrefix = @"\\.\pipe\";
    internal const string InvalidDiagnostic = "EXT-TRUST-01";
    internal const string ConflictDiagnostic = "EXT-TRUST-03";
    internal const string ValidDiagnostic = "EXT-200";
    internal const int MaxSlots = 32;
    internal const int MaxSlotIdLength = 64;
    internal const int MaxCapabilitiesPerSlot = 32;
    internal const int MaxCapabilityLength = 64;
    internal const int MaxProtocolFamilyLength = 64;

    internal static readonly string[] LegacyDefaultCapabilities =
    [
        "console.session",
        "device.usb",
        "device.camera"
    ];

    internal static ExtensionEndpoint ValidateEndpoint(string? pipe, string? service, string? sid, string? thumbprint, bool protectedPath)
    {
        if (pipe?.StartsWith(PipePrefix, StringComparison.OrdinalIgnoreCase) == true)
            pipe = pipe[PipePrefix.Length..];
        if (pipe is not { Length: >= 1 and <= 240 }
            || pipe.Contains("..", StringComparison.Ordinal)
            || !pipe.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.')
            || pipe.Equals("anonymous", StringComparison.OrdinalIgnoreCase)
            || thumbprint is not { Length: 64 }
            || !thumbprint.All(char.IsAsciiHexDigit))
            throw Invalid();
        try
        {
            SecurityIdentifier? identity = null;
            if (sid != null)
            {
                if (!sid.StartsWith("S-1-5-", StringComparison.OrdinalIgnoreCase)) throw Invalid();
                identity = new SecurityIdentifier(sid);
            }
            if (service != null)
            {
                const string domain = @"NT SERVICE\";
                string name = service.StartsWith(domain, StringComparison.OrdinalIgnoreCase) ? service[domain.Length..] : service;
                if (name is not { Length: >= 1 and <= 256 } || name.Contains('\\') || name.Contains('/') || name.Any(char.IsControl))
                    throw Invalid();
                var resolved = (SecurityIdentifier)new NTAccount("NT SERVICE", name).Translate(typeof(SecurityIdentifier));
                if (identity != null && !identity.Equals(resolved)) throw Invalid();
                identity = resolved;
            }
            return new(PipePrefix + pipe, identity ?? throw Invalid(), thumbprint, protectedPath);
        }
        catch (Exception)
        {
            throw Invalid();
        }
    }

    internal static bool IsValidSlotId(string? slotId) =>
        slotId is { Length: >= 1 and <= MaxSlotIdLength }
        && !slotId.Contains("..", StringComparison.Ordinal)
        && !slotId.Equals("anonymous", StringComparison.OrdinalIgnoreCase)
        && slotId.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.');

    internal static bool IsValidProtocolFamily(string? family) =>
        family is { Length: >= 1 and <= MaxProtocolFamilyLength }
        && !family.StartsWith('.') && !family.EndsWith('.')
        && !family.Contains("..", StringComparison.Ordinal)
        && family.All(c => char.IsAsciiLetterLower(c) || char.IsAsciiDigit(c) || c is '.' or '-' or '_');

    internal static bool IsValidCapability(string? capability)
    {
        if (capability is not { Length: >= 3 and <= MaxCapabilityLength }) return false;
        if (capability.StartsWith('.') || capability.EndsWith('.') || capability.Contains("..", StringComparison.Ordinal))
            return false;
        var segments = capability.Split('.');
        if (segments.Length < 2) return false;
        return segments.All(seg => seg.Length > 0 && seg.All(c => char.IsAsciiLetterLower(c) || char.IsAsciiDigit(c) || c is '-' or '_'));
    }

    internal static bool EndpointsMatch(ExtensionEndpoint left, ExtensionEndpoint right) =>
        StringComparer.OrdinalIgnoreCase.Equals(left.Pipe, right.Pipe)
        && left.Sid.Equals(right.Sid)
        && StringComparer.OrdinalIgnoreCase.Equals(left.Thumbprint, right.Thumbprint)
        && left.ProtectedPath == right.ProtectedPath;

    internal static IReadOnlyList<ExtensionSlotRegistration> Resolve(
        ExtensionRawRegistration? legacy,
        IReadOnlyList<ExtensionRawRegistration> multiSlots)
    {
        var results = new List<ExtensionSlotRegistration>();
        var slotMap = new Dictionary<string, ExtensionSlotRegistration>(StringComparer.OrdinalIgnoreCase);

        ExtensionSlotRegistration? legacySlot = legacy == null ? null : ValidateSingle(legacy, ExtensionSlotSource.LegacyExternal);

        int processed = 0;
        foreach (var raw in multiSlots)
        {
            if (processed >= MaxSlots) break;
            processed++;

            var validated = ValidateSingle(raw, ExtensionSlotSource.MultiSlot);
            if (slotMap.ContainsKey(validated.SlotId))
            {
                slotMap[validated.SlotId] = Conflict(validated.SlotId, ExtensionSlotSource.MultiSlot);
                continue;
            }
            slotMap[validated.SlotId] = validated;
        }

        if (legacySlot != null)
        {
            if (slotMap.TryGetValue(LegacyExternalSlotId, out var existing))
            {
                if (legacySlot.Status == ExtensionSlotStatus.Valid
                    && existing.Status == ExtensionSlotStatus.Valid
                    && legacySlot.Endpoint != null
                    && existing.Endpoint != null
                    && EndpointsMatch(legacySlot.Endpoint, existing.Endpoint))
                {
                    var mergedCapabilities = existing.Capabilities
                        .Concat(legacySlot.Capabilities)
                        .Distinct(StringComparer.OrdinalIgnoreCase)
                        .ToArray();
                    slotMap[LegacyExternalSlotId] = existing with
                    {
                        Source = ExtensionSlotSource.Merged,
                        Capabilities = mergedCapabilities
                    };
                }
                else
                {
                    // Never fall back to a weaker policy when legacy and multi-slot definitions disagree or fail validation.
                    slotMap[LegacyExternalSlotId] = Conflict(LegacyExternalSlotId, ExtensionSlotSource.Merged);
                }
            }
            else
            {
                slotMap[LegacyExternalSlotId] = legacySlot;
            }
        }

        // Detect duplicate named pipe endpoints claimed by distinct valid slots.
        var pipeGroups = slotMap.Values
            .Where(s => s.Status == ExtensionSlotStatus.Valid && s.Endpoint != null)
            .GroupBy(s => s.Endpoint!.Pipe, StringComparer.OrdinalIgnoreCase);

        foreach (var group in pipeGroups)
        {
            var members = group.ToList();
            if (members.Count <= 1) continue;
            foreach (var member in members)
            {
                slotMap[member.SlotId] = Conflict(member.SlotId, member.Source);
            }
        }

        results.AddRange(slotMap.Values.OrderBy(s => s.SlotId, StringComparer.OrdinalIgnoreCase));
        return results;
    }

    internal static ExtensionCapabilityLookup FindByCapability(
        IReadOnlyList<ExtensionSlotRegistration> slots,
        string capability,
        string? explicitSlotId = null)
    {
        if (!IsValidCapability(capability))
            return new(ExtensionCapabilityLookupStatus.NotFound, null, []);

        var matching = slots
            .Where(s => s.Status == ExtensionSlotStatus.Valid
                && s.Capabilities.Contains(capability, StringComparer.OrdinalIgnoreCase))
            .ToArray();

        if (!string.IsNullOrWhiteSpace(explicitSlotId))
        {
            var bound = matching.FirstOrDefault(s => s.SlotId.Equals(explicitSlotId, StringComparison.OrdinalIgnoreCase));
            return bound != null
                ? new(ExtensionCapabilityLookupStatus.Resolved, bound, matching)
                : new(ExtensionCapabilityLookupStatus.NotFound, null, matching);
        }

        return matching.Length switch
        {
            0 => new(ExtensionCapabilityLookupStatus.NotFound, null, []),
            1 => new(ExtensionCapabilityLookupStatus.Resolved, matching[0], matching),
            _ => new(ExtensionCapabilityLookupStatus.Ambiguous, null, matching)
        };
    }

    internal virtual IReadOnlyList<ExtensionSlotRegistration> Discover()
    {
        using var hive = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
        ExtensionRawRegistration? legacy = ReadRegistrationKey(hive, LegacySubkey, LegacyExternalSlotId, isLegacy: true);

        var multiSlots = new List<ExtensionRawRegistration>();
        using var root = hive.OpenSubKey(MultiSlotRootSubkey, writable: false);
        if (root != null)
        {
            // Never drop the reserved slot from conflict checks when the catalog is full.
            foreach (var subName in root.GetSubKeyNames()
                .OrderByDescending(n => n.Equals(LegacyExternalSlotId, StringComparison.OrdinalIgnoreCase))
                .ThenBy(n => n, StringComparer.OrdinalIgnoreCase).Take(MaxSlots))
            {
                var raw = ReadRegistrationKey(hive, $"{MultiSlotRootSubkey}\\{subName}", subName, isLegacy: false);
                if (raw != null) multiSlots.Add(raw);
            }
        }

        return Resolve(legacy, multiSlots);
    }

    internal virtual void Verify(SafePipeHandle pipe, ExtensionEndpoint endpoint, long openedAfter) =>
        ExtensionTrust.Verify(pipe, endpoint, openedAfter);

    internal virtual Stream Open(ExtensionEndpoint endpoint)
    {
        long deadline = Environment.TickCount64 + 300;
        while (true)
        {
            try { return OpenOnce(endpoint); }
            catch (PipeBusyException) when (Environment.TickCount64 < deadline) { Thread.Sleep(20); }
        }
    }

    private sealed class PipeBusyException() : IOException("EXT-001");

    private Stream OpenOnce(ExtensionEndpoint endpoint)
    {
        long before = DateTime.UtcNow.ToFileTimeUtc();
        // FILE_READ_DATA | FILE_WRITE_DATA | FILE_READ_ATTRIBUTES | SYNCHRONIZE.
        var pipe = CreateFileW(endpoint.Pipe, 0x100083, 0, 0, 3, 0x40110000, 0);
        try
        {
            if (pipe.IsInvalid)
            {
                int error = Marshal.GetLastWin32Error();
                if (error == 231) throw new PipeBusyException();
                if (error == 5) throw new UnauthorizedAccessException("EXT-TRUST-02");
                if (error is 87 or 123 or 206) throw Invalid();
                throw new IOException("EXT-001");
            }
            Verify(pipe, endpoint, before);
            return new NamedPipeClientStream(PipeDirection.InOut, true, pipe);
        }
        catch { pipe.Dispose(); throw; }
    }

    private static ExtensionRawRegistration? ReadRegistrationKey(RegistryKey hive, string subkey, string slotId, bool isLegacy)
    {
        try
        {
            using var key = hive.OpenSubKey(subkey, writable: false);
            if (key == null) return null;
            var names = key.GetValueNames().ToHashSet(StringComparer.OrdinalIgnoreCase);
            string? ReadString(string name) => !names.Contains(name) ? null : key.GetValueKind(name) == RegistryValueKind.String
                ? (string?)key.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames) : throw Invalid();

            const string policy = "AllowProtectedSystemPathOnly";
            bool protect = !names.Contains(policy) || (key.GetValueKind(policy) == RegistryValueKind.DWord
                ? key.GetValue(policy) switch { 1 => true, 0 => false, _ => throw Invalid() } : throw Invalid());

            string? protocolFamily = isLegacy ? LegacyProtocolFamily : ReadString("ProtocolFamily");
            IReadOnlyList<string>? capabilities = isLegacy ? LegacyDefaultCapabilities : ReadCapabilities(key, names);

            return new(slotId, ReadString("PipeName"), ReadString("ServiceName"), ReadString("ServiceSid"),
                ReadString("SignerThumbprint"), protect, protocolFamily, capabilities, Malformed: false);
        }
        catch (Exception)
        {
            return new(slotId, null, null, null, null, true, isLegacy ? LegacyProtocolFamily : null, null, Malformed: true);
        }
    }

    private static IReadOnlyList<string>? ReadCapabilities(RegistryKey key, HashSet<string> names)
    {
        const string capName = "Capabilities";
        if (!names.Contains(capName)) return null;
        var kind = key.GetValueKind(capName);
        if (kind == RegistryValueKind.MultiString)
        {
            var arr = key.GetValue(capName, null, RegistryValueOptions.DoNotExpandEnvironmentNames) as string[]
                ?? throw Invalid();
            return arr;
        }
        if (kind == RegistryValueKind.String)
        {
            var raw = (string?)key.GetValue(capName, null, RegistryValueOptions.DoNotExpandEnvironmentNames) ?? "";
            return raw.Split([',', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        }
        throw Invalid();
    }

    private static ExtensionSlotRegistration ValidateSingle(ExtensionRawRegistration raw, ExtensionSlotSource source)
    {
        string safeSlotId = string.IsNullOrWhiteSpace(raw.SlotId) ? "invalid" : raw.SlotId;
        if (raw.Malformed || !IsValidSlotId(raw.SlotId))
            return InvalidSlot(safeSlotId, source);

        string family = string.IsNullOrWhiteSpace(raw.ProtocolFamily)
            ? (source == ExtensionSlotSource.LegacyExternal ? LegacyProtocolFamily : DefaultProtocolFamily)
            : raw.ProtocolFamily.Trim();
        if (!IsValidProtocolFamily(family))
            return InvalidSlot(raw.SlotId, source);

        var caps = new List<string>();
        if (raw.Capabilities != null)
        {
            if (raw.Capabilities.Count > MaxCapabilitiesPerSlot)
                return InvalidSlot(raw.SlotId, source);
            foreach (var cap in raw.Capabilities)
            {
                string trimmed = (cap ?? "").Trim();
                if (!IsValidCapability(trimmed))
                    return InvalidSlot(raw.SlotId, source);
                if (!caps.Contains(trimmed, StringComparer.OrdinalIgnoreCase))
                    caps.Add(trimmed);
            }
        }
        else if (source == ExtensionSlotSource.LegacyExternal)
        {
            caps.AddRange(LegacyDefaultCapabilities);
        }

        try
        {
            var endpoint = ValidateEndpoint(raw.PipeName, raw.ServiceName, raw.ServiceSid, raw.SignerThumbprint, raw.ProtectedPath);
            return new(raw.SlotId, endpoint, family, caps, source, ExtensionSlotStatus.Valid, ValidDiagnostic);
        }
        catch (UnauthorizedAccessException)
        {
            return InvalidSlot(raw.SlotId, source);
        }
    }

    private static ExtensionSlotRegistration InvalidSlot(string slotId, ExtensionSlotSource source) =>
        new(slotId, null, "", [], source, ExtensionSlotStatus.Invalid, InvalidDiagnostic);

    private static ExtensionSlotRegistration Conflict(string slotId, ExtensionSlotSource source) =>
        new(slotId, null, "", [], source, ExtensionSlotStatus.Conflict, ConflictDiagnostic);

    private static UnauthorizedAccessException Invalid() => new(InvalidDiagnostic);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("kernel32.dll", ExactSpelling = true, CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafePipeHandle CreateFileW(string path, uint access, uint share, nint security, uint creation, uint flags, nint template);
}
