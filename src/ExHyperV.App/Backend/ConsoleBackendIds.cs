using ExHyperV.Services;

namespace ExHyperV.App.Backend;

internal static class ConsoleBackendIds
{
    internal const string RdpBasic = ConsoleService.RdpBasicBackendId;
    internal const string RdpEnhanced = ConsoleService.RdpEnhancedBackendId;
    internal const string External = "External";

    internal static string? SanitizeDiagnostic(string? id) => id is { Length: > 0 and <= 32 }
        && id.All(c => char.IsAsciiLetterOrDigit(c) || c == '-') ? id : null;

    internal static bool IsExtensionReady(ConsoleExtensionSnapshot snapshot) => snapshot.Control.CanView &&
        (snapshot.Granted & snapshot.Supported).HasFlag(ConsoleCapabilities.Video) &&
        snapshot.Host.Code == ConsoleExtensionStateCode.Ready && snapshot.Authorization.Code == ConsoleExtensionStateCode.Ready &&
        snapshot.Guest.Code == ConsoleExtensionStateCode.Ready;
}
