using ExHyperV.App.UI.Pages.VirtualMachines.Dashboard;
using ExHyperV.App.UI.Shared.Appearance;
using ExHyperV.App.UI.Shared.Controls;
using ExHyperV.App.UI.Shared.Feedback;
using ExHyperV.Services;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.UI.Xaml.Shapes;
using Windows.Foundation;
using Windows.UI;

namespace ExHyperV.App.UI.Pages.VirtualMachines;

public sealed partial class VmAddView
{
    private enum StepState { Pending, Active, Done, Skipped, Busy, Error }

    private StepState StateOf(int number)
    {
        if (number > step) return StepState.Pending;
        if (number < step) return number == 1 && mediaPath.Length == 0 && !(submitted && receipt == null)
            ? StepState.Skipped : StepState.Done;
        if (step == 3) return creating ? StepState.Busy : ready ? StepState.Done : StepState.Error;
        if (step != 4 || !submitted) return StepState.Active;
        if (installError || installStatus?.Phase is WindowsInstallPhase.OutcomeUnknown or WindowsInstallPhase.CleanupPending)
            return StepState.Error;
        return installStatus?.Phase is WindowsInstallPhase.Completed or WindowsInstallPhase.Exited ? StepState.Done : StepState.Busy;
    }

    private static SolidColorBrush Rgb(byte r, byte g, byte b) => new(Color.FromArgb(255, r, g, b));
    private static Brush ErrorBrush() => Rgb(0xF8, 0x71, 0x71);

    private static TextBlock BadgeNumber(int number, Brush foreground) => new()
    {
        Text = number.ToString(), FontSize = 11, FontWeight = FontWeights.SemiBold, Foreground = foreground,
        HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center
    };

    private void PaintStep(int index, StepState state)
    {
        var label = stepLabels[index];
        var badge = stepBadges[index];
        badge.Width = badge.Height = state == StepState.Skipped ? 16 : 18;
        badge.Opacity = state == StepState.Skipped ? 0.85 : 1;
        var muted = BrushFor("TextFillColorTertiaryBrush");
        var transparent = BrushFor("SubtleFillColorTransparentBrush");
        switch (state)
        {
            case StepState.Active:
                badge.Background = BrushFor("AccentFillColorDefaultBrush");
                badge.Child = BadgeNumber(index + 1, BrushFor("TextOnAccentFillColorPrimaryBrush"));
                label.FontWeight = FontWeights.SemiBold;
                label.Foreground = BrushFor("TextFillColorPrimaryBrush");
                label.Opacity = 1;
                break;
            case StepState.Done:
                badge.Background = transparent;
                badge.Child = FloatingNoticeBanner.CreateNoticeBadge(ActualTheme, InfoBarSeverity.Success, size: 16);
                label.FontWeight = FontWeights.SemiBold;
                label.Foreground = BrushFor("TextFillColorSecondaryBrush");
                label.Opacity = 1;
                break;
            case StepState.Skipped:
                badge.Background = BrushFor("TextFillColorSecondaryBrush");
                badge.Child = new FontIcon
                {
                    FontFamily = AppFonts.SegoeFluent, Glyph = "\uE893", FontSize = 10,
                    Foreground = ActualTheme == ElementTheme.Light ? Rgb(255, 255, 255) : Rgb(0, 0, 0)
                };
                label.FontWeight = FontWeights.Normal;
                label.Foreground = BrushFor("TextFillColorSecondaryBrush");
                label.Opacity = 0.85;
                break;
            case StepState.Error:
                badge.Background = transparent;
                badge.Child = FloatingNoticeBanner.CreateNoticeBadge(ActualTheme, InfoBarSeverity.Error, size: 16);
                label.FontWeight = FontWeights.SemiBold;
                label.Foreground = ActualTheme == ElementTheme.Light ? Rgb(0xC4, 0x2B, 0x1C) : Rgb(0xFF, 0x99, 0xA4);
                label.Opacity = 1;
                break;
            case StepState.Busy:
                badge.Background = transparent;
                badge.Child = BusyRing();
                label.FontWeight = FontWeights.SemiBold;
                label.Foreground = BrushFor("TextFillColorPrimaryBrush");
                label.Opacity = 1;
                break;
            default:
                badge.Background = transparent;
                badge.Child = BadgeNumber(index + 1, muted);
                label.FontWeight = FontWeights.Medium;
                label.Foreground = muted;
                label.Opacity = 1;
                break;
        }
    }

