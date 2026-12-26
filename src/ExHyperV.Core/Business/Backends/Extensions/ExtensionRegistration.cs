using System.Security.Principal;

namespace ExHyperV.Extensions;

internal sealed record ExtensionEndpoint(string Pipe, SecurityIdentifier Sid, string Thumbprint, bool ProtectedPath);

internal enum ExtensionSlotStatus { Valid, Invalid, Conflict }

internal sealed record ExtensionRawRegistration(
    string SlotId, string? PipeName, string? ServiceName, string? ServiceSid,
    string? SignerThumbprint, bool ProtectedPath, bool Malformed = false,
    string? DirectoryImage = null, string? DirectorySha256 = null,
    string? GuestToolsIsoPath = null, string? GuestToolsIsoSha256 = null);

internal sealed record ExtensionDirectoryFile(string Image, string Thumbprint, string Digest);

internal sealed record ExtensionGuestToolsIso(string Path, string Sha256);

internal sealed record ExtensionSlotRegistration(
    string SlotId, ExtensionEndpoint? Endpoint, ExtensionSlotStatus Status, string? DiagnosticId,
    ExtensionDirectoryFile? DirectoryFile = null,
    ExtensionGuestToolsIso? GuestToolsIso = null);

internal static class ExtensionFeatures
{
    internal const string ConsoleSlot = "console";
    internal const string Session = "console.session";
    internal const string Usb = "device.usb";
    internal const string Camera = "device.camera";
    internal const string GpuQuotaSlot = "gpu-quota";
    internal const string ComputeQuota = "gpu.compute-quota";
    internal const string MemoryQuota = "gpu.memory-quota";
    internal const string GpuCountersSlot = "gpu-counters";
    internal const string LegacyGpuCounters = "gpu.legacy-counters";
    internal static string? Owner(string capability) => capability switch
    {
        Session or Usb or Camera => ConsoleSlot,
        ComputeQuota or MemoryQuota => GpuQuotaSlot,
        LegacyGpuCounters => GpuCountersSlot,
        _ => null
    };
}
