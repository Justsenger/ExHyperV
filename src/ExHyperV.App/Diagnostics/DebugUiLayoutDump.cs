#if DEBUG
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text.Json;
using ExHyperV.App.UI.Shared.Controls;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.UI.Xaml.Shapes;
using Windows.Foundation;
using Windows.UI;
#endif

namespace ExHyperV.App.Diagnostics;

#if DEBUG
internal sealed record DebugSnapshotFrameMetrics(
    double Scale,
    double DipWidth,
    double DipHeight,
    double ContentX,
    double ContentY,
    double ContentWidth,
    double ContentHeight);

internal static class DebugUiLayoutDump
{
    private sealed class BrushCatalog
    {
        private readonly Dictionary<Brush, string> byInstance = new(ReferenceEqualityComparer.Instance);
        private readonly Dictionary<uint, string> byArgb = new();

        public BrushCatalog(ElementTheme theme)
        {
            string themeKey = theme == ElementTheme.Light ? "Light" : "Default";
            RegisterDictionary(Application.Current.Resources, themeKey);
        }

        private void RegisterDictionary(ResourceDictionary? dict, string themeKey)
        {
            if (dict == null) return;
            foreach (var merged in dict.MergedDictionaries)
                RegisterDictionary(merged, themeKey);

            if (dict.ThemeDictionaries.TryGetValue(themeKey, out object? themed) && themed is ResourceDictionary td)
                RegisterEntries(td);
            else if (dict.ThemeDictionaries.TryGetValue("Default", out object? fallback) && fallback is ResourceDictionary fd)
                RegisterEntries(fd);

            RegisterEntries(dict);
        }

        private void RegisterEntries(ResourceDictionary dict)
        {
            foreach (var entry in dict)
            {
                if (entry.Key is not string key || entry.Value is not SolidColorBrush scb) continue;
                byInstance[scb] = key;
                uint packed = PackEffectiveColor(scb.Color, scb.Opacity);
                if (packed != 0 && (!byArgb.ContainsKey(packed) || IsPreferredKey(key, byArgb[packed])))
                    byArgb[packed] = key;
            }
        }

        private static bool IsPreferredKey(string candidate, string current) =>
            (candidate.StartsWith("Vm", StringComparison.Ordinal) || candidate.StartsWith("Host", StringComparison.Ordinal)) &&
            !current.StartsWith("Vm", StringComparison.Ordinal) && !current.StartsWith("Host", StringComparison.Ordinal);

        public (string? Hex, string? Key, bool Custom) Resolve(Brush? brush, double elementOpacity = 1.0)
        {
            if (brush is not SolidColorBrush scb) return (null, null, false);
            uint packed = PackEffectiveColor(scb.Color, scb.Opacity * elementOpacity);
            if ((packed >> 24) == 0) return (null, null, false);
            string hex = $"#{packed:X8}";
            if (byInstance.TryGetValue(scb, out string? exactKey))
                return (hex, exactKey, false);
            uint rawPacked = PackEffectiveColor(scb.Color, scb.Opacity);
            if (byArgb.TryGetValue(rawPacked, out string? colorKey))
                return (hex, colorKey, true);
            return (hex, null, true);
        }

        private static uint PackEffectiveColor(Color c, double opacity)
        {
            int a = (int)Math.Round(Math.Clamp(c.A * Math.Clamp(opacity, 0.0, 1.0), 0.0, 255.0));
            if (a <= 0) return 0;
            return ((uint)a << 24) | ((uint)c.R << 16) | ((uint)c.G << 8) | c.B;
        }
    }

