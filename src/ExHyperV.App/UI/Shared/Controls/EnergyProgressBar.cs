using System.Diagnostics;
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
    private const double TrackHeight = 12;

    private readonly Grid root = new() { Height = TrackHeight };
    private readonly Border track = new()
    {
        Height = TrackHeight,
        CornerRadius = new CornerRadius(6),
        VerticalAlignment = VerticalAlignment.Center
    };
    private readonly Border fill = new()
    {
        Height = TrackHeight,
        CornerRadius = new CornerRadius(6),
        HorizontalAlignment = HorizontalAlignment.Left,
        VerticalAlignment = VerticalAlignment.Stretch,
        Width = 0
    };
    private readonly Canvas bubbleCanvas = new() { IsHitTestVisible = false };
    private readonly RectangleGeometry fillClip = new();
    private readonly EnergyBubbleField bubbles = new();

    private double targetRatio;
    private double displayRatio;
    private bool isActive;
    private bool isError;
    private bool isRendering;
    private long lastRenderTicks;

    public EnergyProgressBar()
    {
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
            if (isActive) StartRendering();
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
        bubbles.SetVisible(isActive, fill.Width, TrackHeight);
        ApplyDisplayRatio();

        if (isActive || Math.Abs(targetRatio - displayRatio) > 0.0003)
            StartRendering();
        else
            StopRendering();
    }

    private void ApplyDisplayRatio()
    {
        double trackW = root.ActualWidth > 0 ? root.ActualWidth : (!double.IsNaN(Width) && Width > 0 ? Width : 260);
        double fillW = Math.Clamp(trackW * displayRatio, 0, trackW);
        fill.Width = fillW;
        fillClip.Rect = new Rect(0, 0, fillW, TrackHeight);
        if (isActive) bubbles.SetVisible(true, fillW, TrackHeight);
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
            bubbles.Advance(dt, fill.Width, TrackHeight);
    }

    private void ApplyThemeBrushes()
    {
        var res = Application.Current.Resources;
        bool isLight = ActualTheme == ElementTheme.Light;
        var primaryText = res.TryGetValue("TextFillColorPrimaryBrush", out var txt) && txt is Brush b ? b : null;
        Color trackColor = isLight
            ? Color.FromArgb(20, 0, 0, 0)
            : primaryText is SolidColorBrush scb
                ? Color.FromArgb(20, scb.Color.R, scb.Color.G, scb.Color.B)
                : Color.FromArgb(20, 255, 255, 255);
        track.Background = new SolidColorBrush(trackColor);
        fill.Background = isError
            ? new SolidColorBrush(Color.FromArgb(255, 0xF8, 0x71, 0x71))
            : res.TryGetValue("VmHeaderCheckedBrush", out var accent) && accent is Brush accentBrush
                ? accentBrush
                : new SolidColorBrush(Color.FromArgb(255, 0x4C, 0xC2, 0xFF));
    }
}
