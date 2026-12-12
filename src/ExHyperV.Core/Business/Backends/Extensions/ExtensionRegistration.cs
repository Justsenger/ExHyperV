using System.Security.Principal;

namespace ExHyperV.Extensions;

internal sealed record ExtensionEndpoint(string Pipe, SecurityIdentifier Sid, string Thumbprint, bool ProtectedPath);

internal enum ExtensionSlotSource
{
    LegacyExternal = 0,
    MultiSlot = 1,
    Merged = 2
}

internal enum ExtensionSlotStatus
{
    Valid = 0,
    Conflict = 1,
    Invalid = 2
}

internal sealed record ExtensionRawRegistration(
    string SlotId,
    string? PipeName,
    string? ServiceName,
    string? ServiceSid,
    string? SignerThumbprint,
    bool ProtectedPath,
    string? ProtocolFamily,
    IReadOnlyList<string>? Capabilities,
    bool Malformed = false);

internal sealed record ExtensionSlotRegistration(
    string SlotId,
    ExtensionEndpoint? Endpoint,
    string ProtocolFamily,
    IReadOnlyList<string> Capabilities,
    ExtensionSlotSource Source,
    ExtensionSlotStatus Status,
    string DiagnosticId);

internal enum ExtensionCapabilityLookupStatus
{
    Resolved = 0,
    NotFound = 1,
    Ambiguous = 2
}

internal sealed record ExtensionCapabilityLookup(
    ExtensionCapabilityLookupStatus Status,
    ExtensionSlotRegistration? Slot,
    IReadOnlyList<ExtensionSlotRegistration> Candidates);
