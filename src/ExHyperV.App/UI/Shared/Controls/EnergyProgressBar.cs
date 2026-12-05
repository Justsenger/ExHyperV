using System.Diagnostics;
using ExHyperV.App.UI.Shared.Appearance;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.Foundation;
using Windows.UI;

namespace ExHyperV.App.UI.Shared.Controls;

/// <summary>Read-only energy progress bar with left-to-right fill, smooth easing, and animated bubbles.</summary>
internal sealed partial class EnergyProgressBar : UserControl
{
    private readonly double trackHeight;
    private readonly Grid root;
    private readonly Border track;
    private readonly Border fill;
    private readonly Canvas bubbleCanvas = new() { IsHitTestVisible = false };
    private readonly RectangleGeometry fillClip = new();
    private readonly EnergyBubbleField bubbles = new();

    private double targetRatio;
    private double displayRatio;
    private bool isActive;
    private bool isError;
    private bool isRendering;
    private long lastRenderTicks;

    public EnergyProgressBar(double trackHeight = 12, double cornerRadius = 6)
    {
        this.trackHeight = trackHeight;
        root = new Grid { Height = trackHeight };
        track = new Border
        {
            Height = trackHeight,
            CornerRadius = new CornerRadius(cornerRadius),
            VerticalAlignment = VerticalAlignment.Center
        };
        fill = new Border
        {
            Height = trackHeight,
            CornerRadius = new CornerRadius(cornerRadius),
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Stretch,
            Width = 0
        };

        fill.Clip = fillClip;
        fill.Child = bubbleCanvas;
        track.Child = fill;
        root.Children.Add(track);
        Content = root;

        bubbles.Attach(bubbleCanvas);
        ApplyThemeBrushes();
        ActualThemeChanged += (_, _) => ApplyThemeBrushes();
        SizeChanged += (_, _) => ApplyDisplayRatio();
        Loaded += (_, _) =>
        {
            ApplyDisplayRatio();
            if (isActive || Math.Abs(targetRatio - displayRatio) > 0.0003) StartRendering();
        };
        Unloaded += (_, _) => StopRendering();
    }

    public void SetState(double percentage, bool active, bool error = false, bool snap = false)
    {
        targetRatio = error ? 1.0 : Math.Clamp(percentage / 100.0, 0.0, 1.0);
        isError = error;
        isActive = active && !error;
        if (snap) displayRatio = targetRatio;

        ApplyThemeBrushes();
        bubbles.SetVisible(isActive, fill.Width, trackHeight);
        ApplyDisplayRatio();

        if (IsLoaded && (isActive || Math.Abs(targetRatio - displayRatio) > 0.0003))
            StartRendering();
        else if (!isActive && Math.Abs(targetRatio - displayRatio) <= 0.0003)
            StopRendering();
    }

    private void ApplyDisplayRatio()
    {
        double trackW = root.ActualWidth > 0 ? root.ActualWidth : (!double.IsNaN(Width) && Width > 0 ? Width : 260);
        double fillW = Math.Clamp(trackW * displayRatio, 0, trackW);
        fill.Width = fillW;
        fillClip.Rect = new Rect(0, 0, fillW, trackHeight);
        if (isActive) bubbles.SetVisible(true, fillW, trackHeight);
    }

    private void StartRendering()
    {
        if (isRendering) return;
        isRendering = true;
        lastRenderTicks = Stopwatch.GetTimestamp();
        CompositionTarget.Rendering += OnCompositionRendering;
    }

    private void StopRendering()
    {
        if (!isRendering) return;
        isRendering = false;
        CompositionTarget.Rendering -= OnCompositionRendering;
    }

    private void OnCompositionRendering(object? sender, object e)
    {
        long nowTicks = Stopwatch.GetTimestamp();
        double dt = Math.Clamp((double)(nowTicks - lastRenderTicks) / Stopwatch.Frequency, 0.001, 0.05);
        lastRenderTicks = nowTicks;

        double diff = targetRatio - displayRatio;
        if (Math.Abs(diff) > 0.0003)
        {
            displayRatio += diff * (1.0 - Math.Exp(-14.0 * dt));
            ApplyDisplayRatio();
        }
        else if (displayRatio != targetRatio)
        {
            displayRatio = targetRatio;
            ApplyDisplayRatio();
        }
        else if (!isActive)
        {
            StopRendering();
            return;
        }

        if (isActive)
            bubbles.Advance(dt, fill.Width, trackHeight);
    }

    private void ApplyThemeBrushes()
    {
        bool isLight = ActualTheme == ElementTheme.Light;
        Color trackColor = isLight
            ? Color.FromArgb(20, 0, 0, 0)
            : Color.FromArgb(20, 255, 255, 255);
        track.Background = new SolidColorBrush(trackColor);
        fill.Background = isError
            ? new SolidColorBrush(Color.FromArgb(255, 0xF8, 0x71, 0x71))
            : ThemeHelper.ThemeBrush(this, "VmHeaderCheckedBrush");
    }
}
