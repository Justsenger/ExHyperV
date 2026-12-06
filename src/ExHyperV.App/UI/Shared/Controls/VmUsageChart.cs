
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Microsoft.UI.Xaml;
using Windows.Foundation;

namespace ExHyperV.App.UI.Shared.Controls;

public enum VmUsageChartKind { Processor, Memory, Gpu, Transfer }

// The appearances follow the Windows 11 Task Manager performance graphs.
public sealed partial class VmUsageChart : Grid
{
    internal const double ProcessorHeight = 84;
    private const int HistoryLength = UsageChartGeometry.HistoryLength;
    private readonly Queue<double> samples = new();
    private readonly VmUsageChartKind kind;
    private readonly string captionText;
    private readonly Grid content = new();
    private readonly RectangleGeometry contentClip = new();
    private readonly Canvas gridLines = new();
    private readonly Canvas plot = new();
    private readonly PointCollection fillPoints = new();
    private readonly PointCollection strokePoints = new();
    private readonly Polygon fillShape;
    private readonly Polyline strokeShape;
    private readonly SolidColorBrush frameBgBrush = Brush(0x08, 255, 255, 255);
    private readonly SolidColorBrush frameBorderBrush = Brush(0xFF, 0x3D, 0x3D, 0x3D);
    private readonly SolidColorBrush gridBrush = Brush(0x15, 255, 255, 255);
    private readonly SolidColorBrush customFillBrush = new();
    private readonly SolidColorBrush customStrokeBrush = new();
    private bool hasCustomSurface;
    private bool? lastDarkTheme;
    private double gridWidth = -1, gridHeight = -1;
    private Windows.UI.Color? accentColorOverride;
    private readonly Border frame;
    private readonly TextBlock value = new()
    {
        FontSize = 18,
        FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
        Opacity = .88,
        HorizontalAlignment = HorizontalAlignment.Center,
        VerticalAlignment = VerticalAlignment.Center,
        IsHitTestVisible = false
    };
    public VmUsageChart(string caption, VmUsageChartKind kind = VmUsageChartKind.Processor, double? chartHeight = null)
    {
        this.kind = kind;
        this.captionText = caption;
        Height = chartHeight ?? kind switch
        {
            VmUsageChartKind.Processor or VmUsageChartKind.Memory => ProcessorHeight,
            VmUsageChartKind.Gpu => 82,
            VmUsageChartKind.Transfer => 136,
            _ => 136
        };
        content.Clip = contentClip;
        bool memory = kind == VmUsageChartKind.Memory;
        fillShape = new Polygon
        {
            Points = fillPoints,
            Visibility = Visibility.Collapsed
        };
        strokeShape = new Polyline
        {
            Points = strokePoints,
            StrokeThickness = memory ? 1.4 : 1.15,
            StrokeLineJoin = PenLineJoin.Round,
            Visibility = Visibility.Collapsed
        };
        plot.Children.Add(fillShape);
        plot.Children.Add(strokeShape);
        frame = new Border
        {
            CornerRadius = new CornerRadius(4),
            BorderThickness = new Thickness(1),
            BorderBrush = frameBorderBrush,
            Background = frameBgBrush,
            Child = content
        };
        Children.Add(frame);
        content.Children.Add(gridLines);
        content.Children.Add(plot);
        content.Children.Add(new TextBlock
        {
            Text = caption,
            FontSize = 10,
            Opacity = .72,
            Margin = new Thickness(6, 3, 0, 0),
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Top
        });
        Typography.SetNumeralAlignment(value, FontNumeralAlignment.Tabular);
        content.Children.Add(value);
        ShowCenterValue = true;
        content.SizeChanged += (_, _) => Draw();
        ActualThemeChanged += (_, _) => Draw();
    }
    public bool ShowCenterValue { get => value.Visibility == Visibility.Visible; set => this.value.Visibility = value ? Visibility.Visible : Visibility.Collapsed; }
    internal void SetSurface(Brush background, Brush stroke)
    {
        hasCustomSurface = true;
        frame.Background = background;
        frame.BorderBrush = stroke;
    }

