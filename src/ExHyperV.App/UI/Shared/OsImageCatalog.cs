using ExHyperV.Tools;

namespace ExHyperV.App.UI.Shared;

internal static class OsImageCatalog
{
    internal static IReadOnlyList<string> SupportedTypes => OsImages.SupportedTypes;
}
