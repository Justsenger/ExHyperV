using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Markup;
using Microsoft.UI.Xaml.Media;

namespace ExHyperV.App.UI.Shared.Appearance;

internal static class AppVectorIcons
{
    /// <summary>
    /// 4 号张量六边核 NPU 图标（24x24 纯填充 Nonzero 路径，对齐 Windows 11 Fluent 1.5px 线宽）。
    /// </summary>
    public const string NpuGeometryMarkup =
        "F1 M 7.00 3.75 H 17.00 A 3.25 3.25 0 0 1 20.25 7.00 V 17.00 A 3.25 3.25 0 0 1 17.00 20.25 H 7.00 A 3.25 3.25 0 0 1 3.75 17.00 V 7.00 A 3.25 3.25 0 0 1 7.00 3.75 Z " +
        "M 7.00 5.25 A 1.75 1.75 0 0 0 5.25 7.00 V 17.00 A 1.75 1.75 0 0 0 7.00 18.75 H 17.00 A 1.75 1.75 0 0 0 18.75 17.00 V 7.00 A 1.75 1.75 0 0 0 17.00 5.25 Z " +
        "M 9.25 1.75 L 9.25 4.40 A 0.75 0.75 0 0 1 7.75 4.40 L 7.75 1.75 A 0.75 0.75 0 0 1 9.25 1.75 Z " +
        "M 9.25 19.60 L 9.25 22.25 A 0.75 0.75 0 0 1 7.75 22.25 L 7.75 19.60 A 0.75 0.75 0 0 1 9.25 19.60 Z " +
        "M 1.75 7.75 L 4.40 7.75 A 0.75 0.75 0 0 1 4.40 9.25 L 1.75 9.25 A 0.75 0.75 0 0 1 1.75 7.75 Z " +
        "M 19.60 7.75 L 22.25 7.75 A 0.75 0.75 0 0 1 22.25 9.25 L 19.60 9.25 A 0.75 0.75 0 0 1 19.60 7.75 Z " +
        "M 12.75 1.75 L 12.75 4.40 A 0.75 0.75 0 0 1 11.25 4.40 L 11.25 1.75 A 0.75 0.75 0 0 1 12.75 1.75 Z " +
        "M 12.75 19.60 L 12.75 22.25 A 0.75 0.75 0 0 1 11.25 22.25 L 11.25 19.60 A 0.75 0.75 0 0 1 12.75 19.60 Z " +
        "M 1.75 11.25 L 4.40 11.25 A 0.75 0.75 0 0 1 4.40 12.75 L 1.75 12.75 A 0.75 0.75 0 0 1 1.75 11.25 Z " +
        "M 19.60 11.25 L 22.25 11.25 A 0.75 0.75 0 0 1 22.25 12.75 L 19.60 12.75 A 0.75 0.75 0 0 1 19.60 11.25 Z " +
        "M 16.25 1.75 L 16.25 4.40 A 0.75 0.75 0 0 1 14.75 4.40 L 14.75 1.75 A 0.75 0.75 0 0 1 16.25 1.75 Z " +
        "M 16.25 19.60 L 16.25 22.25 A 0.75 0.75 0 0 1 14.75 22.25 L 14.75 19.60 A 0.75 0.75 0 0 1 16.25 19.60 Z " +
        "M 1.75 14.75 L 4.40 14.75 A 0.75 0.75 0 0 1 4.40 16.25 L 1.75 16.25 A 0.75 0.75 0 0 1 1.75 14.75 Z " +
        "M 19.60 14.75 L 22.25 14.75 A 0.75 0.75 0 0 1 22.25 16.25 L 19.60 16.25 A 0.75 0.75 0 0 1 19.60 14.75 Z " +
        "M 12.35 6.99 L 16.15 9.19 A 0.70 0.70 0 0 1 15.45 10.41 L 11.65 8.21 A 0.70 0.70 0 0 1 12.35 6.99 Z " +
        "M 16.50 9.80 L 16.50 14.20 A 0.70 0.70 0 0 1 15.10 14.20 L 15.10 9.80 A 0.70 0.70 0 0 1 16.50 9.80 Z " +
        "M 16.15 14.81 L 12.35 17.01 A 0.70 0.70 0 0 1 11.65 15.79 L 15.45 13.59 A 0.70 0.70 0 0 1 16.15 14.81 Z " +
        "M 11.65 17.01 L 7.85 14.81 A 0.70 0.70 0 0 1 8.55 13.59 L 12.35 15.79 A 0.70 0.70 0 0 1 11.65 17.01 Z " +
        "M 7.50 14.20 L 7.50 9.80 A 0.70 0.70 0 0 1 8.90 9.80 L 8.90 14.20 A 0.70 0.70 0 0 1 7.50 14.20 Z " +
        "M 7.85 9.19 L 11.65 6.99 A 0.70 0.70 0 0 1 12.35 8.21 L 8.55 10.41 A 0.70 0.70 0 0 1 7.85 9.19 Z " +
        "M 11.35 12.00 L 11.35 7.60 A 0.65 0.65 0 0 1 12.65 7.60 L 12.65 12.00 A 0.65 0.65 0 0 1 11.35 12.00 Z " +
        "M 12.33 11.44 L 16.13 13.64 A 0.65 0.65 0 0 1 15.47 14.76 L 11.67 12.56 A 0.65 0.65 0 0 1 12.33 11.44 Z " +
        "M 12.33 12.56 L 8.53 14.76 A 0.65 0.65 0 0 1 7.87 13.64 L 11.67 11.44 A 0.65 0.65 0 0 1 12.33 12.56 Z";

