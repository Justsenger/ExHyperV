using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.Principal;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;

namespace ExHyperV.Extensions;

internal partial class ExtensionSlotDiscovery
{
    internal const string MultiSlotRootSubkey = @"SOFTWARE\ExHyperV\Extensions";
    internal const string PipePrefix = @"\\.\pipe\";
    internal const string InvalidDiagnostic = "EXT-TRUST-01";
    internal const string ConflictDiagnostic = "EXT-TRUST-03";
    internal const int MaxSlots = 32;
    internal const int MaxSlotIdLength = 64;
    internal const int MaxCapabilitiesPerSlot = 32;
    internal const int MaxCapabilityLength = 64;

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

    internal static bool IsValidCapability(string? capability)
    {
        if (capability is not { Length: >= 3 and <= MaxCapabilityLength }) return false;
        if (capability.StartsWith('.') || capability.EndsWith('.') || capability.Contains("..", StringComparison.Ordinal))
            return false;
        var segments = capability.Split('.');
        if (segments.Length < 2) return false;
        return segments.All(seg => seg.Length > 0 && seg.All(c => char.IsAsciiLetterLower(c) || char.IsAsciiDigit(c) || c is '-' or '_'));
    }

    internal static IReadOnlyList<ExtensionSlotRegistration> Resolve(IReadOnlyList<ExtensionRawRegistration> slots)
    {
        if (slots.Count > MaxSlots) throw new InvalidDataException(InvalidDiagnostic);
        var entries = new Dictionary<string, ExtensionSlotRegistration>(StringComparer.OrdinalIgnoreCase);
        foreach (var raw in slots)
        {
            string slot = raw.SlotId.ToLowerInvariant();
            if (entries.ContainsKey(slot))
            {
                entries[slot] = new(slot, null, ExtensionSlotStatus.Conflict, ConflictDiagnostic);
                continue;
            }
            try
            {
                if (raw.Malformed || !IsValidSlotId(slot)) throw Invalid();
                if (raw.DirectoryImage != null || raw.DirectorySha256 != null)
                {
                    // A passive directory entry is never a console endpoint or a command line.
                    if (slot == ExtensionFeatures.ConsoleSlot || raw.PipeName != null || raw.ServiceName != null ||
                        raw.ServiceSid != null || !raw.ProtectedPath ||
                        raw.SignerThumbprint is not { Length: 64 } signer || !signer.All(char.IsAsciiHexDigit) ||
                        raw.DirectorySha256 is not { Length: 64 } digest || !digest.All(char.IsAsciiHexDigit) ||
                        raw.DirectoryImage is not { Length: > 3 and <= 1024 } image ||
                        !char.IsAsciiLetter(image[0]) || image[1] != ':' || image[2] != '\\' ||
                        image.AsSpan(2).Contains(':') || image.Any(char.IsControl) || image.Contains('/') ||
                        !image.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ||
                        !Path.GetFullPath(image).Equals(image, StringComparison.OrdinalIgnoreCase) ||
                        !ExtensionTrust.IsProtected(image)) throw Invalid();
                    entries.Add(slot, new(slot, null, ExtensionSlotStatus.Valid, null,
                        new(image, signer.ToUpperInvariant(), digest.ToUpperInvariant())));
                    continue;
                }
                var endpoint = ValidateEndpoint(raw.PipeName, raw.ServiceName, raw.ServiceSid, raw.SignerThumbprint, raw.ProtectedPath);
                ExtensionGuestToolsIso? guestIso = ValidateOptionalGuestToolsIso(raw.GuestToolsIsoPath, raw.GuestToolsIsoSha256);
                entries.Add(slot, new(slot, endpoint, ExtensionSlotStatus.Valid, null, GuestToolsIso: guestIso));
            }
            catch (Exception error) when (error is UnauthorizedAccessException or ArgumentException or NotSupportedException or PathTooLongException)
            {
                entries.Add(slot, new(slot, null, ExtensionSlotStatus.Invalid, InvalidDiagnostic));
            }
        }
        var duplicates = entries.Values.Where(s => s.Endpoint != null)
            .GroupBy(s => s.Endpoint!.Pipe, StringComparer.OrdinalIgnoreCase)
            .Where(g => g.Count() > 1).SelectMany(g => g).ToArray();
        foreach (var entry in duplicates)
            entries[entry.SlotId] = new(entry.SlotId, null, ExtensionSlotStatus.Conflict, ConflictDiagnostic);
        return entries.Values.OrderBy(s => s.SlotId, StringComparer.Ordinal).ToArray();
    }