    private Grid BusyRing()
    {
        var host = new Grid { Width = 16, Height = 16, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        var accent = BrushFor("VmAccentBrush");
        host.Children.Add(new Ellipse { Width = 16, Height = 16, Stroke = accent, StrokeThickness = 2, Opacity = 0.26 });
        var rotate = new RotateTransform { CenterX = 8, CenterY = 8 };
        var figure = new PathFigure { StartPoint = new Point(8, 1) };
        figure.Segments.Add(new ArcSegment
        {
            Point = new Point(15, 8),
            Size = new Size(7, 7),
            SweepDirection = SweepDirection.Clockwise
        });
        var arc = new Microsoft.UI.Xaml.Shapes.Path
        {
            Width = 16,
            Height = 16,
            Stroke = accent,
            StrokeThickness = 2,
            StrokeStartLineCap = PenLineCap.Round,
            StrokeEndLineCap = PenLineCap.Round,
            RenderTransform = rotate,
            Data = new PathGeometry { Figures = { figure } }
        };
        var spin = new DoubleAnimation
        {
            From = 0,
            To = 360,
            Duration = new Duration(TimeSpan.FromMilliseconds(900)),
            RepeatBehavior = RepeatBehavior.Forever
        };
        var board = new Storyboard();
        Storyboard.SetTarget(spin, arc);
        Storyboard.SetTargetProperty(spin, "(UIElement.RenderTransform).(RotateTransform.Angle)");
        board.Children.Add(spin);
        host.Children.Add(arc);
        host.Loaded += (_, _) => board.Begin();
        host.Unloaded += (_, _) => board.Stop();
        return host;
    }

    private sealed class PreviewPanel
    {
        private readonly Func<string, Brush> brushFor;
        private readonly Border panel;
        private readonly Grid monitor = new() { Width = 144, Height = 132, HorizontalAlignment = HorizontalAlignment.Center };
        private readonly Border neck = new()
        {
            Width = 22, Height = 21, Margin = new Thickness(0, 0, 0, 6),
            VerticalAlignment = VerticalAlignment.Bottom, Background = Rgb(0x77, 0x77, 0x77)
        };
        private readonly Border baseStand = new()
        {
            Width = 78, Height = 6, CornerRadius = new CornerRadius(3),
            VerticalAlignment = VerticalAlignment.Bottom, Background = Rgb(0x99, 0x99, 0x99)
        };
        private readonly Border screenOuter;
        private readonly Border screenInner;
        private readonly Image icon = new() { Width = 54, Height = 54 };
        private readonly Image liveImage = new()
        {
            Stretch = Stretch.Uniform,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch,
            Visibility = Visibility.Collapsed
        };
        private readonly Border hoverCta;
        private readonly Button liveToggleButton;
        private readonly FontIcon liveToggleIcon = new() { FontSize = 13, VerticalAlignment = VerticalAlignment.Center };
        private readonly TextBlock liveToggleLabel = new() { FontSize = 12, VerticalAlignment = VerticalAlignment.Center };
        private readonly TextBlock heading = Label("", 16);
        private readonly TextBlock description = Label("");
        private readonly EnergyProgressBar bar = new() { Width = 260, Height = 12, HorizontalAlignment = HorizontalAlignment.Center };

        private bool liveAvailable, liveEnabled, hasLiveFrame, monitorHovered, forceHoverCta;
        private bool IsLiveExpanded => liveAvailable && liveEnabled && hasLiveFrame;

        public event Action? LiveToggleRequested;
        public event Action? MonitorClicked;

        public PreviewPanel(Func<string, Brush> brushFor)
        {
            this.brushFor = brushFor;

            var ctaRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 5, VerticalAlignment = VerticalAlignment.Center };
            ctaRow.Children.Add(new FontIcon
            {
                Glyph = "\uE8A7", FontSize = 11,
                Foreground = new SolidColorBrush(Color.FromArgb(255, 255, 255, 255)),
                VerticalAlignment = VerticalAlignment.Center
            });
            ctaRow.Children.Add(new TextBlock
            {
                Text = T("Wizard_OpenFullConsole"), FontSize = 11,
                Foreground = new SolidColorBrush(Color.FromArgb(255, 255, 255, 255)),
                VerticalAlignment = VerticalAlignment.Center
            });
            hoverCta = new Border
            {
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Bottom,
                Margin = new Thickness(10),
                Padding = new Thickness(10, 4, 10, 4),
                CornerRadius = new CornerRadius(6),
                Background = new SolidColorBrush(Color.FromArgb(214, 14, 18, 28)),
                BorderBrush = new SolidColorBrush(Color.FromArgb(48, 255, 255, 255)),
                BorderThickness = new Thickness(1),
                IsHitTestVisible = false,
                Visibility = Visibility.Collapsed,
                Child = ctaRow
            };

            var screenContent = new Grid();
            screenContent.Children.Add(icon);
            screenContent.Children.Add(liveImage);
            screenContent.Children.Add(hoverCta);

            screenInner = new Border
            {
                CornerRadius = new CornerRadius(3),
                Background = Rgb(0x0B, 0x0B, 0x0B),
                BorderBrush = new SolidColorBrush(Color.FromArgb(13, 255, 255, 255)),
                BorderThickness = new Thickness(1),
                Child = screenContent
            };
            screenOuter = new Border
            {
                Height = 106,
                VerticalAlignment = VerticalAlignment.Top,
                CornerRadius = new CornerRadius(7),
                BorderThickness = new Thickness(6),
                BorderBrush = Rgb(0x14, 0x14, 0x14),
                Background = Rgb(0x14, 0x14, 0x14),
                Child = screenInner
            };

            monitor.Children.Add(neck);
            monitor.Children.Add(baseStand);
            monitor.Children.Add(screenOuter);
            monitor.PointerEntered += (_, _) => { monitorHovered = true; ApplyMonitorGeometry(); };
            monitor.PointerExited += (_, _) => { monitorHovered = false; ApplyMonitorGeometry(); };
            monitor.Tapped += (_, _) => { if (liveAvailable) MonitorClicked?.Invoke(); };

            var toggleRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Center };
            toggleRow.Children.Add(liveToggleIcon);
            toggleRow.Children.Add(liveToggleLabel);
            liveToggleButton = new Button
            {
                Content = toggleRow,
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Top,
                Margin = new Thickness(4),
                Height = 28,
                MinHeight = 28,
                Padding = new Thickness(10, 0, 10, 0),
                CornerRadius = new CornerRadius(6),
                BorderThickness = new Thickness(1),
                Visibility = Visibility.Collapsed
            };
            liveToggleButton.Click += (_, _) => LiveToggleRequested?.Invoke();

            heading.TextAlignment = TextAlignment.Center;
            heading.FontWeight = FontWeights.SemiBold;
            description.TextAlignment = TextAlignment.Center;

            var stack = new StackPanel
            {
                Spacing = 10, Padding = new Thickness(16), MaxWidth = 560,
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center
            };
            stack.Children.Add(monitor);
            stack.Children.Add(heading);
            stack.Children.Add(description);
            stack.Children.Add(bar);

            var stageHost = new Grid();
            stageHost.Children.Add(stack);
            stageHost.Children.Add(liveToggleButton);

            panel = new Border
            {
                Child = stageHost, Padding = new Thickness(12), CornerRadius = new CornerRadius(8),
                MinHeight = 240, BorderThickness = new Thickness(1),
                HorizontalAlignment = HorizontalAlignment.Stretch,
                VerticalAlignment = VerticalAlignment.Stretch,
                Background = brushFor("VmCardBrush"), BorderBrush = brushFor("VmStrokeBrush")
            };
            panel.SizeChanged += (_, _) => { if (IsLiveExpanded) ApplyMonitorGeometry(); };
        }

