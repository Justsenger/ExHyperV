using System.Security.Principal;
using ExHyperV.Extensions;
using Microsoft.Win32.SafeHandles;

namespace ExHyperV.ConsoleIpc;

internal sealed record ConsoleIpcEndpoint(string Pipe, SecurityIdentifier Sid, string Thumbprint, bool ProtectedPath);

internal class ConsoleIpcDiscovery(ExtensionSlotDiscovery? catalog = null, string slotId = ExtensionFeatures.ConsoleSlot) : ExtensionSlotDiscovery
{
    private readonly ExtensionSlotDiscovery slots = catalog ?? new();

    internal string SlotId { get; } = slotId;
    internal ConsoleIpcEndpoint? ConnectedEndpoint { get; private set; }

    internal static ConsoleIpcEndpoint Validate(string? pipe, string? service, string? sid, string? thumbprint, bool protectedPath)
    {
        var ep = ExtensionSlotDiscovery.ValidateEndpoint(pipe, service, sid, thumbprint, protectedPath);
        return new(ep.Pipe, ep.Sid, ep.Thumbprint, ep.ProtectedPath);
    }

    internal virtual ConsoleIpcEndpoint? Find()
    {
        var slot = slots.Discover().SingleOrDefault(s => s.SlotId.Equals(SlotId, StringComparison.OrdinalIgnoreCase));
        if (slot == null) return null;
        if (slot.Status != ExtensionSlotStatus.Valid || slot.Endpoint is not { } ep)
            throw new UnauthorizedAccessException(slot.DiagnosticId);
        return new(ep.Pipe, ep.Sid, ep.Thumbprint, ep.ProtectedPath);
    }

    internal override void Verify(SafePipeHandle pipe, ExtensionEndpoint endpoint, long openedAfter) =>
        Verify(pipe, new ConsoleIpcEndpoint(endpoint.Pipe, endpoint.Sid, endpoint.Thumbprint, endpoint.ProtectedPath), openedAfter);

    internal virtual void Verify(SafePipeHandle pipe, ConsoleIpcEndpoint endpoint, long openedAfter) =>
        slots.Verify(pipe, new(endpoint.Pipe, endpoint.Sid, endpoint.Thumbprint, endpoint.ProtectedPath), openedAfter);

    internal sealed class MissingRegistrationException() : IOException("EXT-001");

    internal virtual Stream Open()
    {
        var endpoint = Find() ?? throw new MissingRegistrationException();
        var stream = base.Open(new(endpoint.Pipe, endpoint.Sid, endpoint.Thumbprint, endpoint.ProtectedPath));
        ConnectedEndpoint = endpoint;
        return stream;
    }
}
