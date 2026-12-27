using ExHyperV.App.UI.Shared.Appearance;
using Microsoft.UI;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Windows.Foundation;
using Windows.UI;
using Windows.UI.ViewManagement;

namespace ExHyperV.App.UI.Shared.Controls;

internal sealed partial class SettingsSegmentedPill : UserControl
{
    private const double ColumnSpacing = 4;
    private const double ThumbAnimationMilliseconds = 167;
    private static readonly UISettings SystemUiSettings = new();

    private readonly Border track = new()
    {
        CornerRadius = new CornerRadius(6),
        Padding = new Thickness(3),
        BorderThickness = new Thickness(1),
        Height = 38
    };
    private readonly Grid buttonsGrid = new() { ColumnSpacing = ColumnSpacing };
    private readonly Border thumb = new()
    {
        CornerRadius = new CornerRadius(4),
        BorderThickness = new Thickness(0),
        HorizontalAlignment = HorizontalAlignment.Left,
        VerticalAlignment = VerticalAlignment.Stretch,
        Visibility = Visibility.Collapsed,
        IsHitTestVisible = false,
        RenderTransformOrigin = new Point(0, 0),
        RenderTransform = new CompositeTransform()
    };
    private readonly List<PillItem> items = [];
    private Storyboard? thumbStoryboard;
    private bool thumbInitialized;
    private object? selectedValue;
    private bool controlEnabled = true;

    private sealed class PillItem
    {
        public required Border Root { get; init; }
        public required TextBlock Text { get; init; }
        public required object Value { get; init; }
        public required bool Enabled { get; init; }
        public bool IsHovered { get; set; }
    }

    public event Action<object?>? SelectionChanged;

    public SettingsSegmentedPill()
    {
        track.Child = buttonsGrid;
        Content = track;
        IsTabStop = true;
        UseSystemFocusVisuals = true;
        buttonsGrid.SizeChanged += (_, _) => UpdateThumb(animate: false);
        ApplyThemeBrushes();
        ActualThemeChanged += (_, _) => ApplyThemeBrushes();
        Loaded += (_, _) =>
        {
            if (Application.Current is App { Appearance: { } appearance })
            {
                appearance.Changed -= OnAppearanceChanged;
                appearance.Changed += OnAppearanceChanged;
            }
            ApplyThemeBrushes();
            UpdateThumb(animate: false);
        };
        Unloaded += (_, _) =>
        {
            if (Application.Current is App { Appearance: { } appearance })
                appearance.Changed -= OnAppearanceChanged;
            thumbStoryboard?.Stop();
            thumbStoryboard = null;
        };
        IsEnabledChanged += (_, _) =>
        {
            UpdateVisualStates();
            UpdateThumb(animate: false);
        };
        KeyDown += OnPillKeyDown;
    }

    private void OnAppearanceChanged(object? sender, EventArgs e) =>
        DispatcherQueue.TryEnqueue(ApplyThemeBrushes);

