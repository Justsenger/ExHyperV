
using System.Globalization;
using System.Runtime.CompilerServices;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml;
using Microsoft.UI;
using Windows.Foundation;
using Windows.UI;

namespace ExHyperV.App.UI.Shared.Appearance;

internal static class ThemeHelper
{
    private static readonly Windows.UI.ViewManagement.AccessibilitySettings Accessibility = new();
    internal static bool IsHighContrast => Accessibility.HighContrast;

    // Controls built in code keep their brush references across navigation. Give each
    // scope its own copies so a theme change never modifies the resource dictionaries.
    private static readonly ConditionalWeakTable<FrameworkElement, BrushSet> Scopes = new();
    private static readonly BrushSet SettingsBrushes = new();

    private sealed class BrushSet
    {
        private readonly Dictionary<(string Key, Color? Fallback), SolidColorBrush> brushes = [];
        private ElementTheme theme;

        internal Brush Get(string key, Color? fallback, ElementTheme? actualTheme = null)
        {
            if (actualTheme.HasValue && theme != actualTheme.Value) Refresh(actualTheme.Value);
            if (LiveBrush(key) is { } live) return live;
            if (brushes.TryGetValue((key, fallback), out var cached)) return cached;
            var brush = ResolveBrush(theme, key, fallback);
            if (brush is not SolidColorBrush solid) return brush;
            return brushes[(key, fallback)] = new SolidColorBrush(solid.Color) { Opacity = solid.Opacity };
        }

        internal void Refresh(ElementTheme actualTheme)
        {
            theme = actualTheme;
            foreach (var (entry, target) in brushes)
            {
                if (ResolveBrush(theme, entry.Key, entry.Fallback) is not SolidColorBrush source) continue;
                target.Color = source.Color;
                target.Opacity = source.Opacity;
            }
        }
    }

    internal static Brush ThemeBrush(FrameworkElement scope, string key, Color? fallback = null) =>
        Scopes.GetValue(scope, static element =>
        {
            var set = new BrushSet();
            element.Loaded += (sender, _) => set.Refresh(((FrameworkElement)sender).ActualTheme);
            element.ActualThemeChanged += (sender, _) => set.Refresh(sender.ActualTheme);
            return set;
        }).Get(key, fallback, scope.ActualTheme);

    // Static settings card factories have no element yet. Follow the main window root.
    internal static void UpdateResourceTheme(ElementTheme theme) => SettingsBrushes.Refresh(theme);

    internal static Brush ResourceBrush(string key) => SettingsBrushes.Get(key, null);

    private static SolidColorBrush? LiveBrush(string key) =>
        Application.Current is App { Appearance: { } appearance } && appearance.TryGetBrush(key, out var brush)
            ? brush : null;

    internal static Brush ThemeBrush(ElementTheme theme, string key) =>
        LiveBrush(key) ?? ResolveBrush(theme, key, null);

    private static Brush ResolveBrush(ElementTheme theme, string key, Color? fallback)
    {
        if (theme == ElementTheme.Default && Application.Current is App { Appearance: { } appearance })
            theme = appearance.Settings.Theme;
        if (theme == ElementTheme.Default)
            theme = Application.Current.RequestedTheme == ApplicationTheme.Light ? ElementTheme.Light : ElementTheme.Dark;

        var resources = Application.Current.Resources;
        bool highContrast = IsHighContrast;
        string name = highContrast ? "HighContrast" : theme == ElementTheme.Light ? "Light" : "Dark";
        // WinUI's XamlControlsResources stores ThemeResource-backed brushes whose resolved Color
        // follows Application.RequestedTheme rather than the inspected ThemeDictionary key.
        // Prefer explicit app dictionaries and theme-accurate Fluent colors before touching WinUI's table.
        if (!highContrast)
        {
            bool appStaticResourceBaked = theme != ElementTheme.Light && key == "SelectorBarItemBackgroundSelected";
            if (!appStaticResourceBaked && FindThemedBrush(resources, name, key, skipSystemResources: true) is { } appThemed)
                return appThemed;
            if (FallbackColor(key, theme == ElementTheme.Light) is { } color)
                return new SolidColorBrush(color);
        }
        if (FindThemedBrush(resources, name, key, skipSystemResources: false) is { } themed) return themed;
        return resources.TryGetValue(key, out var value) && value is Brush direct
            ? direct : new SolidColorBrush(fallback ?? Colors.Transparent);
    }