        public void Reset()
        {
            ClearLiveFrame();
            SetLivePreview(available: false, enabled: false, hasFrame: false);
            bar.SetState(0, active: false, error: false, snap: true);
        }

        public void SetLiveFrame(ImageSource? source)
        {
            liveImage.Source = source;
            hasLiveFrame = source != null;
            ApplyMonitorGeometry();
        }

        public void ClearLiveFrame()
        {
            liveImage.Source = null;
            hasLiveFrame = false;
            forceHoverCta = false;
            ApplyMonitorGeometry();
        }

        public void SetLivePreview(bool available, bool enabled, bool hasFrame, bool forceShowHoverCta = false)
        {
            liveAvailable = available;
            liveEnabled = enabled;
            hasLiveFrame = hasFrame && liveImage.Source != null;
            forceHoverCta = forceShowHoverCta;
            liveToggleButton.Visibility = Show(available);
            if (available)
            {
                liveToggleIcon.Glyph = enabled ? AppFonts.HidePreviewGlyph : "\uE7B3";
                liveToggleLabel.Text = T(enabled ? "Wizard_SimpleIcon" : "Wizard_LivePreview");
                string tip = T(enabled ? "Wizard_ShowSimpleIconTip" : "Wizard_ShowLivePreviewTip");
                ToolTipService.SetToolTip(liveToggleButton, tip);
                AutomationProperties.SetName(liveToggleButton, liveToggleLabel.Text);
            }
            ApplyMonitorGeometry();
        }