    private void OnPillKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (!controlEnabled || !IsEnabled || items.Count == 0) return;
        int step = e.Key switch
        {
            Windows.System.VirtualKey.Left or Windows.System.VirtualKey.Up => -1,
            Windows.System.VirtualKey.Right or Windows.System.VirtualKey.Down => 1,
            _ => 0
        };
        if (step == 0) return;
        int current = items.FindIndex(item => Equals(item.Value, selectedValue));
        for (int offset = 1; offset <= items.Count; offset++)
        {
            int idx = ((current < 0 ? 0 : current) + step * offset + items.Count * 2) % items.Count;
            if (!items[idx].Enabled || Equals(selectedValue, items[idx].Value)) continue;
            selectedValue = items[idx].Value;
            UpdateVisualStates();
            UpdateThumb(animate: true);
            SelectionChanged?.Invoke(selectedValue);
            e.Handled = true;
            return;
        }
    }

    public void SetControlEnabled(bool enabled)
    {
        controlEnabled = enabled;
        IsEnabled = enabled;
        UpdateVisualStates();
        UpdateThumb(animate: false);
    }

    public object? SelectedValue
    {
        get => selectedValue;
        set
        {
            if (Equals(selectedValue, value)) return;
            selectedValue = value;
            UpdateVisualStates();
            UpdateThumb(animate: false);
        }
    }

    internal bool IsOptionSelected(Border optionRoot)
    {
        foreach (var item in items)
        {
            if (ReferenceEquals(item.Root, optionRoot))
                return Equals(item.Value, selectedValue);
        }
        return false;
    }

    public void SetOptions(IEnumerable<SettingOption> options)
    {
        items.Clear();
        buttonsGrid.Children.Clear();
        buttonsGrid.ColumnDefinitions.Clear();
        thumbStoryboard?.Stop();
        thumbStoryboard = null;
        thumb.Visibility = Visibility.Collapsed;
        thumb.Width = 0;
        ((CompositeTransform)thumb.RenderTransform).TranslateX = 0;
        thumbInitialized = false;

        var list = options.ToList();
        for (int i = 0; i < list.Count; i++)
            buttonsGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        Grid.SetColumnSpan(thumb, Math.Max(1, list.Count));
        buttonsGrid.Children.Add(thumb);

        for (int i = 0; i < list.Count; i++)
        {
            var opt = list[i];
            var label = new TextBlock
            {
                Text = opt.Label,
                FontSize = 13,
                Margin = new Thickness(0, 1.5, 0, 0),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis
            };
            var pill = new Border
            {
                Child = label,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                VerticalAlignment = VerticalAlignment.Stretch,
                Padding = new Thickness(8, 0, 8, 0),
                CornerRadius = new CornerRadius(4),
                BorderThickness = new Thickness(1),
                Background = new SolidColorBrush(Colors.Transparent),
                BorderBrush = new SolidColorBrush(Colors.Transparent)
            };

            var item = new PillItem { Root = pill, Text = label, Value = opt.Value, Enabled = opt.Enabled };
            pill.SizeChanged += (_, _) => UpdateThumb(animate: false);
            pill.PointerEntered += (_, _) =>
            {
                item.IsHovered = true;
                UpdateVisualStates();
            };
            pill.PointerExited += (_, _) =>
            {
                item.IsHovered = false;
                UpdateVisualStates();
            };
            pill.PointerPressed += (_, e) =>
            {
                if (!controlEnabled || !IsEnabled || !item.Enabled) return;
                if (!e.GetCurrentPoint(pill).Properties.IsLeftButtonPressed) return;
                if (Equals(selectedValue, item.Value)) return;
                selectedValue = item.Value;
                UpdateVisualStates();
                UpdateThumb(animate: true);
                SelectionChanged?.Invoke(selectedValue);
            };

            Grid.SetColumn(pill, i);
            buttonsGrid.Children.Add(pill);
            items.Add(item);
        }
        UpdateVisualStates();
        UpdateThumb(animate: false);
    }

    private void ApplyThemeBrushes()
    {
        bool isLight = ActualTheme == ElementTheme.Light;
        track.Background = new SolidColorBrush(isLight ? Color.FromArgb(14, 0, 0, 0) : Color.FromArgb(62, 0, 0, 0));
        track.BorderBrush = new SolidColorBrush(isLight ? Color.FromArgb(18, 0, 0, 0) : Color.FromArgb(16, 255, 255, 255));
        UpdateVisualStates();
    }

    private void UpdateVisualStates()
    {
        bool activeControl = controlEnabled && IsEnabled;
        var primaryFg = ThemeHelper.ThemeBrush(this, "TextFillColorPrimaryBrush");
        var secondaryFg = ThemeHelper.ThemeBrush(this, "TextFillColorSecondaryBrush");
        var disabledFg = ThemeHelper.ThemeBrush(this, "TextFillColorDisabledBrush");
        var activeFg = ThemeHelper.ThemeBrush(this, "VmHeaderForegroundBrush");
        var hoverBg = ThemeHelper.ThemeBrush(this, "SubtleFillColorSecondaryBrush");
        var transparent = new SolidColorBrush(Colors.Transparent);

        var activeThumbBrush = ThemeHelper.ThemeBrush(this, "VmHeaderCheckedBrush");
        var selectedItem = selectedValue is null ? null : items.FirstOrDefault(i => Equals(i.Value, selectedValue));
        bool thumbActive = activeControl && (selectedItem?.Enabled ?? true);
        thumb.Background = thumbActive ? activeThumbBrush : ThemeHelper.ThemeBrush(this, "ControlFillColorDisabledBrush");
        thumb.BorderBrush = thumbActive ? transparent : ThemeHelper.ThemeBrush(this, "ControlStrokeColorDefaultBrush");
        thumb.BorderThickness = thumbActive ? new Thickness(0) : new Thickness(1);
        thumb.Opacity = thumbActive ? 1.0 : 0.55;

        bool isLight = ActualTheme == ElementTheme.Light;
        foreach (var item in items)
        {
            bool effectiveEnabled = activeControl && item.Enabled;
            bool active = Equals(item.Value, selectedValue);
            item.Root.Background = effectiveEnabled && !active && item.IsHovered ? hoverBg : transparent;
            item.Root.BorderBrush = transparent;
            item.Text.Foreground = !effectiveEnabled
                ? (active ? secondaryFg : disabledFg)
                : active ? activeFg
                : (isLight || item.IsHovered) ? primaryFg : secondaryFg;
            item.Text.FontWeight = FontWeights.Normal;
        }
    }

    private void UpdateThumb(bool animate)
    {
        int index = selectedValue is null ? -1 : items.FindIndex(item => Equals(item.Value, selectedValue));
        if (!IsLoaded || index < 0 || items.Count == 0 || buttonsGrid.ActualWidth <= 0)
        {
            if (index < 0)
            {
                thumbStoryboard?.Stop();
                thumbStoryboard = null;
                thumb.Visibility = Visibility.Collapsed;
                thumbInitialized = false;
            }
            return;
        }

        var targetRoot = items[index].Root;
        double targetWidth = targetRoot.ActualWidth;
        if (targetWidth <= 0) return;

        thumb.Visibility = Visibility.Visible;
        Grid.SetColumnSpan(thumb, Math.Max(1, items.Count));
        double targetX = targetRoot.TransformToVisual(buttonsGrid).TransformPoint(new Point(0, 0)).X;
        thumb.Width = targetWidth;

        var transform = (CompositeTransform)thumb.RenderTransform;
        bool shouldAnimate = animate && thumbInitialized && SystemUiSettings.AnimationsEnabled;
        if (!shouldAnimate)
        {
            thumbStoryboard?.Stop();
            thumbStoryboard = null;
            transform.TranslateX = targetX;
            thumbInitialized = true;
            return;
        }

        double fromX = transform.TranslateX;
        if (Math.Abs(fromX - targetX) < 0.25)
        {
            thumbStoryboard?.Stop();
            thumbStoryboard = null;
            transform.TranslateX = targetX;
            return;
        }

        thumbStoryboard?.Stop();
        transform.TranslateX = targetX;
        var animation = new DoubleAnimation
        {
            From = fromX,
            To = targetX,
            Duration = TimeSpan.FromMilliseconds(ThumbAnimationMilliseconds),
            FillBehavior = FillBehavior.Stop,
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
        };
        Storyboard.SetTarget(animation, thumb);
        Storyboard.SetTargetProperty(animation, "(UIElement.RenderTransform).(CompositeTransform.TranslateX)");
        thumbStoryboard = new Storyboard { Children = { animation } };
        thumbStoryboard.Begin();
    }
}
