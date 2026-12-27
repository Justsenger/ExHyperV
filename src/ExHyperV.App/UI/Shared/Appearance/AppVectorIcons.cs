using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Markup;
using Microsoft.UI.Xaml.Media;

namespace ExHyperV.App.UI.Shared.Appearance;

internal static class AppVectorIcons
{
    /// <summary>
    /// 星芒 NPU 图标（24x24，1.55px 描边转为非零填充，与 WoW 的 NPU_ICON_SVG_PATH 一致）。
    /// </summary>
    public const string NpuGeometryMarkup =
        "F1 M7 3.225 H17 A3.775 3.775 0 0 1 20.775 7 V17 A3.775 3.775 0 0 1 17 20.775 H7 A3.775 3.775 0 0 1 3.225 17 V7 A3.775 3.775 0 0 1 7 3.225 Z " +
        "M7 4.775 A2.225 2.225 0 0 0 4.775 7 V17 A2.225 2.225 0 0 0 7 19.225 H17 A2.225 2.225 0 0 0 19.225 17 V7 A2.225 2.225 0 0 0 17 4.775 Z " +
        "M8.225 4 L8.225 2 A0.775 0.775 0 0 1 9.775 2 L9.775 4 Z M14.225 4 L14.225 2 A0.775 0.775 0 0 1 15.775 2 L15.775 4 Z " +
        "M20 8.225 L22 8.225 A0.775 0.775 0 0 1 22 9.775 L20 9.775 Z M20 14.225 L22 14.225 A0.775 0.775 0 0 1 22 15.775 L20 15.775 Z " +
        "M15.775 20 L15.775 22 A0.775 0.775 0 0 1 14.225 22 L14.225 20 Z M9.775 20 L9.775 22 A0.775 0.775 0 0 1 8.225 22 L8.225 20 Z " +
        "M4 15.775 L2 15.775 A0.775 0.775 0 0 1 2 14.225 L4 14.225 Z M4 9.775 L2 9.775 A0.775 0.775 0 0 1 2 8.225 L4 8.225 Z " +
        "M12.765 6.875 C12.979 8.188 13.446 9.15 14.148 9.852 C14.85 10.554 15.812 11.021 17.125 11.235 A0.775 0.775 0 0 1 17.125 12.765 C15.812 12.979 14.85 13.446 14.148 14.148 C13.446 14.85 12.979 15.812 12.765 17.125 A0.775 0.775 0 0 1 11.235 17.125 C11.021 15.812 10.554 14.85 9.852 14.148 C9.15 13.446 8.188 12.979 6.875 12.765 A0.775 0.775 0 0 1 6.875 11.235 C8.188 11.021 9.15 10.554 9.852 9.852 C10.554 9.15 11.021 8.188 11.235 6.875 A0.775 0.775 0 0 1 12.765 6.875 Z " +
        "M12 9.509 C11.718 10.047 11.366 10.53 10.948 10.948 C10.53 11.366 10.047 11.718 9.509 12 C10.047 12.282 10.53 12.634 10.948 13.052 C11.366 13.47 11.718 13.953 12 14.491 C12.282 13.953 12.634 13.47 13.052 13.052 C13.47 12.634 13.953 12.282 14.491 12 C13.953 11.718 13.47 11.366 13.052 10.948 C12.634 10.53 12.282 10.047 12 9.509 Z";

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

    // 导航图标占满 18 DIP，星芒放大 10%，线宽与 16 DIP 版一致。
    private const string NpuNavigationGeometryMarkup =
        "F1 M7 3.311 H17 A3.689 3.689 0 0 1 20.689 7 V17 A3.689 3.689 0 0 1 17 20.689 H7 A3.689 3.689 0 0 1 3.311 17 V7 A3.689 3.689 0 0 1 7 3.311 Z " +
        "M7 4.689 A2.311 2.311 0 0 0 4.689 7 V17 A2.311 2.311 0 0 0 7 19.311 H17 A2.311 2.311 0 0 0 19.311 17 V7 A2.311 2.311 0 0 0 17 4.689 Z " +
        "M8.311 4 L8.311 2 A0.689 0.689 0 0 1 9.689 2 L9.689 4 Z M14.311 4 L14.311 2 A0.689 0.689 0 0 1 15.689 2 L15.689 4 Z " +
        "M20 8.311 L22 8.311 A0.689 0.689 0 0 1 22 9.689 L20 9.689 Z M20 14.311 L22 14.311 A0.689 0.689 0 0 1 22 15.689 L20 15.689 Z " +
        "M15.689 20 L15.689 22 A0.689 0.689 0 0 1 14.311 22 L14.311 20 Z M9.689 20 L9.689 22 A0.689 0.689 0 0 1 8.311 22 L8.311 20 Z " +
        "M4 15.689 L2 15.689 A0.689 0.689 0 0 1 2 14.311 L4 14.311 Z M4 9.689 L2 9.689 A0.689 0.689 0 0 1 2 8.311 L4 8.311 Z " +
        "M12.68 6.389 C12.919 7.858 13.447 8.953 14.247 9.753 C15.047 10.553 16.142 11.081 17.611 11.32 A0.689 0.689 0 0 1 17.611 12.68 C16.142 12.919 15.047 13.447 14.247 14.247 C13.447 15.047 12.919 16.142 12.68 17.611 A0.689 0.689 0 0 1 11.32 17.611 C11.081 16.142 10.553 15.047 9.753 14.247 C8.953 13.447 7.858 12.919 6.389 12.68 A0.689 0.689 0 0 1 6.389 11.32 C7.858 11.081 8.953 10.553 9.753 9.753 C10.553 8.953 11.081 7.858 11.32 6.389 A0.689 0.689 0 0 1 12.68 6.389 Z " +
        "M12 8.892 C11.674 9.589 11.249 10.206 10.727 10.727 C10.206 11.249 9.589 11.674 8.892 12 C9.589 12.326 10.206 12.751 10.727 13.273 C11.249 13.794 11.674 14.411 12 15.108 C12.326 14.411 12.751 13.794 13.273 13.273 C13.794 12.751 14.411 12.326 15.108 12 C14.411 11.674 13.794 11.249 13.273 10.727 C12.751 10.206 12.326 9.589 12 8.892 Z";

    public static PathIcon CreateNpuNavigationIcon()
        => CreatePathIcon(NpuNavigationGeometryMarkup, 18, null);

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
        {
            icon.Foreground = foreground;
        }
        else
        {
            void ApplyThemeForeground(FrameworkElement element)
            {
                var resolved = ThemeHelper.ThemeBrush(element.ActualTheme, "TextFillColorPrimaryBrush");
                icon.Foreground = resolved is SolidColorBrush solid
                    ? new SolidColorBrush(solid.Color) { Opacity = solid.Opacity }
                    : resolved;
            }

            ApplyThemeForeground(icon);
            icon.Loaded += (sender, _) => ApplyThemeForeground((FrameworkElement)sender);
            icon.ActualThemeChanged += (sender, _) => ApplyThemeForeground(sender);
        }
        return icon;
    }
}