    private static object? ThemeValue(ResourceDictionary resources, string theme, string key) =>
        resources.ThemeDictionaries.TryGetValue(theme, out var entry) && entry is ResourceDictionary dictionary
            && dictionary.TryGetValue(key, out var value) ? value : null;

    private static Brush? FindThemedBrush(ResourceDictionary resources, string theme, string key, bool skipSystemResources)
    {
        if (skipSystemResources && resources is Microsoft.UI.Xaml.Controls.XamlControlsResources)
            return null;
        var value = ThemeValue(resources, theme, key);
        if (value == null && theme == "Dark") value = ThemeValue(resources, "Default", key);
        if (value is Brush themed) return themed;
        if (value is Color color) return new SolidColorBrush(color);

        // Later merged dictionaries override earlier ones (Styles.xaml over WinUI).
        for (int index = resources.MergedDictionaries.Count - 1; index >= 0; index--)
        {
            var brush = FindThemedBrush(resources.MergedDictionaries[index], theme, key, skipSystemResources);
            if (brush != null) return brush;
        }
        return null;
    }

    private static Color? FallbackColor(string key, bool light) => key switch
    {
        "TextFillColorPrimaryBrush" => light ? Color.FromArgb(228, 0, 0, 0) : Color.FromArgb(255, 255, 255, 255),
        "TextFillColorSecondaryBrush" => light ? Color.FromArgb(158, 0, 0, 0) : Color.FromArgb(197, 255, 255, 255),
        "TextFillColorTertiaryBrush" => light ? Color.FromArgb(114, 0, 0, 0) : Color.FromArgb(135, 255, 255, 255),
        "TextFillColorDisabledBrush" => light ? Color.FromArgb(92, 0, 0, 0) : Color.FromArgb(93, 255, 255, 255),
        "CardBackgroundFillColorDefaultBrush" => light ? Color.FromArgb(179, 255, 255, 255) : Color.FromArgb(13, 255, 255, 255),
        "CardBackgroundFillColorSecondaryBrush" => light ? Color.FromArgb(128, 246, 246, 246) : Color.FromArgb(8, 255, 255, 255),
        "CardStrokeColorDefaultBrush" => light ? Color.FromArgb(15, 0, 0, 0) : Color.FromArgb(25, 0, 0, 0),
        "ControlFillColorDefaultBrush" => light ? Color.FromArgb(179, 255, 255, 255) : Color.FromArgb(15, 255, 255, 255),
        "ControlFillColorSecondaryBrush" => light ? Color.FromArgb(14, 0, 0, 0) : Color.FromArgb(21, 255, 255, 255),
        "ControlFillColorTertiaryBrush" => light ? Color.FromArgb(77, 249, 249, 249) : Color.FromArgb(8, 255, 255, 255),
        "ControlFillColorDisabledBrush" => light ? Color.FromArgb(77, 249, 249, 249) : Color.FromArgb(11, 255, 255, 255),
        "ControlStrokeColorDefaultBrush" => light ? Color.FromArgb(15, 0, 0, 0) : Color.FromArgb(18, 255, 255, 255),
        "LayerFillColorDefaultBrush" => light ? Color.FromArgb(128, 255, 255, 255) : Color.FromArgb(76, 58, 58, 58),
        "LayerOnMicaBaseAltFillColorDefaultBrush" => light ? Color.FromArgb(179, 255, 255, 255) : Color.FromArgb(76, 58, 58, 58),
        "SolidBackgroundFillColorTertiaryBrush" => light ? Color.FromArgb(255, 249, 249, 249) : Color.FromArgb(255, 40, 40, 40),
        "SolidBackgroundFillColorQuarternaryBrush" => light ? Color.FromArgb(255, 255, 255, 255) : Color.FromArgb(255, 44, 44, 44),
        "InfoBarWarningSeverityBackgroundBrush" => light ? Color.FromArgb(255, 255, 244, 206) : Color.FromArgb(255, 67, 53, 25),
        "InfoBarErrorSeverityBackgroundBrush" => light ? Color.FromArgb(255, 253, 231, 233) : Color.FromArgb(255, 68, 39, 38),
        "InfoBarSuccessSeverityBackgroundBrush" => light ? Color.FromArgb(255, 223, 246, 221) : Color.FromArgb(235, 24, 58, 36),
        "InfoBarInformationalSeverityBackgroundBrush" => light ? Color.FromArgb(128, 246, 246, 246) : Color.FromArgb(8, 255, 255, 255),
        "DividerStrokeColorDefaultBrush" => light ? Color.FromArgb(14, 0, 0, 0) : Color.FromArgb(22, 255, 255, 255),
        "SubtleFillColorSecondaryBrush" => light ? Color.FromArgb(9, 0, 0, 0) : Color.FromArgb(15, 255, 255, 255),
        "SubtleFillColorTertiaryBrush" => light ? Color.FromArgb(6, 0, 0, 0) : Color.FromArgb(10, 255, 255, 255),
        "SubtleFillColorTransparentBrush" => Colors.Transparent,
        "SelectorBarItemBackgroundSelected" => light ? Color.FromArgb(255, 255, 255, 255) : Color.FromArgb(21, 255, 255, 255),
        "TextControlBackground" => light ? Color.FromArgb(179, 255, 255, 255) : Color.FromArgb(15, 255, 255, 255),
        "TextControlBorderBrush" => light ? Color.FromArgb(15, 0, 0, 0) : Color.FromArgb(18, 255, 255, 255),
        "VmKvWellBrush" => light ? Color.FromArgb(6, 0, 0, 0) : Color.FromArgb(9, 255, 255, 255),
        "VmKvWellBorderBrush" => light ? Color.FromArgb(16, 0, 0, 0) : Color.FromArgb(18, 255, 255, 255),
        "VmBadgeBrush" => light ? Color.FromArgb(5, 0, 0, 0) : Color.FromArgb(8, 255, 255, 255),
        "SystemFillColorAttentionBrush" => light ? Color.FromArgb(255, 0, 95, 184) : Color.FromArgb(255, 96, 205, 255),
        "SystemFillColorCautionBrush" => light ? Color.FromArgb(255, 157, 93, 0) : Color.FromArgb(255, 252, 225, 0),
        "SystemFillColorCriticalBrush" => light ? Color.FromArgb(255, 196, 43, 28) : Color.FromArgb(255, 255, 153, 164),
        "SystemFillColorSuccessBrush" => light ? Color.FromArgb(255, 15, 123, 15) : Color.FromArgb(255, 108, 203, 95),
        _ => null
    };

