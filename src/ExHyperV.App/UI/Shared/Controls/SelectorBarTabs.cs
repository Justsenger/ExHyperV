using System.Runtime.CompilerServices;
using ExHyperV.App.UI.Shared.Appearance;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.Foundation;

namespace ExHyperV.App.UI.Shared.Controls;

internal sealed record TabIcon(string Glyph, string FontFamily = AppFonts.SegoeName, double Rotation = 0);

internal static class SelectorBarTabs
{
    private const double ExpandedPillWidth = 8d;
    private static readonly ConditionalWeakTable<SelectorBar, BarBridge> Bridges = new();

    private sealed class BarBridge
    {
        private readonly SelectorBar bar;
        private ScrollViewer? scroll;
        private bool appearanceHooked;
        private bool scrollHooked;
        private bool visibilityQueued;
        private double? wheelTarget;

        public BarBridge(SelectorBar bar)
        {
            this.bar = bar;
            bar.SelectionChanged += OnSelectionChanged;
            bar.ActualThemeChanged += OnActualThemeChanged;
            bar.Loaded += OnLoaded;
            bar.Unloaded += OnUnloaded;
            if (bar.IsLoaded) AttachAppearance();
        }

        public void AttachScroll(ScrollViewer scrollViewer)
        {
            if (ReferenceEquals(scroll, scrollViewer) && scrollHooked) return;
            scroll = scrollViewer;
            scrollHooked = true;
            bar.AddHandler(UIElement.PointerWheelChangedEvent, new PointerEventHandler(OnPointerWheelChanged), true);
            scrollViewer.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler((_, _) => wheelTarget = null), true);
            scrollViewer.ViewChanged += (_, args) =>
            {
                if (!args.IsIntermediate && wheelTarget is double target && Math.Abs(scrollViewer.HorizontalOffset - target) < .5)
                    wheelTarget = null;
            };
            scrollViewer.SizeChanged += (_, _) => QueueSelectedIntoView();
            bar.SizeChanged += (_, _) => QueueSelectedIntoView();
            QueueSelectedIntoView();
        }

        private void OnLoaded(object sender, RoutedEventArgs e)
        {
            AttachAppearance();
            UpdateSelectionBackground(bar);
            QueueSelectedIntoView();
        }

        private void OnUnloaded(object sender, RoutedEventArgs e) => DetachAppearance();

        private void AttachAppearance()
        {
            if (appearanceHooked || Application.Current is not App { Appearance: { } appearance }) return;
            appearance.Changed += OnAppearanceChanged;
            appearanceHooked = true;
        }

        private void DetachAppearance()
        {
            if (!appearanceHooked) return;
            if (Application.Current is App { Appearance: { } appearance })
                appearance.Changed -= OnAppearanceChanged;
            appearanceHooked = false;
        }

        private void OnAppearanceChanged(object? sender, EventArgs e) =>
            bar.DispatcherQueue.TryEnqueue(() => UpdateSelectionBackground(bar));

        private void OnSelectionChanged(SelectorBar sender, SelectorBarSelectionChangedEventArgs args)
        {
            UpdateSelectionBackground(sender);
            QueueSelectedIntoView();
        }

        private void OnActualThemeChanged(FrameworkElement sender, object args) =>
            UpdateSelectionBackground(bar);

        public void QueueSelectedIntoView()
        {
            if (scroll == null || visibilityQueued) return;
            visibilityQueued = true;
            if (!bar.DispatcherQueue.TryEnqueue(() => { visibilityQueued = false; EnsureSelectedVisible(); }))
                visibilityQueued = false;
        }

        private void EnsureSelectedVisible()
        {
            if (scroll == null || !bar.IsLoaded || bar.SelectedItem is not { } item) return;
            if (scroll.ViewportWidth <= 0 || item.ActualWidth <= 0) return;
            double left = item.TransformToVisual(bar).TransformPoint(new Point()).X;
            double right = left + item.ActualWidth;
            double offset = scroll.HorizontalOffset;
            if (left < offset || item.ActualWidth > scroll.ViewportWidth) offset = left;
            else if (right > offset + scroll.ViewportWidth) offset = right - scroll.ViewportWidth;
            else return;
            wheelTarget = null;
            scroll.ChangeView(Math.Clamp(offset, 0, scroll.ScrollableWidth), null, null, disableAnimation: true);
        }

        private void OnPointerWheelChanged(object sender, PointerRoutedEventArgs args)
        {
            if (scroll == null || !bar.IsEnabled || scroll.ScrollableWidth <= 0) return;
            var properties = args.GetCurrentPoint(bar).Properties;
            if (properties.IsHorizontalMouseWheel)
            {
                wheelTarget = null;
                return;
            }
            if (properties.MouseWheelDelta == 0) return;
            double target = Math.Clamp((wheelTarget ?? scroll.HorizontalOffset) - properties.MouseWheelDelta * (80d / 120), 0, scroll.ScrollableWidth);
            wheelTarget = target;
            if (!scroll.ChangeView(target, null, null, disableAnimation: true)) wheelTarget = null;
            args.Handled = true;
        }
    }

    private static BarBridge EnsureBridge(SelectorBar bar) => Bridges.GetValue(bar, static b => new BarBridge(b));

    public static void AttachHorizontalScroll(this SelectorBar bar, ScrollViewer scroll) =>
        EnsureBridge(bar).AttachScroll(scroll);

    public static void SetItems(this SelectorBar bar, params string[] titles)
    {
        var bridge = EnsureBridge(bar);
        bar.Items.Clear();
        foreach (string title in titles)
        {
            var item = new SelectorBarItem { Text = title };
            item.Resources["SelectorBarItemPillWidth"] = ExpandedPillWidth;
            bar.Items.Add(item);
        }
        UpdateSelectionBackground(bar);
        bridge.QueueSelectedIntoView();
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
                RenderTransformOrigin = new Point(.5, .5),
                RenderTransform = new RotateTransform { Angle = icon.Rotation }
            };
        }
    }

    public static void Select(this SelectorBar bar, int index)
    {
        if (index < 0 || index >= bar.Items.Count) return;
        bar.SelectedItem = bar.Items[index];
        UpdateSelectionBackground(bar);
        EnsureBridge(bar).QueueSelectedIntoView();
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
