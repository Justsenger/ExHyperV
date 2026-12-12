using System.IO.Pipes;
using System.Security.Principal;
using ExHyperV.Extensions;
using Microsoft.Win32.SafeHandles;
using System.Runtime.InteropServices;

namespace ExHyperV.ConsoleIpc;

internal sealed record ConsoleIpcEndpoint(string Pipe, SecurityIdentifier Sid, string Thumbprint, bool ProtectedPath);

internal class ConsoleIpcDiscovery(ExtensionSlotDiscovery? catalog = null)
{
    private readonly ExtensionSlotDiscovery slots = catalog ?? new();

    internal static ConsoleIpcEndpoint Validate(string? pipe, string? service, string? sid, string? thumbprint, bool protectedPath)
    {
        var ep = ExtensionSlotDiscovery.ValidateEndpoint(pipe, service, sid, thumbprint, protectedPath);
        return new(ep.Pipe, ep.Sid, ep.Thumbprint, ep.ProtectedPath);
    }

    internal virtual ConsoleIpcEndpoint? Find()
    {
        ExtensionSlotRegistration? external;
        try
        {
            external = slots.Discover().SingleOrDefault(s =>
                s.SlotId.Equals(ExtensionSlotDiscovery.LegacyExternalSlotId, StringComparison.OrdinalIgnoreCase));
        }
        catch (Exception) { throw Invalid(); }
        if (external == null) return null;
        if (external.Status != ExtensionSlotStatus.Valid || external.Endpoint is not { } ep)
            throw new UnauthorizedAccessException(external.DiagnosticId);

        // A merged registration still supports the original console handshake.
        if (external.Source == ExtensionSlotSource.MultiSlot &&
            (external.ProtocolFamily != ExtensionSlotDiscovery.LegacyProtocolFamily ||
             !external.Capabilities.Contains("console.session", StringComparer.OrdinalIgnoreCase)))
            return null;
        return new(ep.Pipe, ep.Sid, ep.Thumbprint, ep.ProtectedPath);
    }

    private static UnauthorizedAccessException Invalid() => new("EXT-TRUST-01");

    internal virtual void Verify(SafePipeHandle pipe, ConsoleIpcEndpoint endpoint, long openedAfter) =>
        ConsoleIpcTrust.Verify(pipe, endpoint, openedAfter);

    internal virtual Stream Open()
    {
        var endpoint = Find() ?? throw new IOException("EXT-001");
        long deadline = Environment.TickCount64 + 300;
        while (true)
        {
            try { return Open(endpoint); }
            catch (PipeBusyException) when (Environment.TickCount64 < deadline) { Thread.Sleep(20); }
        }
    }

    private sealed class PipeBusyException() : IOException("EXT-001");

    private Stream Open(ConsoleIpcEndpoint endpoint)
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

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("kernel32.dll", ExactSpelling = true, CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafePipeHandle CreateFileW(string path, uint access, uint share, nint security, uint creation, uint flags, nint template);
}
