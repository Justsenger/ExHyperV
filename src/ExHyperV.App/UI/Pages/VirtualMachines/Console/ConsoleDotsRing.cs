using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.UI.Xaml.Shapes;
using Windows.Foundation;
using Windows.UI;

namespace ExHyperV.App.UI.Pages.VirtualMachines.Console;

// Exact port of Microsoft's UWP ProgressRing template from Windows SDK generic.xaml
// (Windows.UI.Xaml.Controls.ProgressRing, Small state: 5 dots, 4.305s outer Storyboard loop,
// exact KeyTimes, -6 deg per-dot angular offsets, and cubic KeySplines).
internal sealed partial class ConsoleDotsRing : Grid
{
    private const double DefaultRingSize = 48.0;
    private static readonly Duration LoopDuration = new(TimeSpan.FromSeconds(4.305)); // E6 end: 0.835 + 3.47
    private static readonly SolidColorBrush DefaultDotBrush = new(Color.FromArgb(245, 255, 255, 255));

    private static readonly (double BeginSec, double[] Angles)[] DotSpecs =
    [
        (0.000, [-110,  10, 93, 205, 357, 439, 585]),
        (0.167, [-116,   4, 87, 199, 351, 433, 579]),
        (0.334, [-122,  -2, 81, 193, 345, 427, 573]),
        (0.501, [-128,  -8, 75, 187, 339, 421, 567]),
        (0.668, [-134, -14, 69, 181, 331, 415, 561])
    ];

    private readonly Ellipse[] dots = new Ellipse[DotSpecs.Length];
    private readonly RotateTransform[] transforms = new RotateTransform[DotSpecs.Length];
    private readonly Storyboard storyboard = new()
    {
        Duration = LoopDuration,
        RepeatBehavior = RepeatBehavior.Forever
    };
    private bool active;

    public ConsoleDotsRing() : this(DefaultRingSize) { }

    public ConsoleDotsRing(double ringSize, Brush? dotBrush = null)
    {
        double dotDiameter = ringSize / 10.0; // matches ProgressRingTemplateSettings
        double dotTopOffset = (ringSize - dotDiameter) / 2.0; // concentric 9-o'clock origin
        Brush fill = dotBrush ?? DefaultDotBrush;

        Width = ringSize;
        Height = ringSize;
        FlowDirection = FlowDirection.LeftToRight;
        RenderTransformOrigin = new Point(0.5, 0.5);
        IsHitTestVisible = false;
        HorizontalAlignment = HorizontalAlignment.Center;
        VerticalAlignment = VerticalAlignment.Center;

        for (int i = 0; i < DotSpecs.Length; i++)
        {
            var (beginSec, angles) = DotSpecs[i];
            var rotate = new RotateTransform { Angle = angles[0] };
            var canvas = new Canvas
            {
                Width = ringSize,
                Height = ringSize,
                RenderTransformOrigin = new Point(0.5, 0.5),
                RenderTransform = rotate
            };
            var dot = new Ellipse
            {
                Width = dotDiameter,
                Height = dotDiameter,
                Fill = fill,
                Opacity = 0,
                HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Top,
                Margin = new Thickness(0, dotTopOffset, 0, 0)
            };
            canvas.Children.Add(dot);
            Children.Add(canvas);

            dots[i] = dot;
            transforms[i] = rotate;
            AttachMicrosoftKeyframes(canvas, dot, TimeSpan.FromSeconds(beginSec), angles);
        }

        Loaded += (_, _) => { if (active) StartAnimation(); };
        Unloaded += (_, _) => StopAnimation();
    }

    public void SetDotBrush(Brush brush)
    {
        foreach (var dot in dots) dot.Fill = brush;
    }

    public bool IsActive
    {
        get => active;
        set
        {
            if (active == value) return;
            active = value;
            if (value) StartAnimation();
            else StopAnimation();
        }
    }

    private void StartAnimation()
    {
        if (!IsLoaded) return;
        storyboard.Stop();
        storyboard.Begin();
    }

    private void StopAnimation()
    {
        storyboard.Stop();
        for (int i = 0; i < dots.Length; i++)
        {
            dots[i].Opacity = 0;
            transforms[i].Angle = DotSpecs[i].Angles[0];
        }
    }

    private void AttachMicrosoftKeyframes(Canvas canvas, Ellipse dot, TimeSpan beginTime, double[] angles)
    {
        var opacityAnim = new DoubleAnimationUsingKeyFrames { BeginTime = beginTime };
        opacityAnim.KeyFrames.Add(new DiscreteDoubleKeyFrame { KeyTime = TimeSpan.Zero, Value = 1 });
        opacityAnim.KeyFrames.Add(new DiscreteDoubleKeyFrame { KeyTime = TimeSpan.FromSeconds(3.21), Value = 1 });
        opacityAnim.KeyFrames.Add(new DiscreteDoubleKeyFrame { KeyTime = TimeSpan.FromSeconds(3.22), Value = 0 });
        opacityAnim.KeyFrames.Add(new DiscreteDoubleKeyFrame { KeyTime = TimeSpan.FromSeconds(3.47), Value = 0 });
        Storyboard.SetTarget(opacityAnim, dot);
        Storyboard.SetTargetProperty(opacityAnim, "Opacity");
        storyboard.Children.Add(opacityAnim);

        var angleAnim = new DoubleAnimationUsingKeyFrames { BeginTime = beginTime };
        angleAnim.KeyFrames.Add(Spline(0.000, angles[0], 0.13, 0.21, 0.10, 0.70));
        angleAnim.KeyFrames.Add(Spline(0.433, angles[1], 0.02, 0.33, 0.38, 0.77));
        angleAnim.KeyFrames.Add(new LinearDoubleKeyFrame { KeyTime = TimeSpan.FromSeconds(1.200), Value = angles[2] });
        angleAnim.KeyFrames.Add(Spline(1.617, angles[3], 0.57, 0.17, 0.95, 0.75));
        angleAnim.KeyFrames.Add(Spline(2.017, angles[4], 0.00, 0.19, 0.07, 0.72));
        angleAnim.KeyFrames.Add(new LinearDoubleKeyFrame { KeyTime = TimeSpan.FromSeconds(2.783), Value = angles[5] });
        angleAnim.KeyFrames.Add(Spline(3.217, angles[6], 0.00, 0.00, 0.95, 0.37));
        Storyboard.SetTarget(angleAnim, canvas);
        Storyboard.SetTargetProperty(angleAnim, "(UIElement.RenderTransform).(RotateTransform.Angle)");
        storyboard.Children.Add(angleAnim);
    }

    private static SplineDoubleKeyFrame Spline(double seconds, double value, double x1, double y1, double x2, double y2) => new()
    {
        KeyTime = TimeSpan.FromSeconds(seconds),
        Value = value,
        KeySpline = new KeySpline { ControlPoint1 = new Point(x1, y1), ControlPoint2 = new Point(x2, y2) }
    };
}