    internal static DebugSnapshotFrameMetrics Export(
        FrameworkElement root,
        string target,
        string layoutFilePath,
        IReadOnlyList<(string Key, string Value)>? l10nEntries = null,
        IReadOnlyList<(string Key, string Value)>? fieldHelpEntries = null)
    {
        double scale = root.XamlRoot?.RasterizationScale ?? 1.0;
        double rootW = Math.Round(root.ActualWidth, 2);
        double rootH = Math.Round(root.ActualHeight, 2);
        var rootBounds = new Rect(0, 0, Math.Max(1, rootW), Math.Max(1, rootH));

        var contentElement = FindByName(root, "PageContent") ?? FindByName(root, "ShellFrame") ?? FindByName(root, "Viewport");
        if (contentElement?.Visibility == Visibility.Collapsed && FindByName(root, "SwitchFreezeHost") is { Visibility: Visibility.Visible } transition)
            contentElement = transition;
        Rect contentRect = new(48, 48, Math.Max(0, rootW - 48), Math.Max(0, rootH - 48));
        if (contentElement != null && contentElement.ActualWidth > 0 && contentElement.ActualHeight > 0)
        {
            contentRect = SafeBounds(contentElement, root);
        }

        var metrics = new DebugSnapshotFrameMetrics(
            scale,
            rootW,
            rootH,
            Math.Round(contentRect.X, 2),
            Math.Round(contentRect.Y, 2),
            Math.Round(contentRect.Width, 2),
            Math.Round(contentRect.Height, 2));

        var catalog = new BrushCatalog(root.ActualTheme);
        var nodes = new List<NodeEntry>(512);
        Walk(root, root, rootBounds, contentRect, catalog, regionHint: "window", cumulativeOpacity: 1.0, ancestorEnabled: true, depth: 0, nodes, default);

        if (root.XamlRoot != null)
        {
            var popups = VisualTreeHelper.GetOpenPopupsForXamlRoot(root.XamlRoot);
            foreach (var popup in popups.Reverse())
            {
                if (popup.Visibility != Visibility.Visible || popup.Child is not FrameworkElement popupChild) continue;
                if (popupChild.ActualWidth < 0.5 || popupChild.ActualHeight < 0.5) continue;
                Point fallbackOffset = new(popup.HorizontalOffset, popup.VerticalOffset);
                Walk(popupChild, root, rootBounds, contentRect, catalog, regionHint: "overlay", cumulativeOpacity: popup.Opacity, ancestorEnabled: true, depth: 1, nodes, fallbackOffset);
            }
        }

        using var stream = File.Create(layoutFilePath);
        using var writer = new Utf8JsonWriter(stream, new JsonWriterOptions { Indented = true });
        writer.WriteStartObject();
        writer.WriteString("target", target);
        writer.WriteString("theme", root.ActualTheme.ToString());
        writer.WriteNumber("scale", metrics.Scale);
        writer.WritePropertyName("windowDip");
        WriteRectObject(writer, 0, 0, metrics.DipWidth, metrics.DipHeight);
        writer.WritePropertyName("contentFrameDip");
        WriteRectObject(writer, metrics.ContentX, metrics.ContentY, metrics.ContentWidth, metrics.ContentHeight);
        writer.WriteNumber("nodeCount", nodes.Count);
        if (l10nEntries is { Count: > 0 })
        {
            writer.WriteStartArray("l10nKeys");
            foreach (var (k, v) in l10nEntries)
            {
                writer.WriteStartObject();
                writer.WriteString("key", k);
                writer.WriteString("value", v);
                writer.WriteEndObject();
            }
            writer.WriteEndArray();
        }
        if (fieldHelpEntries is { Count: > 0 })
        {
            writer.WriteStartArray("fieldHelpKeys");
            foreach (var (k, v) in fieldHelpEntries)
            {
                writer.WriteStartObject();
                writer.WriteString("key", k);
                writer.WriteString("value", v);
                writer.WriteEndObject();
            }
            writer.WriteEndArray();
        }
        writer.WriteStartArray("nodes");
        foreach (var node in nodes)
            node.WriteTo(writer);
        writer.WriteEndArray();
        writer.WriteEndObject();

        return metrics;
    }