    public void SetAccentColor(Windows.UI.Color? color)
    {
        if (accentColorOverride == color) return;
        accentColorOverride = color;
        Draw();
    }
    public void Add(double percent, string label)
    {
        if (!double.IsFinite(percent)) return;
        samples.Enqueue(kind == VmUsageChartKind.Transfer ? Math.Max(0, percent) : Math.Clamp(percent, 0, 100));
        while (samples.Count > HistoryLength) samples.Dequeue();
        value.Text = label;
        ToolTipService.SetToolTip(this, string.IsNullOrEmpty(captionText) ? label : $"{captionText}: {label}");
        Draw();
    }
    private TransferTrace? transferTrace;
    internal void SetTransferHistory(IReadOnlyList<double?> points, double ceiling, string label)
    {
        (transferTrace ??= new(plot)).Set(points, ceiling);
        value.Text = label;
        ToolTipService.SetToolTip(this, string.IsNullOrEmpty(captionText) ? label : $"{captionText}: {label}");
        Draw();
    }
    public void SetUnavailable(string placeholder = "--")
    {
        if (samples.Count > 0) return;
        value.Text = placeholder;
        ToolTipService.SetToolTip(this, string.IsNullOrEmpty(captionText) ? placeholder : $"{captionText}: {placeholder}");
        Draw();
    }
    public void SetInactive() { samples.Clear(); value.Text = ""; ToolTipService.SetToolTip(this, null); Draw(); }
    public void Clear() { samples.Clear(); value.Text = ""; ToolTipService.SetToolTip(this, null); Draw(); }
    internal void RestoreFrom(VmUsageChart previous)
    {
        RestoreHistory(previous.samples.ToArray(), previous.value.Text);
    }
    internal (double[] Samples, string Label) CaptureHistory()
        => (samples.ToArray(), value.Text);
    internal void RestoreHistory(double[] history, string label)
    {
        samples.Clear();
        int skip = Math.Max(0, history.Length - HistoryLength);
        for (int i = skip; i < history.Length; i++)
        {
            double sample = history[i];
            if (!double.IsFinite(sample)) continue;
            samples.Enqueue(kind == VmUsageChartKind.Transfer ? Math.Max(0, sample) : Math.Clamp(sample, 0, 100));
        }
        value.Text = label ?? string.Empty;
        ToolTipService.SetToolTip(this, string.IsNullOrWhiteSpace(value.Text) ? null : (string.IsNullOrEmpty(captionText) ? value.Text : $"{captionText}: {value.Text}"));
        Draw();
    }
    internal void Redraw() => Draw();
    private static SolidColorBrush Brush(byte alpha, byte red, byte green, byte blue)
        => new(Windows.UI.Color.FromArgb(alpha, red, green, blue));
    private Windows.UI.Color? ResolveStrokeColor()
    {
        if (accentColorOverride is { } custom) return custom;
        if (Application.Current.Resources.TryGetValue("VmAccentBrush", out var resource) && resource is SolidColorBrush solid)
            return solid.Color;
        return null;
    }
    private void Draw()
    {
        bool dark = ActualTheme != ElementTheme.Light;
        var resolvedStroke = ResolveStrokeColor();
        if (lastDarkTheme != dark)
        {
            lastDarkTheme = dark;
            frameBgBrush.Color = UsageChartGeometry.ComputeSurfaceColor(dark);
            gridBrush.Color = UsageChartGeometry.ComputeGridColor(dark);
        }
        if (!hasCustomSurface)
            frameBorderBrush.Color = UsageChartGeometry.ComputeBorderColor(dark, resolvedStroke);

        double width = content.ActualWidth, height = content.ActualHeight;
        if (!double.IsFinite(width) || !double.IsFinite(height) || width <= 0 || height <= 0) return;
        if (width != gridWidth || height != gridHeight)
        {
            gridWidth = width; gridHeight = height;
            // Rebuild the fixed grid only on resize, not on every performance sample.
            contentClip.Rect = new Rect(0, 0, width, height);
            UsageChartGeometry.RebuildGrid(gridLines, width, height, gridBrush);
        }

        if (transferTrace != null)
        {
            customStrokeBrush.Color = resolvedStroke ?? default;
            transferTrace.Draw(width, height, resolvedStroke.HasValue ? customStrokeBrush : (Brush)Application.Current.Resources["VmAccentBrush"]);
            return;
        }

        if (samples.Count == 0)
        {
            fillShape.Visibility = Visibility.Collapsed;
            strokeShape.Visibility = Visibility.Collapsed;
            fillPoints.Clear();
            strokePoints.Clear();
            return;
        }

        bool memory = kind == VmUsageChartKind.Memory;
        UsageChartGeometry.PopulateSeries(
            samples,
            HistoryLength,
            kind == VmUsageChartKind.Transfer,
            width,
            height,
            fillPoints,
            strokePoints);

        if (resolvedStroke is { } strokeClr)
        {
            var fillClr = UsageChartGeometry.ComputeFillColor(strokeClr, memory);
            if (customFillBrush.Color != fillClr) customFillBrush.Color = fillClr;
            if (customStrokeBrush.Color != strokeClr) customStrokeBrush.Color = strokeClr;
            if (!ReferenceEquals(fillShape.Fill, customFillBrush)) fillShape.Fill = customFillBrush;
            if (!ReferenceEquals(strokeShape.Stroke, customStrokeBrush)) strokeShape.Stroke = customStrokeBrush;
        }
        else
        {
            var themeFill = (Brush)Application.Current.Resources["VmChartFillBrush"];
            var themeStroke = (Brush)Application.Current.Resources["VmAccentBrush"];
            if (!ReferenceEquals(fillShape.Fill, themeFill)) fillShape.Fill = themeFill;
            if (!ReferenceEquals(strokeShape.Stroke, themeStroke)) strokeShape.Stroke = themeStroke;
        }

        fillShape.Visibility = Visibility.Visible;
        strokeShape.Visibility = Visibility.Visible;
    }
}
