using ExHyperV.App.UI.Pages.VirtualMachines.Dashboard;
using ExHyperV.App.UI.Shared.Controls;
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
                badge.Child = new FontIcon { Glyph = "\uEC61", FontSize = 16, Foreground = Rgb(0x3C, 0xCB, 0x5F) };
                label.FontWeight = FontWeights.SemiBold;
                label.Foreground = BrushFor("TextFillColorSecondaryBrush");
                label.Opacity = 1;
                break;
            case StepState.Skipped:
                badge.Background = transparent;
                badge.Child = new FontIcon { Glyph = "\uE738", FontSize = 14, Foreground = muted };
                label.FontWeight = FontWeights.Normal;
                label.Foreground = BrushFor("TextFillColorSecondaryBrush");
                label.Opacity = 0.85;
                break;
            case StepState.Error:
                badge.Background = transparent;
                badge.Child = new FontIcon { Glyph = "\uEA39", FontSize = 16, Foreground = ErrorBrush() };
                label.FontWeight = FontWeights.SemiBold;
                label.Foreground = ErrorBrush();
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
                badge.Background = BrushFor("ControlFillColorSecondaryBrush");
                badge.Child = BadgeNumber(index + 1, muted);
                label.FontWeight = FontWeights.Normal;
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
        private readonly StackPanel body = new() { Spacing = 8 };
        private readonly InfoBar errorBar = new() { Severity = InfoBarSeverity.Error, IsClosable = false };
        private readonly Border panel;
        private readonly Image icon = new() { Width = 54, Height = 54 };
        private readonly TextBlock heading = Label("", 16);
        private readonly TextBlock description = Label("");
        private readonly EnergyProgressBar bar = new() { Width = 260, Height = 12, HorizontalAlignment = HorizontalAlignment.Center };

        public PreviewPanel(Func<string, Brush> brushFor)
        {
            var monitor = new Grid { Width = 144, Height = 132 };
            monitor.Children.Add(new Border { Width = 22, Height = 21, Margin = new Thickness(0, 0, 0, 6),
                VerticalAlignment = VerticalAlignment.Bottom, Background = Rgb(0x77, 0x77, 0x77) });
            monitor.Children.Add(new Border { Width = 78, Height = 6, CornerRadius = new CornerRadius(3),
                VerticalAlignment = VerticalAlignment.Bottom, Background = Rgb(0x99, 0x99, 0x99) });
            monitor.Children.Add(new Border
            {
                Height = 106, VerticalAlignment = VerticalAlignment.Top, CornerRadius = new CornerRadius(7),
                BorderThickness = new Thickness(6), BorderBrush = Rgb(0x14, 0x14, 0x14), Background = Rgb(0x14, 0x14, 0x14),
                Child = new Border { CornerRadius = new CornerRadius(3), Background = Rgb(0x0B, 0x0B, 0x0B),
                    BorderBrush = new SolidColorBrush(Color.FromArgb(13, 255, 255, 255)), BorderThickness = new Thickness(1),
                    Child = icon }
            });

            heading.TextAlignment = TextAlignment.Center;
            heading.FontWeight = FontWeights.SemiBold;
            description.TextAlignment = TextAlignment.Center;

            var stack = new StackPanel { Spacing = 10, Padding = new Thickness(16), MaxWidth = 520,
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            stack.Children.Add(monitor);
            stack.Children.Add(heading);
            stack.Children.Add(description);
            stack.Children.Add(bar);

            panel = new Border
            {
                Child = stack, Padding = new Thickness(12), CornerRadius = new CornerRadius(8),
                MinHeight = 240, BorderThickness = new Thickness(1),
                Background = brushFor("VmCardBrush"), BorderBrush = brushFor("VmStrokeBrush")
            };
            body.Children.Add(errorBar);
            body.Children.Add(panel);
        }

        public void Reset() => bar.SetState(0, active: false, error: false, snap: true);

        public void UpdateProgress(double percentage, string title, bool active)
        {
            heading.Text = title;
            description.Text = "";
            description.Visibility = Visibility.Collapsed;
            AutomationProperties.SetName(bar, title);
            bar.SetState(percentage, active);
        }

        public UIElement Update(string title, string detail, StepState state, double percentage, ImageSource iconSource,
            Brush cardBrush, Brush strokeBrush, Brush primaryBrush, Brush secondaryBrush, string? error, bool snap, string? errorTitle = null)
        {
            panel.Background = cardBrush;
            panel.BorderBrush = strokeBrush;
            icon.Source = iconSource;
            heading.Text = title;
            heading.Foreground = primaryBrush;
            description.Text = detail;
            description.Foreground = secondaryBrush;
            description.Visibility = Show(detail.Length > 0);
            AutomationProperties.SetName(bar, title);
            bar.SetState(percentage, state == StepState.Busy, state == StepState.Error, snap);

            bool hasError = !string.IsNullOrEmpty(error) || !string.IsNullOrEmpty(errorTitle);
            if (!string.IsNullOrEmpty(errorTitle) && !string.IsNullOrEmpty(error))
            {
                errorBar.Title = errorTitle;
                errorBar.Message = error;
            }
            else
            {
                errorBar.Title = "";
                errorBar.Message = error ?? errorTitle ?? "";
            }
            errorBar.IsOpen = hasError;
            errorBar.Visibility = Show(hasError);
            return body;
        }
    }

    private UIElement Preview(PreviewPanel host, string title, string detail, StepState state, double percentage, string? error = null, string? errorTitle = null) =>
        host.Update(title, detail, state, percentage, OsIconSource.Get(osType), BrushFor("VmCardBrush"),
            BrushFor("VmStrokeBrush"), BrushFor("TextFillColorPrimaryBrush"), BrushFor("TextFillColorSecondaryBrush"), error, snapProgress, errorTitle);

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
        caption.ColumnSpacing = 2;
        caption.HorizontalAlignment = HorizontalAlignment.Left;
        caption.VerticalAlignment = VerticalAlignment.Center;
        var grid = new Grid { ColumnSpacing = 8 };
        var star = new GridLength(1, GridUnitType.Star);
        grid.ColumnDefinitions.Add(new() { Width = path ? GridLength.Auto : star });
        grid.ColumnDefinitions.Add(new() { Width = input is ToggleSwitch ? GridLength.Auto : star,
            MaxWidth = path ? double.PositiveInfinity : 214 });
        grid.Children.Add(caption);
        Grid.SetColumn(input, 1);
        input.VerticalAlignment = VerticalAlignment.Center;
        input.HorizontalAlignment = input is ToggleSwitch ? HorizontalAlignment.Right : HorizontalAlignment.Stretch;
        AutomationProperties.SetName(input, title.Text);
        grid.Children.Add(input);
        var field = Card(grid, 0);
        field.MinHeight = 52;
        field.Padding = new Thickness(14, 8, 14, 8);
        field.CornerRadius = new CornerRadius(6);
        return field;
    }
}