    private static void Walk(
        DependencyObject current,
        FrameworkElement root,
        Rect clipBounds,
        Rect contentFrame,
        BrushCatalog catalog,
        string regionHint,
        double cumulativeOpacity,
        bool ancestorEnabled,
        int depth,
        List<NodeEntry> output,
        Point fallbackPopupOffset)
    {
        if (depth > 48) return;
        if (current is UIElement uie)
        {
            if (uie.Visibility != Visibility.Visible) return;
            cumulativeOpacity *= uie.Opacity;
            if (cumulativeOpacity < 0.02) return;
        }

        bool nextAncestorEnabled = ancestorEnabled && (current is not Control walkCtrl || walkCtrl.IsEnabled);

        Rect nextClip = clipBounds;
        string region = regionHint;

        if (current is FrameworkElement fe)
        {
            if (fe.Name == "AppTitleBar") region = "titlebar";
            else if (fe.Name is "PaneRoot" or "PaneToggleButtonGrid" or "ItemsContainerGrid" or "FooterContentBorder") region = "nav";
            else if (fe.Name is "ShellFrame" or "PageContent") region = "content";
            else if (fe.Name is "ShellNotice" or "SwitchFreezeHost" || fe is ContentDialog || fe.GetType().Name.Contains("Flyout", StringComparison.Ordinal)) region = "overlay";

            if (fe.ActualWidth > 0.5 && fe.ActualHeight > 0.5)
            {
                Rect bounds = SafeBounds(fe, root, fallbackPopupOffset);
                Rect visible = Intersect(bounds, clipBounds);
                if (visible.Width >= 0.5 && visible.Height >= 0.5)
                {
                    if (fe is ScrollViewer || fe.Name is "ShellFrame" or "PageContent")
                        nextClip = visible;

                    if (TryBuildNode(fe, bounds, contentFrame, region, cumulativeOpacity, ancestorEnabled, depth, catalog, out var entry))
                        output.Add(entry);
                }
                else if (fe is ScrollViewer)
                {
                    return;
                }
            }
        }

        // Stop descending into leaf controls whose internal XAML template parts only add noise.
        if (IsAtomicControl(current))
        {
            // Still extract text/icon children inside Buttons, NavigationViewItems, SegmentedPills, etc.
            if (ShouldInspectChildrenOfControl(current))
            {
                int childCount = VisualTreeHelper.GetChildrenCount(current);
                for (int i = 0; i < childCount; i++)
                    Walk(VisualTreeHelper.GetChild(current, i), root, nextClip, contentFrame, catalog, region, cumulativeOpacity, nextAncestorEnabled, depth + 1, output, fallbackPopupOffset);
            }
            return;
        }

        int count = VisualTreeHelper.GetChildrenCount(current);
        for (int i = 0; i < count; i++)
            Walk(VisualTreeHelper.GetChild(current, i), root, nextClip, contentFrame, catalog, region, cumulativeOpacity, nextAncestorEnabled, depth + 1, output, fallbackPopupOffset);
    }

    private static bool IsAtomicControl(DependencyObject obj) =>
        obj is TextBlock or FontIcon or SymbolIcon or PathIcon or Image or ToggleSwitch or Slider or ProgressBar or ProgressRing
            or VmUsageChart or VmMiniSparkline or EnergyProgressBar;

    private static bool ShouldInspectChildrenOfControl(DependencyObject obj) =>
        obj is not (TextBlock or FontIcon or SymbolIcon or PathIcon or Image or ToggleSwitch or Slider or ProgressBar or ProgressRing
            or VmUsageChart or VmMiniSparkline or EnergyProgressBar);

