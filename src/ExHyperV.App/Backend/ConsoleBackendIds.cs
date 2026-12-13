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
        snapshot.Guest.Code == ConsoleExtensionStateCode.Ready && snapshot.Transport.Code == ConsoleExtensionStateCode.Ready;

    internal static bool CanSelectExtension(bool registered, ConsoleExtensionSnapshot snapshot, out string? reasonKey)
    {
        if (!registered)
        {
            reasonKey = "Console_ExternalExtensionRequired";
            return false;
        }
        if (snapshot.Host.Code != ConsoleExtensionStateCode.Ready)
        {
            reasonKey = snapshot.Host.Code switch
            {
                ConsoleExtensionStateCode.AccessDenied => "Console_ExternalViewDenied",
                ConsoleExtensionStateCode.Incompatible => "Extreme_ExtensionIncompatible",
                ConsoleExtensionStateCode.Missing => "Console_ExternalExtensionRequired",
                _ => "Console_ExternalUnavailable"
            };
            return false;
        }
        if (snapshot.Authorization.Code != ConsoleExtensionStateCode.Ready)
        {
            reasonKey = "Console_ExternalViewDenied";
            return false;
        }
        if (!IsExtensionReady(snapshot))
        {
            reasonKey = "Console_EnhancedGuestUnavailable";
            return false;
        }
        reasonKey = null;
        return true;
    }
}