        private void ApplyMonitorGeometry()
        {
            bool expanded = IsLiveExpanded;
            var accent = brushFor("VmAccentBrush");
            if (expanded)
            {
                double availW = panel.ActualWidth > 0 ? panel.ActualWidth - 48 : 480;
                double availH = panel.ActualHeight > 0 ? panel.ActualHeight - 130 : 360;
                double width = Math.Clamp(Math.Min(480, Math.Min(availW, availH * 4.0 / 3.0)), 260, 480);
                double height = Math.Round(width * 3.0 / 4.0);
                monitor.Width = Math.Round(width);
                monitor.Height = height;
                screenOuter.Height = height;
                screenOuter.CornerRadius = new CornerRadius(10);
                screenOuter.BorderThickness = new Thickness(2);
                screenOuter.Background = Rgb(0x08, 0x0B, 0x12);
                screenOuter.BorderBrush = monitorHovered || forceHoverCta
                    ? accent
                    : new SolidColorBrush(Color.FromArgb(38, 255, 255, 255));
                screenInner.CornerRadius = new CornerRadius(8);
                screenInner.Background = Rgb(0x05, 0x07, 0x0C);
                screenInner.BorderBrush = new SolidColorBrush(Color.FromArgb(16, 255, 255, 255));
                neck.Visibility = Visibility.Collapsed;
                baseStand.Visibility = Visibility.Collapsed;
                icon.Visibility = Visibility.Collapsed;
                liveImage.Visibility = Visibility.Visible;
                hoverCta.Visibility = Show(monitorHovered || forceHoverCta);
                heading.FontSize = 14;
                ToolTipService.SetToolTip(monitor, T("Wizard_OpenFullConsole"));
            }
            else
            {
                monitor.Width = 144;
                monitor.Height = 132;
                screenOuter.Height = 106;
                screenOuter.CornerRadius = new CornerRadius(7);
                screenOuter.BorderThickness = new Thickness(6);
                screenOuter.Background = Rgb(0x14, 0x14, 0x14);
                screenOuter.BorderBrush = monitorHovered && liveAvailable ? accent : Rgb(0x14, 0x14, 0x14);
                screenInner.CornerRadius = new CornerRadius(3);
                screenInner.Background = Rgb(0x0B, 0x0B, 0x0B);
                screenInner.BorderBrush = new SolidColorBrush(Color.FromArgb(13, 255, 255, 255));
                neck.Visibility = Visibility.Visible;
                baseStand.Visibility = Visibility.Visible;
                icon.Visibility = Visibility.Visible;
                liveImage.Visibility = Visibility.Collapsed;
                hoverCta.Visibility = Visibility.Collapsed;
                heading.FontSize = 16;
                ToolTipService.SetToolTip(monitor, liveAvailable ? T("Wizard_ShowLivePreviewTip") : null);
            }
        }