    internal static Color MixColor(Color a, Color b, double weightA)
    {
        double w = Math.Clamp(weightA, 0, 1);
        double inv = 1 - w;
        return Color.FromArgb(
            (byte)Math.Round(a.A * w + b.A * inv),
            (byte)Math.Round(a.R * w + b.R * inv),
            (byte)Math.Round(a.G * w + b.G * inv),
            (byte)Math.Round(a.B * w + b.B * inv));
    }

    internal static Color ReadableForeground(Color background)
    {
        double luminance = (0.2126 * background.R + 0.7152 * background.G + 0.0722 * background.B) / 255.0;
        return luminance > 0.52 ? Color.FromArgb(255, 16, 16, 16) : Colors.White;
    }

    internal static Color ThemeColor(ElementTheme theme, string key, Color? fallback = null) =>
        (TryResourceBrush(theme, key, fallback ?? Colors.Gray) as SolidColorBrush)?.Color ?? fallback ?? Colors.Gray;

    internal static Brush TryResourceBrush(ElementTheme theme, string key, Color fallback) =>
        LiveBrush(key) ?? ResolveBrush(theme, key, fallback);

    internal static Color Mix(Color a, Color b, double amount) => Color.FromArgb(255,
        (byte)Math.Round(a.R + (b.R - a.R) * amount), (byte)Math.Round(a.G + (b.G - a.G) * amount),
        (byte)Math.Round(a.B + (b.B - a.B) * amount));

    private static double Luminance(Color color)
    {
        static double Channel(byte value) => value <= 10 ? value / 3294.6 : Math.Pow((value / 255d + .055) / 1.055, 2.4);
        return .2126 * Channel(color.R) + .7152 * Channel(color.G) + .0722 * Channel(color.B);
    }

    internal static double Contrast(Color a, Color b)
    {
        double x = Luminance(a), y = Luminance(b);
        return (Math.Max(x, y) + .05) / (Math.Min(x, y) + .05);
    }