    private static bool TryBuildNode(
        FrameworkElement fe,
        Rect bounds,
        Rect contentFrame,
        string region,
        double opacity,
        bool ancestorEnabled,
        int depth,
        BrushCatalog catalog,
        out NodeEntry node)
    {
        node = default!;
        string typeName = fe.GetType().Name;
        string name = fe.Name ?? "";
        string autoId = AutomationProperties.GetAutomationId(fe) ?? "";
        string? autoName = AutomationProperties.GetName(fe);
        if (string.IsNullOrWhiteSpace(autoName)) autoName = null;

        // Skip internal WinUI template chrome wrappers unless they carry explicit style/identity.
        if (string.IsNullOrEmpty(name) && string.IsNullOrEmpty(autoId) &&
            typeName is "ContentPresenter" or "ScrollContentPresenter" or "ItemsPresenter" or "ListViewItemPresenter" or "NavigationViewItemPresenter" or "ScrollBar" or "Rectangle" &&
            fe is not Shape)
        {
            return false;
        }

        string? bgHex = null, bgKey = null, borderHex = null, borderKey = null, fgHex = null, fgKey = null;
        bool customBg = false, customBorder = false;
        Thickness borderThickness = default, padding = default;
        CornerRadius cornerRadius = default;
        double? fontSize = null;
        int? fontWeight = null;
        string? fontFamily = null, text = null, glyph = null, orientation = null, imageSource = null;
        string? controlKind = null, label = null;
        double? spacing = null, rowSpacing = null, colSpacing = null;
        bool? isOn = null, isChecked = null, isEnabled = null;

        switch (fe)
        {
            case TextBlock tb:
                text = tb.Text?.Trim();
                if (string.IsNullOrEmpty(text)) return false;
                fontSize = Math.Round(tb.FontSize, 2);
                fontWeight = tb.FontWeight.Weight;
                fontFamily = SimplifyFont(tb.FontFamily?.Source);
                (fgHex, fgKey, _) = catalog.Resolve(tb.Foreground, opacity);
                padding = tb.Padding;
                if (IsIconFont(fontFamily) && text.Length == 1)
                    glyph = $"U+{(int)text[0]:X4}";
                break;

            case FontIcon fi:
                if (string.IsNullOrEmpty(fi.Glyph)) return false;
                glyph = $"U+{(int)fi.Glyph[0]:X4}";
                fontSize = Math.Round(fi.FontSize, 2);
                fontWeight = fi.FontWeight.Weight;
                fontFamily = SimplifyFont(fi.FontFamily?.Source);
                (fgHex, fgKey, _) = catalog.Resolve(fi.Foreground, opacity);
                break;

            case SymbolIcon si:
                glyph = $"U+{(int)si.Symbol:X4}";
                (fgHex, fgKey, _) = catalog.Resolve(si.Foreground, opacity);
                break;

            case PathIcon pi:
                glyph = "PathIcon";
                (fgHex, fgKey, _) = catalog.Resolve(pi.Foreground, opacity);
                break;

            case Image img:
                imageSource = img.Source switch
                {
                    SvgImageSource svg => svg.UriSource?.ToString(),
                    BitmapImage bmp => bmp.UriSource?.ToString(),
                    _ => img.Source?.GetType().Name
                };
                if (string.IsNullOrEmpty(imageSource) && string.IsNullOrEmpty(name)) return false;
                break;

            case Border b:
                (bgHex, bgKey, customBg) = catalog.Resolve(b.Background, opacity);
                (borderHex, borderKey, customBorder) = catalog.Resolve(b.BorderBrush, opacity);
                borderThickness = b.BorderThickness;
                cornerRadius = b.CornerRadius;
                padding = b.Padding;
                if (IsSegmentedPillOptionBorder(b, out TextBlock? pillOptionText, out SettingsSegmentedPill? pillOwner))
                {
                    controlKind = "pill";
                    label = pillOptionText!.Text?.Trim();
                    if (string.IsNullOrEmpty(label)) label = null;
                    var (_, pillFgKey, _) = catalog.Resolve(pillOptionText.Foreground, 1.0);
                    bool optionLocallyDisabled = string.Equals(pillFgKey, "TextFillColorDisabledBrush", StringComparison.Ordinal);
                    isEnabled = ComputeEffectiveEnabled(b, ancestorEnabled) && !optionLocallyDisabled;
                    isChecked = pillOwner?.IsOptionSelected(b) == true;
                }
                else if (bgHex == null && borderHex == null && string.IsNullOrEmpty(name) && string.IsNullOrEmpty(autoId))
                {
                    return false;
                }
                break;

            case StackPanel sp:
                (bgHex, bgKey, customBg) = catalog.Resolve(sp.Background, opacity);
                (borderHex, borderKey, customBorder) = catalog.Resolve(sp.BorderBrush, opacity);
                borderThickness = sp.BorderThickness;
                cornerRadius = sp.CornerRadius;
                padding = sp.Padding;
                spacing = Math.Round(sp.Spacing, 2);
                orientation = sp.Orientation == Orientation.Horizontal ? "row" : "column";
                if (bgHex == null && borderHex == null && spacing == 0 && IsZero(padding) && string.IsNullOrEmpty(name) && string.IsNullOrEmpty(autoId))
                    return false;
                break;

            case Grid g:
                (bgHex, bgKey, customBg) = catalog.Resolve(g.Background, opacity);
                (borderHex, borderKey, customBorder) = catalog.Resolve(g.BorderBrush, opacity);
                borderThickness = g.BorderThickness;
                cornerRadius = g.CornerRadius;
                padding = g.Padding;
                if (g.RowSpacing > 0) rowSpacing = Math.Round(g.RowSpacing, 2);
                if (g.ColumnSpacing > 0) colSpacing = Math.Round(g.ColumnSpacing, 2);
                bool isCustomGrid = typeName != "Grid";
                if (!isCustomGrid && bgHex == null && borderHex == null && rowSpacing == null && colSpacing == null &&
                    IsZero(padding) && string.IsNullOrEmpty(name) && string.IsNullOrEmpty(autoId))
                    return false;
                break;

            case WrapPanel wp:
                spacing = Math.Round(wp.Spacing, 2);
                orientation = "wrap";
                break;

            case ToggleSwitch ts:
                controlKind = "switch";
                isOn = ts.IsOn;
                isEnabled = ComputeEffectiveEnabled(ts, ancestorEnabled);
                text = (ts.Header as string)?.Trim();
                if (string.IsNullOrEmpty(text)) text = null;
                label = text ?? autoName ?? FindEnclosingRowLabel(ts);
                break;

            case TextBox tbox:
                controlKind = "textbox";
                text = tbox.Text;
                if (string.IsNullOrEmpty(text)) text = tbox.PlaceholderText;
                fontSize = Math.Round(tbox.FontSize, 2);
                (bgHex, bgKey, customBg) = catalog.Resolve(tbox.Background, opacity);
                (borderHex, borderKey, customBorder) = catalog.Resolve(tbox.BorderBrush, opacity);
                cornerRadius = tbox.CornerRadius;
                padding = tbox.Padding;
                isEnabled = ComputeEffectiveEnabled(tbox, ancestorEnabled);
                label = autoName ?? FindEnclosingRowLabel(tbox) ?? (string.IsNullOrWhiteSpace(tbox.PlaceholderText) ? null : tbox.PlaceholderText.Trim());
                break;

            case ComboBox cb:
                controlKind = "combobox";
                text = cb.SelectedItem?.ToString() ?? cb.PlaceholderText;
                fontSize = Math.Round(cb.FontSize, 2);
                (bgHex, bgKey, customBg) = catalog.Resolve(cb.Background, opacity);
                (borderHex, borderKey, customBorder) = catalog.Resolve(cb.BorderBrush, opacity);
                cornerRadius = cb.CornerRadius;
                padding = cb.Padding;
                isEnabled = ComputeEffectiveEnabled(cb, ancestorEnabled);
                label = autoName ?? FindEnclosingRowLabel(cb) ?? (string.IsNullOrWhiteSpace(text) ? null : text.Trim());
                break;

            case Control ctrl:
                (bgHex, bgKey, customBg) = catalog.Resolve(ctrl.Background, opacity);
                (borderHex, borderKey, customBorder) = catalog.Resolve(ctrl.BorderBrush, opacity);
                (fgHex, fgKey, _) = catalog.Resolve(ctrl.Foreground, opacity);
                borderThickness = ctrl.BorderThickness;
                cornerRadius = ctrl.CornerRadius;
                padding = ctrl.Padding;
                fontSize = Math.Round(ctrl.FontSize, 2);
                fontWeight = ctrl.FontWeight.Weight;
                isEnabled = ComputeEffectiveEnabled(ctrl, ancestorEnabled);
                if (ctrl is ContentControl { Content: string s } && !string.IsNullOrWhiteSpace(s))
                    text = s.Trim();
                switch (ctrl)
                {
                    case ListViewItem nav when autoId.StartsWith("settings-nav-", StringComparison.Ordinal):
                        controlKind = "button";
                        isChecked = nav.IsSelected;
                        label = autoName;
                        break;
                    case SettingsSegmentedPill:
                        controlKind = "pill-group";
                        label = autoName ?? FindEnclosingRowLabel(ctrl);
                        break;
                    case Slider or SettingsEnergySlider:
                        controlKind = "slider";
                        label = autoName ?? FindEnclosingRowLabel(ctrl);
                        break;
                    case NumberBox or PasswordBox or AutoSuggestBox:
                        controlKind = "textbox";
                        label = autoName ?? FindEnclosingRowLabel(ctrl);
                        break;
                    case CheckBox chk:
                        controlKind = "checkbox";
                        isChecked = chk.IsChecked == true;
                        label = text ?? ExtractContentText(chk) ?? autoName;
                        break;
                    case RadioButton rb:
                        controlKind = "radio";
                        isChecked = rb.IsChecked == true;
                        label = text ?? ExtractContentText(rb) ?? autoName;
                        break;
                    case ToggleButton tbtn:
                        controlKind = "button";
                        isChecked = tbtn.IsChecked == true;
                        label = text ?? ExtractContentText(tbtn) ?? autoName;
                        break;
                    case SettingInfoButton:
                        controlKind = "info-button";
                        label = autoName;
                        break;
                    case ButtonBase btnBase:
                        controlKind = "button";
                        label = text ?? ExtractContentText(btnBase) ?? autoName;
                        break;
                }
                bool isSharedOrInteractive = controlKind != null
                    || ctrl is SelectorItem
                    || ctrl.GetType().Namespace?.StartsWith("ExHyperV.App.UI", StringComparison.Ordinal) == true;
                if (!isSharedOrInteractive && bgHex == null && borderHex == null && text == null && string.IsNullOrEmpty(name) && string.IsNullOrEmpty(autoId))
                    return false;
                break;

            case Shape sh:
                if (sh is Line or Polyline or Polygon) return false;
                (bgHex, bgKey, customBg) = catalog.Resolve(sh.Fill, opacity);
                (borderHex, borderKey, customBorder) = catalog.Resolve(sh.Stroke, opacity);
                if (bgHex == null && borderHex == null) return false;
                break;

            default:
                return false;
        }

        string? helpText = ExtractHelpOrTooltip(fe);
        bool isTrimmed = fe is TextBlock trimmedTb && trimmedTb.IsTextTrimmed;

        node = new NodeEntry(
            Type: typeName,
            Name: name,
            AutomationId: autoId,
            AutoName: autoName,
            HelpText: helpText,
            Region: region,
            Depth: depth,
            Rect: RoundRect(bounds),
            ContentRect: RoundRect(new Rect(bounds.X - contentFrame.X, bounds.Y - contentFrame.Y, bounds.Width, bounds.Height)),
            Text: text,
            IsTrimmed: isTrimmed,
            Glyph: glyph,
            ImageSource: imageSource,
            FontFamily: fontFamily,
            FontSize: fontSize,
            FontWeight: fontWeight,
            Fg: fgHex,
            FgKey: fgKey,
            Bg: bgHex,
            BgKey: bgKey,
            CustomBg: customBg,
            Border: borderHex,
            BorderKey: borderKey,
            CustomBorder: customBorder,
            BorderThickness: FormatThickness(borderThickness),
            CornerRadius: FormatCornerRadius(cornerRadius),
            Padding: FormatThickness(padding),
            Orientation: orientation,
            Spacing: spacing,
            RowSpacing: rowSpacing,
            ColSpacing: colSpacing,
            ControlKind: controlKind,
            Label: label,
            IsOn: isOn,
            IsChecked: isChecked,
            IsEnabled: isEnabled);
        return true;
    }

