
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Microsoft.UI.Xaml;
using Windows.Foundation;
using Windows.UI;

namespace ExHyperV.App.UI.Shared.Controls;

/// <summary>任务管理器风格概览左侧栏的 52×46 迷你趋势缩略图。</summary>
internal sealed partial class VmMiniSparkline : Grid
{
    private const int HistoryLength = UsageChartGeometry.HistoryLength;
    private const double BoxWidth = 52;
    private const double BoxHeight = 46;
    private readonly bool transfer;
    private readonly Queue<double> samples = new();
    private readonly Border frame;
    private readonly Canvas plot = new();
    private readonly RectangleGeometry plotClip = new();
    private readonly PointCollection fillPoints = new();
    private readonly PointCollection strokePoints = new();
    private readonly Polygon fillShape;
    private readonly Polyline strokeShape;
    private readonly SolidColorBrush bgBrush = new();
    private readonly SolidColorBrush borderBrush = new();
    private readonly SolidColorBrush fillBrush = new();
    private readonly SolidColorBrush strokeBrush = new();
    private double lastClipW = -1, lastClipH = -1;
    private bool inactive;
    private Color lineColor = Color.FromArgb(255, 0x38, 0x98, 0xEC);
    private Color fillColor = Color.FromArgb(0x2E, 0x38, 0x98, 0xEC);

    internal bool IsInactive => inactive;

    public VmMiniSparkline(bool transfer = false)
    {
        this.transfer = transfer;
        Width = BoxWidth;
        Height = BoxHeight;
        fillBrush.Color = fillColor;
        strokeBrush.Color = lineColor;
        fillShape = new Polygon
        {
            Points = fillPoints,
            Fill = fillBrush,
            Visibility = Visibility.Collapsed
        };
        strokeShape = new Polyline
        {
            Points = strokePoints,
            Stroke = strokeBrush,
            StrokeThickness = 1.1,
            StrokeLineJoin = PenLineJoin.Round,
            Visibility = Visibility.Collapsed
        };
        plot.Clip = plotClip;
        plot.Children.Add(fillShape);
        plot.Children.Add(strokeShape);
        frame = new Border
        {
            CornerRadius = new CornerRadius(2),
            BorderThickness = new Thickness(1),
            Background = bgBrush,
            BorderBrush = borderBrush,
            Child = plot
        };
        Children.Add(frame);
        plot.SizeChanged += (_, _) => Draw();
    }

    public void Add(double value)
    {
        if (!double.IsFinite(value)) return;
        inactive = false;
        samples.Enqueue(transfer ? Math.Max(0, value) : Math.Clamp(value, 0, 100));
        while (samples.Count > HistoryLength) samples.Dequeue();
        Draw();
    }

    private TransferTrace? transferTrace;
    internal void SetTransferHistory(IReadOnlyList<double?> points, double ceiling)
    {
        (transferTrace ??= new(plot)).Set(points, ceiling);
        Draw();
    }

    internal void RestoreFrom(VmMiniSparkline previous)
    {
        RestoreHistory(previous.samples.ToArray(), previous.inactive);
    }

    internal (double[] Samples, bool Inactive) CaptureHistory()
        => (samples.ToArray(), inactive);

    internal void RestoreHistory(double[] history, bool isInactive)
    {
        inactive = isInactive;
        samples.Clear();
        int skip = Math.Max(0, history.Length - HistoryLength);
        for (int i = skip; i < history.Length; i++)
        {
            double sample = history[i];
            if (!double.IsFinite(sample)) continue;
            samples.Enqueue(transfer ? Math.Max(0, sample) : Math.Clamp(sample, 0, 100));
        }
        Draw();
    }

    internal void Redraw() => Draw();

    public void SetInactive()
    {
        inactive = true;
        samples.Clear();
        Draw();
    }

    public void Clear()
    {
        inactive = false;
        samples.Clear();
        Draw();
    }

    public void SetPalette(Color background, Color border, Color stroke, Color fill)
    {
        if (bgBrush.Color == background && borderBrush.Color == border &&
            lineColor == stroke && fillColor == fill)
            return;

        bgBrush.Color = background;
        borderBrush.Color = border;
        lineColor = stroke;
        fillColor = fill;
        fillBrush.Color = fill;
        strokeBrush.Color = stroke;
    }

    private void Draw()
    {
        double width = plot.ActualWidth > 0 ? plot.ActualWidth : BoxWidth - 2;
        double height = plot.ActualHeight > 0 ? plot.ActualHeight : BoxHeight - 2;
        if (width != lastClipW || height != lastClipH)
        {
            lastClipW = width;
            lastClipH = height;
            plotClip.Rect = new Rect(0, 0, width, height);
        }

        if (transferTrace != null)
        {
            transferTrace.Draw(width, height, strokeBrush);
            return;
        }
        int count = samples.Count;
        if (inactive || count == 0)
        {
            fillShape.Visibility = Visibility.Collapsed;
            strokeShape.Visibility = Visibility.Collapsed;
            fillPoints.Clear();
            strokePoints.Clear();
            return;
        }

        UsageChartGeometry.PopulateSeries(samples, HistoryLength, transfer, width, height, fillPoints, strokePoints);

        fillShape.Visibility = Visibility.Visible;
        strokeShape.Visibility = Visibility.Visible;
    }
}
