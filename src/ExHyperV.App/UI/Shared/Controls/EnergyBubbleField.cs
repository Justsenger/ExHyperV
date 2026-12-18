using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Windows.UI;

namespace ExHyperV.App.UI.Shared.Controls;

/// <summary>Renders and animates rising white bubble particles inside energy bars and sliders.</summary>
internal sealed class EnergyBubbleField
{
    private sealed class Particle
    {
        public required Ellipse Shape { get; init; }
        public required ScaleTransform Scale { get; init; }
        public double XRatio { get; init; }
        public double Phase { get; set; }
        public double Speed { get; init; }
        public double Size { get; init; }
    }

    private readonly List<Particle> particles = [];

    public void Attach(Canvas canvas, int columns = 1)
    {
        particles.Clear();
        canvas.Children.Clear();
        (double x, double size, double phase, double speed)[] specs =
        [
            (0.10, 4.0, 0.00, 1.18),
            (0.24, 6.0, 0.25, 0.95),
            (0.39, 3.0, 0.12, 1.32),
            (0.54, 5.0, 0.42, 1.05),
            (0.68, 4.0, 0.18, 1.14),
            (0.81, 6.0, 0.55, 0.91),
            (0.91, 3.5, 0.33, 1.25),
        ];

        var brush = new SolidColorBrush(Color.FromArgb(140, 255, 255, 255));
        foreach (var (x, size, phase, speed) in specs)
        {
            // Spread one set of particles across segmented bars, clear of centered labels.
            double position = x;
            if (columns > 1)
            {
                int index = particles.Count;
                position = (index % columns + (index < columns ? 0.14 : 0.68)) / columns;
            }
            var scale = new ScaleTransform { CenterX = size / 2, CenterY = size / 2 };
            var el = new Ellipse
            {
                Width = size,
                Height = size,
                Fill = brush,
                RenderTransform = scale,
                Visibility = Visibility.Collapsed
            };
            canvas.Children.Add(el);
            particles.Add(new Particle { Shape = el, Scale = scale, XRatio = position, Phase = phase, Speed = speed, Size = size });
        }
    }

    public void SetVisible(bool visible, double fillWidth = 0, double trackHeight = 12)
    {
        var visibility = visible ? Visibility.Visible : Visibility.Collapsed;
        foreach (var p in particles) p.Shape.Visibility = visibility;
        if (visible && fillWidth > 0) Advance(0, fillWidth, trackHeight);
    }

    public void Advance(double dt, double fillWidth, double trackHeight)
    {
        double width = Math.Max(1, fillWidth);
        foreach (var b in particles)
        {
            if (dt > 0) b.Phase = (b.Phase + dt * b.Speed) % 1.0;
            double p = b.Phase;
            double left = b.XRatio * Math.Max(0, width - b.Size) + p * 4.0;
            double bottom = -2 + p * (trackHeight + 4);
            double top = trackHeight - bottom - b.Size;
            double opacity = p < 0.2 ? (p / 0.2) * 0.85 : p > 0.8 ? ((1.0 - p) / 0.2) * 0.55 : 0.85 - (p - 0.2) * 0.5;
            double scale = 0.6 + p * 0.55;

            Canvas.SetLeft(b.Shape, left);
            Canvas.SetTop(b.Shape, top);
            b.Shape.Opacity = Math.Clamp(opacity, 0, 1);
            b.Scale.ScaleX = scale;
            b.Scale.ScaleY = scale;
        }
    }
}