    internal static Color ContrastingForeground(Color background) =>
        Contrast(background, Colors.Black) >= Contrast(background, Colors.White)
            ? Colors.Black : Colors.White;

    // Dark-mode pastel accents (e.g. #4CC2FF) force a black knob/text on Light theme.
    // Map built-in dark presets to their clean Windows 11 Light-theme counterparts and adapt custom colors in HSL.
    internal static Color AdaptAccentForLight(Color color, double minWhiteContrast = 4.55)
    {
        if (TryLightPresetCounterpart(color) is { } preset) return preset;
        if (Contrast(color, Colors.White) >= minWhiteContrast) return color;
        RgbToHsl(color, out double h, out double s, out double l);
        // Darkening cyan-sky hues (~200 deg) straight down in HSL shifts perception toward petrol-teal;
        // nudge bright sky-blues slightly toward true Windows azure (~207 deg) when darkening for Light UI.
        double deg = h * 360.0;
        if (l > 0.55 && s > 0.45 && deg >= 194.0 && deg <= 206.0)
            h = (deg + 7.0) / 360.0;
        double sat = s > 0.08 ? Math.Min(1.0, s * 1.05) : s;
        double low = 0.0, high = l;
        for (int i = 0; i < 20; i++)
        {
            double mid = (low + high) * 0.5;
            if (Contrast(HslToRgb(h, sat, mid), Colors.White) >= minWhiteContrast) low = mid;
            else high = mid;
        }
        return HslToRgb(h, sat, low);
    }

    private static Color? TryLightPresetCounterpart(Color c) => (c.R, c.G, c.B) switch
    {
        (0x4C, 0xC2, 0xFF) => Color.FromArgb(255, 0x00, 0x78, 0xD4), // Blue: Win11 Azure (#0078D4, 4.56:1 vs White)
        (0xB6, 0x9C, 0xFF) => Color.FromArgb(255, 0x6B, 0x4E, 0xFF), // Purple: Fluent Iris (#6B4EFF, 5.44:1)
        (0xF3, 0x9B, 0xC1) => Color.FromArgb(255, 0xC2, 0x39, 0x78), // Pink: Fluent Rose (#C23978, 5.10:1)
        (0xFF, 0xB3, 0x6B) => Color.FromArgb(255, 0xC4, 0x51, 0x00), // Orange: Fluent Orange (#C45100, 4.67:1)
        (0xF2, 0xD6, 0x6D) => Color.FromArgb(255, 0x9D, 0x6B, 0x00), // Yellow: Warm Gold (#9D6B00, 4.62:1)
        (0x7B, 0xDC, 0xB5) => Color.FromArgb(255, 0x10, 0x7C, 0x41), // Green: Win11 Green (#107C41, 5.18:1)
        (0x64, 0xD8, 0xE4) => Color.FromArgb(255, 0x00, 0x7E, 0x8C), // Cyan: Win11 Teal (#007E8C, 4.81:1)
        _ => null
    };

    private static void RgbToHsl(Color color, out double h, out double s, out double l)
    {
        double r = color.R / 255.0, g = color.G / 255.0, b = color.B / 255.0;
        double max = Math.Max(r, Math.Max(g, b)), min = Math.Min(r, Math.Min(g, b));
        l = (max + min) * 0.5;
        double d = max - min;
        if (d < 1e-6) { h = 0; s = 0; return; }
        s = l > 0.5 ? d / (2.0 - max - min) : d / (max + min);
        if (max == r) h = ((g - b) / d + (g < b ? 6.0 : 0.0)) / 6.0;
        else if (max == g) h = ((b - r) / d + 2.0) / 6.0;
        else h = ((r - g) / d + 4.0) / 6.0;
    }

    private static Color HslToRgb(double h, double s, double l)
    {
        if (s < 1e-6)
        {
            byte gray = (byte)Math.Clamp(Math.Round(l * 255.0), 0, 255);
            return Color.FromArgb(255, gray, gray, gray);
        }
        double q = l < 0.5 ? l * (1.0 + s) : l + s - l * s;
        double p = 2.0 * l - q;
        static double Channel(double p, double q, double t)
        {
            if (t < 0) t += 1;
            if (t > 1) t -= 1;
            if (t < 1.0 / 6.0) return p + (q - p) * 6.0 * t;
            if (t < 0.5) return q;
            if (t < 2.0 / 3.0) return p + (q - p) * (2.0 / 3.0 - t) * 6.0;
            return p;
        }
        return Color.FromArgb(
            255,
            (byte)Math.Clamp(Math.Round(Channel(p, q, h + 1.0 / 3.0) * 255.0), 0, 255),
            (byte)Math.Clamp(Math.Round(Channel(p, q, h) * 255.0), 0, 255),
            (byte)Math.Clamp(Math.Round(Channel(p, q, h - 1.0 / 3.0) * 255.0), 0, 255));
    }