    private static bool ComputeEffectiveEnabled(FrameworkElement fe, bool ancestorEnabled)
    {
        if (!ancestorEnabled) return false;
        if (fe is Control ctrl && !ctrl.IsEnabled) return false;
        for (DependencyObject? parent = VisualTreeHelper.GetParent(fe); parent != null; parent = VisualTreeHelper.GetParent(parent))
        {
            if (parent is Control parentCtrl && !parentCtrl.IsEnabled)
                return false;
        }
        return true;
    }

    private static bool IsSegmentedPillOptionBorder(Border border, out TextBlock? optionText, out SettingsSegmentedPill? owner)
    {
        optionText = null;
        owner = null;
        if (border.Child is not TextBlock tb) return false;
        if (VisualTreeHelper.GetParent(border) is not Grid buttonsGrid) return false;
        if (VisualTreeHelper.GetParent(buttonsGrid) is not Border trackBorder) return false;
        DependencyObject? cur = VisualTreeHelper.GetParent(trackBorder);
        for (int hop = 0; hop < 3 && cur != null; hop++, cur = VisualTreeHelper.GetParent(cur))
        {
            if (cur is SettingsSegmentedPill pill)
            {
                optionText = tb;
                owner = pill;
                return true;
            }
        }
        return false;
    }