    /// <summary>
    /// 7 号固件主板代际图标（24x24 纯填充 Nonzero 路径，对齐 Windows 11 Fluent 1.6px 线宽）。
    /// </summary>
    public const string GenerationGeometryMarkup =
        "F1 " +
        // Outer rounded firmware board (CW)
        "M 6.00 3.70 H 18.00 A 3.30 3.30 0 0 1 21.30 7.00 V 15.00 A 3.30 3.30 0 0 1 18.00 18.30 H 6.00 A 3.30 3.30 0 0 1 2.70 15.00 V 7.00 A 3.30 3.30 0 0 1 6.00 3.70 Z " +
        // Outer board inner cutout (CCW)
        "M 6.00 5.30 A 1.70 1.70 0 0 0 4.30 7.00 V 15.00 A 1.70 1.70 0 0 0 6.00 16.70 H 18.00 A 1.70 1.70 0 0 0 19.70 15.00 V 7.00 A 1.70 1.70 0 0 0 18.00 5.30 Z " +
        // Bottom gold-finger pins (x = 8, 12, 16)
        "M 8.80 17.50 V 20.00 A 0.80 0.80 0 0 1 7.20 20.00 V 17.50 Z " +
        "M 12.80 17.50 V 20.00 A 0.80 0.80 0 0 1 11.20 20.00 V 17.50 Z " +
        "M 16.80 17.50 V 20.00 A 0.80 0.80 0 0 1 15.20 20.00 V 17.50 Z " +
        // Inner BIOS / UEFI chip square outer (CW)
        "M 8.30 7.70 H 11.20 A 1.60 1.60 0 0 1 12.80 9.30 V 12.20 A 1.60 1.60 0 0 1 11.20 13.80 H 8.30 A 1.60 1.60 0 0 1 6.70 12.20 V 9.30 A 1.60 1.60 0 0 1 8.30 7.70 Z " +
        // Inner chip cutout (CCW)
        "M 8.55 9.30 A 0.25 0.25 0 0 0 8.30 9.55 V 11.95 A 0.25 0.25 0 0 0 8.55 12.20 H 10.95 A 0.25 0.25 0 0 0 11.20 11.95 V 9.55 A 0.25 0.25 0 0 0 10.95 9.30 Z " +
        // Right circuit trace bars
        "M 15.00 8.20 H 17.00 A 0.80 0.80 0 0 1 17.00 9.80 H 15.00 A 0.80 0.80 0 0 1 15.00 8.20 Z " +
        "M 15.00 11.70 H 17.00 A 0.80 0.80 0 0 1 17.00 13.30 H 15.00 A 0.80 0.80 0 0 1 15.00 11.70 Z";

    public static PathIcon CreateNpuIcon(double size = 16, Brush? foreground = null)
        => CreatePathIcon(NpuGeometryMarkup, size, foreground);

    public static PathIcon CreateGenerationIcon(double size = 16, Brush? foreground = null)
        => CreatePathIcon(GenerationGeometryMarkup, size, foreground);

    private static PathIcon CreatePathIcon(string markup, double size, Brush? foreground)
    {
        var geometry = (Geometry)XamlBindingHelper.ConvertValue(typeof(Geometry), markup);
        double scale = size / 24.0;
        geometry.Transform = new ScaleTransform { ScaleX = scale, ScaleY = scale };
        var icon = new PathIcon
        {
            Data = geometry,
            Width = size,
            Height = size,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };
        if (foreground != null)
            icon.Foreground = foreground;
        return icon;
    }
}