    internal static ExtensionGuestToolsIso? ValidateOptionalGuestToolsIso(string? isoPath, string? isoSha256)
    {
        if (string.IsNullOrWhiteSpace(isoPath) || string.IsNullOrWhiteSpace(isoSha256))
            return null;
        if (isoSha256.Length != 64 || !isoSha256.All(char.IsAsciiHexDigit))
            return null;
        if (!ExtensionTrust.IsProtectedGuestIsoPath(isoPath))
            return null;
        return new(isoPath, isoSha256.ToUpperInvariant());
    }

    internal virtual ExtensionGuestToolsIso? FindGuestToolsIso(string slotId = ExtensionFeatures.ConsoleSlot) =>
        Discover().FirstOrDefault(s =>
            s.Status == ExtensionSlotStatus.Valid &&
            string.Equals(s.SlotId, slotId, StringComparison.OrdinalIgnoreCase))?.GuestToolsIso;

    internal virtual byte[] ReadDirectory(ExtensionDirectoryFile file) => ExtensionTrust.ReadDirectory(file);

    internal virtual IReadOnlyList<ExtensionSlotRegistration> Discover()
    {
        using var hive = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
        using var root = hive.OpenSubKey(MultiSlotRootSubkey, writable: false);
        if (root == null) return [];
        var slots = new List<ExtensionRawRegistration>();
        foreach (var subName in root.GetSubKeyNames().Take(MaxSlots + 1))
        {
            var raw = ReadRegistrationKey(root, subName);
            if (raw != null) slots.Add(raw);
        }
        return Resolve(slots);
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

    private static ExtensionRawRegistration? ReadRegistrationKey(RegistryKey hive, string slotId)
    {
        try
        {
            using var key = hive.OpenSubKey(slotId, writable: false);
            if (key == null) return null;
            var names = key.GetValueNames().ToHashSet(StringComparer.OrdinalIgnoreCase);
            string? ReadString(string name) => !names.Contains(name) ? null : key.GetValueKind(name) == RegistryValueKind.String
                ? (string?)key.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames) : throw Invalid();

            const string policy = "AllowProtectedSystemPathOnly";
            bool protect = !names.Contains(policy) || (key.GetValueKind(policy) == RegistryValueKind.DWord
                ? key.GetValue(policy) switch { 1 => true, 0 => false, _ => throw Invalid() } : throw Invalid());

            return new(slotId, ReadString("PipeName"), ReadString("ServiceName"), ReadString("ServiceSid"),
                ReadString("SignerThumbprint"), protect, DirectoryImage: ReadString("DirectoryImage"),
                DirectorySha256: ReadString("DirectorySha256"),
                GuestToolsIsoPath: ReadString("GuestToolsIsoPath"),
                GuestToolsIsoSha256: ReadString("GuestToolsIsoSha256"));
        }
        catch (Exception)
        {
            return new(slotId, null, null, null, null, true, Malformed: true);
        }
    }

    private static UnauthorizedAccessException Invalid() => new(InvalidDiagnostic);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("kernel32.dll", StringMarshalling = StringMarshalling.Utf16, SetLastError = true)]
    private static partial SafePipeHandle CreateFileW(string path, uint access, uint share, nint security, uint creation, uint flags, nint template);
}
