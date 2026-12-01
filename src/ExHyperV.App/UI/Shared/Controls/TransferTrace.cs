using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.Foundation;
using ShapePath = Microsoft.UI.Xaml.Shapes.Path;

namespace ExHyperV.App.UI.Shared.Controls;

internal sealed class TransferTrace
{
    private readonly ShapePath area = new() { Opacity = .19, IsHitTestVisible = false };
    private readonly ShapePath line = new() { StrokeThickness = 1.35, IsHitTestVisible = false };
    private IReadOnlyList<double?> points = [];
    private double scale = 1;

    internal TransferTrace(Canvas canvas)
    {
        canvas.Children.Add(area);
        canvas.Children.Add(line);
    }

    internal void Set(IReadOnlyList<double?> values, double ceiling)
    {
        points = values;
        scale = Math.Max(1, ceiling);
    }

    internal void Draw(double width, double height, Brush brush)
    {
        var geometry = new PathGeometry();
        var filled = new PathGeometry();
        PathFigure? run = null;
        PathFigure? region = null;
        for (int i = 0; i < points.Count; i++)
        {
            if (points[i] is not double rate) { run = null; continue; }
            double x = 1 + (60 - points.Count + i) * Math.Max(0, width - 2) / 59;
            double y = 1 + (1 - Math.Clamp(rate / scale, 0, 1)) * Math.Max(0, height - 2);
            var point = new Point(x, y);
            if (run == null)
            {
                run = new PathFigure { StartPoint = new Point(Math.Max(0, x - 1), y), IsFilled = false };
                geometry.Figures.Add(run);
                region = new PathFigure { StartPoint = new Point(x, height), IsFilled = true, IsClosed = true };
                filled.Figures.Add(region);
            }
            run.Segments.Add(new LineSegment { Point = point });
            region!.Segments.Add(new LineSegment { Point = point });
            if (i + 1 == points.Count || points[i + 1] == null)
                region.Segments.Add(new LineSegment { Point = new Point(x, height) });
        }
        area.Fill = brush;
        area.Data = filled;
        line.Stroke = brush;
        line.Data = geometry;
    }
}