    private static string? ExtractContentText(ContentControl cc)
    {
        if (cc.Content is string s && !string.IsNullOrWhiteSpace(s))
            return s.Trim();
        if (cc.Content is DependencyObject dob)
            return FindFirstNonIconText(dob);
        return null;
    }

    private static string? FindFirstNonIconText(DependencyObject root, DependencyObject? exclude = null)
    {
        if (ReferenceEquals(root, exclude) || root is SettingInfoButton)
            return null;
        if (root is UIElement uie && uie.Visibility != Visibility.Visible)
            return null;
        if (root is TextBlock tb)
        {
            string? raw = tb.Text?.Trim();
            if (!string.IsNullOrEmpty(raw))
            {
                string? font = SimplifyFont(tb.FontFamily?.Source);
                if (!(IsIconFont(font) && raw.Length == 1) && !(raw.Length == 1 && raw[0] >= 0xE000))
                    return raw;
            }
            return null;
        }
        int count = VisualTreeHelper.GetChildrenCount(root);
        for (int i = 0; i < count; i++)
        {
            string? found = FindFirstNonIconText(VisualTreeHelper.GetChild(root, i), exclude);
            if (found != null) return found;
        }
        return null;
    }

    private static string? FindEnclosingRowLabel(FrameworkElement fe)
    {
        DependencyObject? child = fe;
        for (int hop = 0; hop < 5 && child != null; hop++)
        {
            DependencyObject? parent = VisualTreeHelper.GetParent(child);
            if (parent is FrameworkElement parentFe && parentFe.Name is "PageRoot" or "PageContent" or "ShellFrame")
                break;
            if (parent is Grid grid && grid.Children.Count >= 2 && grid.ActualHeight <= 180)
            {
                foreach (var sibling in grid.Children)
                {
                    if (ReferenceEquals(sibling, child)) continue;
                    string? found = FindFirstNonIconText(sibling, fe);
                    if (found != null) return found;
                }
            }
            else if (parent is StackPanel sp && child is UIElement childUi)
            {
                int idx = sp.Children.IndexOf(childUi);
                if (idx > 0 && sp.Children[idx - 1] is FrameworkElement prevFe && prevFe.ActualHeight <= 48)
                {
                    string? found = FindFirstNonIconText(prevFe, fe);
                    if (found != null) return found;
                }
            }
            child = parent;
        }
        return null;
    }

