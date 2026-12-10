using ExHyperV.Services;

namespace ExHyperV.App.UI.Shared;

internal static class NetworkAddressUtility
{
    internal static string? NormalizeStaticMac(string text) => VmNetworkService.NormalizeStaticMac(text);
}
