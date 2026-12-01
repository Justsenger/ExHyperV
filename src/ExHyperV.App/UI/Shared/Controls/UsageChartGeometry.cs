using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Windows.Foundation;
using Windows.UI;

namespace ExHyperV.App.UI.Shared.Controls;

/// <summary>Shared Task-Manager grid, palette, and polyline geometry helpers for VmUsageChart and VmMiniSparkline.</summary>
internal static class UsageChartGeometry
{
    // Polling runs at 2s intervals, so 30 points represent the exact 60-second Task Manager window.
    internal const int HistoryLength = 30;

    internal static void RebuildGrid(Canvas gridLines, double width, double height, Brush stroke)
    {
        gridLines.Children.Clear();
        int rows = height >= 120 ? 5 : 4;
        int cols = Math.Clamp((int)Math.Round(width / 46.0), 3, 10);
        for (int c = 1; c < cols; c++)
        {
            double x = Math.Round(width * c / cols) + 0.5;
            if (x > 1 && x < width - 1)
                gridLines.Children.Add(new Line { X1 = x, X2 = x, Y2 = height, Stroke = stroke, StrokeThickness = 0.75, IsHitTestVisible = false });
        }
        for (int r = 1; r < rows; r++)
        {
            double y = Math.Round(height * r / rows) + 0.5;
            if (y > 1 && y < height - 1)
                gridLines.Children.Add(new Line { Y1 = y, Y2 = y, X2 = width, Stroke = stroke, StrokeThickness = 0.75, IsHitTestVisible = false });
        }
    }

    internal static void PopulateSeries(
        IReadOnlyCollection<double> samples,
        int historyLength,
        bool autoCeiling,
        double width,
        double height,
        PointCollection fillPoints,
        PointCollection strokePoints)
    {
        int count = samples.Count;
        int offset = historyLength - count;
        double denom = Math.Max(1, historyLength - 1);
        double ceiling = 100;
        if (autoCeiling)
        {
            double maxSample = 0;
            foreach (double sample in samples)
                if (sample > maxSample) maxSample = sample;
            ceiling = Math.Max(1024, maxSample * 1.2);
        }

        fillPoints.Clear();
        strokePoints.Clear();
        fillPoints.Add(new Point(offset * width / denom, height));
        int index = 0;
        foreach (double sample in samples)
        {
            double x = (offset + index) * width / denom;
            double y = sample <= 0 ? height : Math.Clamp(height * (1 - sample / ceiling), 0.8, height);
            var pt = new Point(x, y);
            fillPoints.Add(pt);
            strokePoints.Add(pt);
            index++;
        }
        fillPoints.Add(new Point(width, height));
    }

    internal static Color ComputeSurfaceColor(bool dark)
        => dark ? Color.FromArgb(0x08, 255, 255, 255) : Color.FromArgb(0x05, 0, 0, 0);

    internal static Color ComputeGridColor(bool dark)
        => dark ? Color.FromArgb(0x15, 255, 255, 255) : Color.FromArgb(0x14, 0, 0, 0);

    internal static Color ComputeBorderColor(bool dark, Color? strokeColor)
    {
        var baseColor = dark ? Color.FromArgb(0xFF, 0x3D, 0x3D, 0x3D) : Color.FromArgb(0xFF, 0xC6, 0xC6, 0xC6);
        return strokeColor is { } accent ? MixColor(baseColor, accent, dark ? 0.20 : 0.24) : baseColor;
    }

    internal static Color ComputeFillColor(Color strokeColor, bool memory = false)
        => Color.FromArgb(memory ? (byte)0x26 : (byte)0x2E, strokeColor.R, strokeColor.G, strokeColor.B);

    internal static Color MixColor(Color a, Color b, double weightB)
    {
        double w = Math.Clamp(weightB, 0, 1);
        double inv = 1 - w;
        return Color.FromArgb(
            (byte)Math.Round(a.A * inv + b.A * w),
            (byte)Math.Round(a.R * inv + b.R * w),
            (byte)Math.Round(a.G * inv + b.G * w),
            (byte)Math.Round(a.B * inv + b.B * w));
    }
}