    private static string? ExtractHelpOrTooltip(FrameworkElement fe)
    {
        string? help = AutomationProperties.GetHelpText(fe);
        if (!string.IsNullOrWhiteSpace(help)) return help.Trim();

        object? rawTip = ToolTipService.GetToolTip(fe);
        string? tip = rawTip switch
        {
            string s => s,
            ToolTip { Content: string ts } => ts,
            ToolTip { Content: TextBlock tb } => tb.Text,
            TextBlock tb2 => tb2.Text,
            _ => null
        };
        return string.IsNullOrWhiteSpace(tip) ? null : tip.Trim();
    }

    private static string? SimplifyFont(string? source)
    {
        if (string.IsNullOrWhiteSpace(source)) return null;
        if (source.Contains("FluentSystemIcons-Regular", StringComparison.OrdinalIgnoreCase)) return "FluentSystemIcons-Regular";
        if (source.Contains("FluentSystemIcons-Filled", StringComparison.OrdinalIgnoreCase)) return "FluentSystemIcons-Filled";
        if (source.Contains("Segoe Fluent Icons", StringComparison.OrdinalIgnoreCase)) return "Segoe Fluent Icons";
        return source;
    }

    private static bool IsIconFont(string? simplified) =>
        simplified is "FluentSystemIcons-Regular" or "FluentSystemIcons-Filled" or "Segoe Fluent Icons" or "Segoe MDL2 Assets";

    private static bool IsZero(Thickness t) =>
        t.Left == 0 && t.Top == 0 && t.Right == 0 && t.Bottom == 0;

    private static string? FormatThickness(Thickness t)
    {
        if (IsZero(t)) return null;
        return string.Create(CultureInfo.InvariantCulture, $"{Math.Round(t.Top, 1)},{Math.Round(t.Right, 1)},{Math.Round(t.Bottom, 1)},{Math.Round(t.Left, 1)}");
    }

    private static string? FormatCornerRadius(CornerRadius r)
    {
        if (r.TopLeft == 0 && r.TopRight == 0 && r.BottomRight == 0 && r.BottomLeft == 0) return null;
        return string.Create(CultureInfo.InvariantCulture, $"{Math.Round(r.TopLeft, 1)},{Math.Round(r.TopRight, 1)},{Math.Round(r.BottomRight, 1)},{Math.Round(r.BottomLeft, 1)}");
    }

    private static Rect SafeBounds(FrameworkElement element, UIElement root, Point fallbackOffset = default)
    {
        try
        {
            var transform = element.TransformToVisual(root);
            return transform.TransformBounds(new Rect(0, 0, element.ActualWidth, element.ActualHeight));
        }
        catch
        {
            return new Rect(fallbackOffset.X, fallbackOffset.Y, element.ActualWidth, element.ActualHeight);
        }
    }

    private static Rect Intersect(Rect a, Rect b)
    {
        double x1 = Math.Max(a.X, b.X);
        double y1 = Math.Max(a.Y, b.Y);
        double x2 = Math.Min(a.X + a.Width, b.X + b.Width);
        double y2 = Math.Min(a.Y + a.Height, b.Y + b.Height);
        return x2 > x1 && y2 > y1 ? new Rect(x1, y1, x2 - x1, y2 - y1) : new Rect(0, 0, 0, 0);
    }

    private static Rect RoundRect(Rect r) =>
        new(Math.Round(r.X, 1), Math.Round(r.Y, 1), Math.Round(r.Width, 1), Math.Round(r.Height, 1));

