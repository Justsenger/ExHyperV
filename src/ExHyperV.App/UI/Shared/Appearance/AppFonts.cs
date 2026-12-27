
using Microsoft.UI.Xaml.Media;

namespace ExHyperV.App.UI.Shared.Appearance;

internal static class AppFonts
{
    internal const string SegoeName = "Segoe Fluent Icons";
    internal const string SegoeFallbackName = "Segoe Fluent Icons, Segoe MDL2 Assets";
    internal const string FluentSystemName = "ms-appx:///Assets/Fonts/FluentSystemIcons-Regular.ttf#FluentSystemIcons-Regular";
    internal const string FluentFilledName = "ms-appx:///Assets/Fonts/FluentSystemIcons-Filled.ttf#FluentSystemIcons-Filled";
    internal static readonly bool HasSegoeFluent = OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000);
    internal static string MemoryGlyph => HasSegoeFluent ? "\uEEA0" : "\uE950";
    internal static string GpuGlyph => OperatingSystem.IsWindowsVersionAtLeast(10, 0, 19041) ? "\uF211" : "\uE950";
    internal static string DocsGlyph => OperatingSystem.IsWindowsVersionAtLeast(10, 0, 19041) ? "\uE736" : "\uE82D";
    internal static string ComputeAcceleratorGlyph => HasSegoeFluent ? "\uEEA1" : "\uE950";
    internal static string HidePreviewGlyph => HasSegoeFluent ? "\uED1A" : "\uE890";
    internal static readonly FontFamily SegoeFluent = new(SegoeFallbackName);
    internal static readonly FontFamily FluentSystem = new(FluentSystemName);
    internal static readonly FontFamily FluentFilled = new(FluentFilledName);
    internal static readonly FontFamily Monospace = new("Consolas");

    internal static FontFamily Resolve(string name) => name switch
    {
        SegoeName or SegoeFallbackName => SegoeFluent,
        FluentSystemName => FluentSystem,
        FluentFilledName => FluentFilled,
        "Consolas" => Monospace,
        _ => new FontFamily(name)
    };
}
