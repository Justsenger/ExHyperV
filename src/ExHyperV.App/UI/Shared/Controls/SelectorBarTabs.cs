using ExHyperV.App.UI.Shared.Appearance;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace ExHyperV.App.UI.Shared.Controls;

internal sealed record TabIcon(string Glyph, string FontFamily = AppFonts.SegoeName, double Rotation = 0);

internal static class SelectorBarTabs
{
    private const double ExpandedPillWidth = 8d;

    public static void SetItems(this SelectorBar bar, params string[] titles)
    {
        bar.Items.Clear();
        foreach (string title in titles)
        {
            var item = new SelectorBarItem { Text = title };
            item.Resources["SelectorBarItemPillWidth"] = ExpandedPillWidth;
            bar.Items.Add(item);
        }
        bar.SelectionChanged -= OnSelectionChanged;
        bar.SelectionChanged += OnSelectionChanged;
        bar.ActualThemeChanged -= OnActualThemeChanged;
        bar.ActualThemeChanged += OnActualThemeChanged;
        UpdateSelectionBackground(bar);
    }

    private static void OnSelectionChanged(SelectorBar sender, SelectorBarSelectionChangedEventArgs args) =>
        UpdateSelectionBackground(sender);

    private static void OnActualThemeChanged(FrameworkElement sender, object args)
    {
        if (sender is SelectorBar bar) UpdateSelectionBackground(bar);
    }

    private static void UpdateSelectionBackground(SelectorBar bar)
    {
        int selected = bar.SelectedIndex();
        Brush accent = ThemeHelper.ThemeBrush(bar, "VmAccentBrush");
        for (int i = 0; i < bar.Items.Count; i++)
        {
            var item = bar.Items[i];
            item.Resources["SelectorBarItemPillFill"] = accent;
            item.Background = i == selected
                ? ThemeHelper.ThemeBrush(bar, "SelectorBarItemBackgroundSelected")
                : null;
        }
    }

    public static void SetGlyphs(this SelectorBar bar, params string[] values) =>
        bar.SetIcons(values.Select(value => new TabIcon(value)).ToArray());

    public static void SetIcons(this SelectorBar bar, params TabIcon[] icons)
    {
        for (int i = 0; i < bar.Items.Count; i++)
        {
            if (i >= icons.Length || string.IsNullOrEmpty(icons[i].Glyph))
            {
                bar.Items[i].Icon = null;
                continue;
            }
            var icon = icons[i];
            bar.Items[i].Icon = new FontIcon
            {
                Glyph = icon.Glyph,
                FontSize = 16,
                FontFamily = AppFonts.Resolve(icon.FontFamily),
                RenderTransformOrigin = new Windows.Foundation.Point(.5, .5),
                RenderTransform = new RotateTransform { Angle = icon.Rotation }
            };
        }
    }

    public static void Select(this SelectorBar bar, int index)
    {
        if (index < 0 || index >= bar.Items.Count) return;
        bar.SelectedItem = bar.Items[index];
        UpdateSelectionBackground(bar);
    }

    public static int SelectedIndex(this SelectorBar bar)
    {
        if (bar.SelectedItem is not { } selected) return -1;
        for (int i = 0; i < bar.Items.Count; i++)
        {
            if (ReferenceEquals(bar.Items[i], selected)) return i;
        }
        return -1;
    }
}