    private static FrameworkElement? FindByName(DependencyObject root, string targetName)
    {
        int count = VisualTreeHelper.GetChildrenCount(root);
        for (int i = 0; i < count; i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is FrameworkElement fe && string.Equals(fe.Name, targetName, StringComparison.Ordinal))
                return fe;
            var nested = FindByName(child, targetName);
            if (nested != null) return nested;
        }
        return null;
    }

    private static void WriteRectObject(Utf8JsonWriter writer, double x, double y, double w, double h)
    {
        writer.WriteStartObject();
        writer.WriteNumber("x", Math.Round(x, 1));
        writer.WriteNumber("y", Math.Round(y, 1));
        writer.WriteNumber("w", Math.Round(w, 1));
        writer.WriteNumber("h", Math.Round(h, 1));
        writer.WriteEndObject();
    }

    private sealed record NodeEntry(
        string Type,
        string Name,
        string AutomationId,
        string? AutoName,
        string? HelpText,
        string Region,
        int Depth,
        Rect Rect,
        Rect ContentRect,
        string? Text,
        bool IsTrimmed,
        string? Glyph,
        string? ImageSource,
        string? FontFamily,
        double? FontSize,
        int? FontWeight,
        string? Fg,
        string? FgKey,
        string? Bg,
        string? BgKey,
        bool CustomBg,
        string? Border,
        string? BorderKey,
        bool CustomBorder,
        string? BorderThickness,
        string? CornerRadius,
        string? Padding,
        string? Orientation,
        double? Spacing,
        double? RowSpacing,
        double? ColSpacing,
        string? ControlKind,
        string? Label,
        bool? IsOn,
        bool? IsChecked,
        bool? IsEnabled)
    {
        public void WriteTo(Utf8JsonWriter w)
        {
            w.WriteStartObject();
            w.WriteString("type", Type);
            if (!string.IsNullOrEmpty(Name)) w.WriteString("name", Name);
            if (!string.IsNullOrEmpty(AutomationId)) w.WriteString("automationId", AutomationId);
            if (AutoName != null) w.WriteString("autoName", AutoName);
            if (HelpText != null) w.WriteString("helpText", HelpText);
            w.WriteString("region", Region);
            w.WriteNumber("depth", Depth);
            w.WritePropertyName("rect");
            WriteRectObject(w, Rect.X, Rect.Y, Rect.Width, Rect.Height);
            w.WritePropertyName("contentRect");
            WriteRectObject(w, ContentRect.X, ContentRect.Y, ContentRect.Width, ContentRect.Height);
            if (Text != null) w.WriteString("text", Text);
            if (IsTrimmed) w.WriteBoolean("isTrimmed", true);
            if (Glyph != null) w.WriteString("glyph", Glyph);
            if (ImageSource != null) w.WriteString("imageSource", ImageSource);
            if (FontFamily != null) w.WriteString("fontFamily", FontFamily);
            if (FontSize.HasValue) w.WriteNumber("fontSize", FontSize.Value);
            if (FontWeight.HasValue) w.WriteNumber("fontWeight", FontWeight.Value);
            if (Fg != null) w.WriteString("fg", Fg);
            if (FgKey != null) w.WriteString("fgKey", FgKey);
            if (Bg != null) w.WriteString("bg", Bg);
            if (BgKey != null) w.WriteString("bgKey", BgKey);
            if (CustomBg) w.WriteBoolean("customBg", true);
            if (Border != null) w.WriteString("border", Border);
            if (BorderKey != null) w.WriteString("borderKey", BorderKey);
            if (CustomBorder) w.WriteBoolean("customBorder", true);
            if (BorderThickness != null) w.WriteString("borderThickness", BorderThickness);
            if (CornerRadius != null) w.WriteString("cornerRadius", CornerRadius);
            if (Padding != null) w.WriteString("padding", Padding);
            if (Orientation != null) w.WriteString("orientation", Orientation);
            if (Spacing.HasValue) w.WriteNumber("spacing", Spacing.Value);
            if (RowSpacing.HasValue) w.WriteNumber("rowSpacing", RowSpacing.Value);
            if (ColSpacing.HasValue) w.WriteNumber("colSpacing", ColSpacing.Value);
            if (ControlKind != null) w.WriteString("controlKind", ControlKind);
            if (Label != null) w.WriteString("label", Label);
            if (IsOn.HasValue) w.WriteBoolean("isOn", IsOn.Value);
            if (IsChecked.HasValue) w.WriteBoolean("isChecked", IsChecked.Value);
            if (IsEnabled.HasValue)
            {
                w.WriteBoolean("isEnabled", IsEnabled.Value);
                if (!IsEnabled.Value) w.WriteBoolean("disabled", true);
            }
            w.WriteEndObject();
        }
    }
}
#endif