        public void UpdateProgress(double percentage, string title, bool active)
        {
            heading.Text = title;
            description.Text = "";
            description.Visibility = Visibility.Collapsed;
            AutomationProperties.SetName(bar, title);
            bar.SetState(percentage, active);
        }

        public UIElement Update(string title, string detail, StepState state, double percentage, ImageSource iconSource,
            Brush cardBrush, Brush strokeBrush, Brush primaryBrush, Brush secondaryBrush, bool snap, bool showReason)
        {
            panel.Background = cardBrush;
            panel.BorderBrush = strokeBrush;
            liveToggleButton.Background = cardBrush;
            liveToggleButton.BorderBrush = strokeBrush;
            liveToggleButton.Foreground = secondaryBrush;
            liveToggleIcon.Foreground = secondaryBrush;
            liveToggleLabel.Foreground = secondaryBrush;
            icon.Source = iconSource;
            heading.Text = title;
            heading.Foreground = primaryBrush;
            if (showReason)
            {
                description.Inlines.Clear();
                description.Inlines.Add(new Microsoft.UI.Xaml.Documents.Run { Text = T("Wizard_ReasonPrefix") });
                description.Inlines.Add(new Microsoft.UI.Xaml.Documents.Run { Text = detail, FontWeight = FontWeights.Bold });
            }
            else description.Text = detail;
            description.Foreground = secondaryBrush;
            description.Visibility = Show(detail.Length > 0);
            AutomationProperties.SetName(bar, title);
            bar.SetState(percentage, state == StepState.Busy, state == StepState.Error, snap);
            ApplyMonitorGeometry();
            return panel;
        }
    }

    private UIElement Preview(PreviewPanel host, string title, string detail, StepState state, double percentage, bool showReason = false) =>
        host.Update(title, detail, state, percentage, OsIconSource.Get(osType), BrushFor("VmCardBrush"),
            BrushFor("VmStrokeBrush"), BrushFor("TextFillColorPrimaryBrush"), BrushFor("TextFillColorSecondaryBrush"), snapProgress, showReason);

    private static SettingInfoButton Info(string title, string description) => new(T(title), T(description))
    {
        MinWidth = 24, MinHeight = 24, Width = 24, Height = 24
    };

    private Border Field(string key, FrameworkElement input, SettingInfoButton? info = null,
        TextBlock? title = null, bool path = false)
    {
        title ??= Label(T(key));
        title.TextWrapping = TextWrapping.NoWrap;
        title.TextTrimming = TextTrimming.CharacterEllipsis;
        ToolTipService.SetToolTip(title, title.Text);
        Grid caption = info == null ? new Grid() : Columns(title, info);
        if (info == null) caption.Children.Add(title);
        caption.ColumnSpacing = path ? 4 : 2;
        caption.HorizontalAlignment = HorizontalAlignment.Left;
        caption.VerticalAlignment = VerticalAlignment.Center;
        var grid = new Grid { ColumnSpacing = path ? 10 : 8 };
        var star = new GridLength(1, GridUnitType.Star);
        grid.ColumnDefinitions.Add(new() { Width = path ? GridLength.Auto : star });
        bool autoPill = input is SettingsSegmentedPill;
        grid.ColumnDefinitions.Add(new() { Width = input is ToggleSwitch || autoPill ? GridLength.Auto : star,
            MinWidth = autoPill ? 176 : 0,
            MaxWidth = path ? double.PositiveInfinity : (autoPill ? 360 : 214) });
        grid.Children.Add(caption);
        Grid.SetColumn(input, 1);
        input.VerticalAlignment = VerticalAlignment.Center;
        input.HorizontalAlignment = input is ToggleSwitch || autoPill ? HorizontalAlignment.Right : HorizontalAlignment.Stretch;
        AutomationProperties.SetName(input, title.Text);
        grid.Children.Add(input);
        var field = Card(grid, 0);
        field.MinHeight = 52;
        field.Padding = new Thickness(14, 8, 14, 8);
        field.CornerRadius = new CornerRadius(6);
        return field;
    }
}