    internal static Color StateColor(Color original, Color target, double amount, Color foreground)
    {
        var candidate = Mix(original, target, amount);
        return Contrast(candidate, foreground) >= 4.5 ? candidate : original;
    }

    internal static Brush SubtleHighlightBrush(ElementTheme theme, byte darkAlpha, byte lightAlpha)
        => theme == ElementTheme.Light
            ? new SolidColorBrush(Color.FromArgb(lightAlpha, 0, 0, 0))
            : new SolidColorBrush(Color.FromArgb(darkAlpha, 255, 255, 255));

    internal static Brush TryBrush(string key, Color fallback) => SettingsBrushes.Get(key, fallback);

    internal static Geometry ParseGeometry(string pathData)
    {
        var geometry = new PathGeometry { FillRule = FillRule.Nonzero };
        if (string.IsNullOrWhiteSpace(pathData)) return geometry;

        int i = 0;
        void SkipSeparators()
        {
            while (i < pathData.Length && (char.IsWhiteSpace(pathData[i]) || pathData[i] == ',')) i++;
        }

        double ReadNumber()
        {
            SkipSeparators();
            int start = i;
            if (i < pathData.Length && (pathData[i] == '+' || pathData[i] == '-')) i++;
            while (i < pathData.Length && char.IsAsciiDigit(pathData[i])) i++;
            if (i < pathData.Length && pathData[i] == '.')
            {
                i++;
                while (i < pathData.Length && char.IsAsciiDigit(pathData[i])) i++;
            }
            if (i < pathData.Length && (pathData[i] == 'e' || pathData[i] == 'E'))
            {
                i++;
                if (i < pathData.Length && (pathData[i] == '+' || pathData[i] == '-')) i++;
                while (i < pathData.Length && char.IsAsciiDigit(pathData[i])) i++;
            }
            if (i == start) throw new FormatException($"Invalid SVG path number at index {start}.");
            return double.Parse(pathData.AsSpan(start, i - start), NumberStyles.Float, CultureInfo.InvariantCulture);
        }

        bool ReadFlag()
        {
            SkipSeparators();
            if (i >= pathData.Length || (pathData[i] != '0' && pathData[i] != '1'))
                throw new FormatException($"Invalid SVG arc flag at index {i}.");
            return pathData[i++] == '1';
        }

        SkipSeparators();
        if (i + 1 < pathData.Length && pathData[i] is 'F' or 'f' && pathData[i + 1] is '0' or '1')
        {
            geometry.FillRule = pathData[i + 1] == '0' ? FillRule.EvenOdd : FillRule.Nonzero;
            i += 2;
        }

        Point cur = default, lastCubicCtrl = default, lastQuadCtrl = default;
        char cmd = '\0', prevCmd = '\0';
        PathFigure? figure = null;

        PathFigure EnsureFigure()
        {
            if (figure != null) return figure;
            figure = new PathFigure { StartPoint = cur, IsFilled = true };
            geometry.Figures.Add(figure);
            return figure;
        }

        while (true)
        {
            SkipSeparators();
            if (i >= pathData.Length) break;
            if (char.IsLetter(pathData[i])) cmd = pathData[i++];
            else if (cmd == '\0') break;

            bool rel = char.IsLower(cmd);
            Point Rel(double x, double y) => rel ? new(cur.X + x, cur.Y + y) : new(x, y);

            switch (cmd)
            {
                case 'M':
                case 'm':
                    cur = Rel(ReadNumber(), ReadNumber());
                    figure = new PathFigure { StartPoint = cur, IsFilled = true };
                    geometry.Figures.Add(figure);
                    lastCubicCtrl = lastQuadCtrl = cur;
                    prevCmd = cmd;
                    cmd = rel ? 'l' : 'L';
                    break;
                case 'L':
                case 'l':
                    cur = Rel(ReadNumber(), ReadNumber());
                    EnsureFigure().Segments.Add(new LineSegment { Point = cur });
                    lastCubicCtrl = lastQuadCtrl = cur;
                    prevCmd = cmd;
                    break;
                case 'H':
                case 'h':
                    double hx = ReadNumber();
                    cur = new Point(rel ? cur.X + hx : hx, cur.Y);
                    EnsureFigure().Segments.Add(new LineSegment { Point = cur });
                    lastCubicCtrl = lastQuadCtrl = cur;
                    prevCmd = cmd;
                    break;
                case 'V':
                case 'v':
                    double vy = ReadNumber();
                    cur = new Point(cur.X, rel ? cur.Y + vy : vy);
                    EnsureFigure().Segments.Add(new LineSegment { Point = cur });
                    lastCubicCtrl = lastQuadCtrl = cur;
                    prevCmd = cmd;
                    break;
                case 'C':
                case 'c':
                {
                    var p1 = Rel(ReadNumber(), ReadNumber());
                    var p2 = Rel(ReadNumber(), ReadNumber());
                    var p3 = Rel(ReadNumber(), ReadNumber());
                    EnsureFigure().Segments.Add(new BezierSegment { Point1 = p1, Point2 = p2, Point3 = p3 });
                    lastCubicCtrl = p2;
                    cur = lastQuadCtrl = p3;
                    prevCmd = cmd;
                    break;
                }
                case 'S':
                case 's':
                {
                    var p1 = prevCmd is 'C' or 'c' or 'S' or 's'
                        ? new Point(2 * cur.X - lastCubicCtrl.X, 2 * cur.Y - lastCubicCtrl.Y)
                        : cur;
                    var p2 = Rel(ReadNumber(), ReadNumber());
                    var p3 = Rel(ReadNumber(), ReadNumber());
                    EnsureFigure().Segments.Add(new BezierSegment { Point1 = p1, Point2 = p2, Point3 = p3 });
                    lastCubicCtrl = p2;
                    cur = lastQuadCtrl = p3;
                    prevCmd = cmd;
                    break;
                }
                case 'Q':
                case 'q':
                {
                    var p1 = Rel(ReadNumber(), ReadNumber());
                    var p2 = Rel(ReadNumber(), ReadNumber());
                    EnsureFigure().Segments.Add(new QuadraticBezierSegment { Point1 = p1, Point2 = p2 });
                    lastQuadCtrl = p1;
                    cur = lastCubicCtrl = p2;
                    prevCmd = cmd;
                    break;
                }
                case 'T':
                case 't':
                {
                    var p1 = prevCmd is 'Q' or 'q' or 'T' or 't'
                        ? new Point(2 * cur.X - lastQuadCtrl.X, 2 * cur.Y - lastQuadCtrl.Y)
                        : cur;
                    var p2 = Rel(ReadNumber(), ReadNumber());
                    EnsureFigure().Segments.Add(new QuadraticBezierSegment { Point1 = p1, Point2 = p2 });
                    lastQuadCtrl = p1;
                    cur = lastCubicCtrl = p2;
                    prevCmd = cmd;
                    break;
                }
                case 'A':
                case 'a':
                {
                    double rx = Math.Abs(ReadNumber()), ry = Math.Abs(ReadNumber()), angle = ReadNumber();
                    bool largeArc = ReadFlag(), sweep = ReadFlag();
                    var p = Rel(ReadNumber(), ReadNumber());
                    EnsureFigure().Segments.Add(new ArcSegment
                    {
                        Size = new Size(rx, ry),
                        RotationAngle = angle,
                        IsLargeArc = largeArc,
                        SweepDirection = sweep ? SweepDirection.Clockwise : SweepDirection.Counterclockwise,
                        Point = p
                    });
                    cur = lastCubicCtrl = lastQuadCtrl = p;
                    prevCmd = cmd;
                    break;
                }
                case 'Z':
                case 'z':
                    if (figure != null)
                    {
                        figure.IsClosed = true;
                        cur = figure.StartPoint;
                        figure = null;
                    }
                    lastCubicCtrl = lastQuadCtrl = cur;
                    prevCmd = cmd;
                    break;
                default:
                    throw new FormatException($"Unsupported SVG path command '{cmd}'.");
            }
        }
        return geometry;
    }
}
