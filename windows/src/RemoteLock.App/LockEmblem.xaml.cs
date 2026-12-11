using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using Path = System.Windows.Shapes.Path;

namespace RemoteLock.App;

public partial class LockEmblem : UserControl
{
    private static readonly Point Center = new(150, 150);

    // Angle (degrees), distance (px), delay (s) for each spark: one leaves every 0.2 s.
    private static readonly (double Angle, double Distance, double Delay)[] SparkSpecs =
    [
        (-150, 140, 0), (-30, 150, 0.2), (200, 130, 0.4), (-95, 160, 0.6), (20, 135, 0.8),
        (150, 145, 1.0), (-60, 125, 1.2), (250, 150, 1.4), (110, 130, 1.6), (-170, 140, 1.8),
    ];

    // Zigzag arcs around the logo (local coordinates) and when each one fires.
    private static readonly (string Data, double Delay, bool Light)[] ArcSpecs =
    [
        ("M192,126 L206,110 L200,104 L218,90 L214,84 L232,72", 0.0, false),
        ("M106,174 L92,190 L98,196 L80,210 L84,216 L64,228", 0.6, false),
        ("M200,180 L214,192 L208,198 L226,206 L222,212 L242,222", 1.2, true),
        ("M106,112 L94,98 L100,94 L82,84 L86,78 L66,70", 1.8, true),
    ];

    public LockEmblem()
    {
        InitializeComponent();
        Rays.Data = RayGeometry(12, 4, 150);
        Rays.Fill = RayBrush(0x42, 0xFF, 0x50, 0x64);
        Rays2.Data = RayGeometry(8, 2, 120);
        Rays2.Fill = RayBrush(0x2E, 0xFF, 0x8C, 0x96);
        Rays2.Margin = new Thickness(30);
        BuildSparks();
        BuildArcs();
        Loaded += (_, _) => Start();
    }

    private void Start()
    {
        if (!SystemParameters.ClientAreaAnimation) return; // a still logo when Windows animations are off
        Forever(RaysTurn, RotateTransform.AngleProperty, 0, 360, 14, autoReverse: false, linear: true);
        Forever(Rays2Turn, RotateTransform.AngleProperty, 0, -360, 22, autoReverse: false, linear: true);
        Forever(FloatMove, TranslateTransform.YProperty, 0, -14, 1.6, autoReverse: true);
        Forever(ShadowScale, ScaleTransform.ScaleXProperty, 1, 0.72, 1.6, autoReverse: true);
        Forever(ShadowScale, ScaleTransform.ScaleYProperty, 1, 0.72, 1.6, autoReverse: true);
        Forever(Glow, OpacityProperty, 0.45, 0.8, 1.2, autoReverse: true);
    }

    /// <summary>Thin wedges from the centre, fading out with distance.</summary>
    private static Geometry RayGeometry(int count, double width, double radius)
    {
        var group = new GeometryGroup();
        for (var i = 0; i < count; i++)
        {
            var a = i * 360.0 / count * Math.PI / 180;
            var b = a + width * Math.PI / 180;
            var figure = new PathFigure { StartPoint = new Point(radius, radius), IsClosed = true };
            figure.Segments.Add(new LineSegment(new Point(radius + radius * Math.Cos(a), radius + radius * Math.Sin(a)), false));
            figure.Segments.Add(new LineSegment(new Point(radius + radius * Math.Cos(b), radius + radius * Math.Sin(b)), false));
            group.Children.Add(new PathGeometry([figure]));
        }
        group.Freeze();
        return group;
    }

    private static Brush RayBrush(byte alpha, byte r, byte g, byte b)
    {
        var brush = new RadialGradientBrush();
        brush.GradientStops.Add(new GradientStop(Color.FromArgb(alpha, r, g, b), 0.15));
        brush.GradientStops.Add(new GradientStop(Color.FromArgb(0, r, g, b), 0.7));
        brush.Freeze();
        return brush;
    }

    private void BuildSparks()
    {
        var streak = new LinearGradientBrush(Color.FromArgb(0, 0xFF, 0x5A, 0x6E), Color.FromRgb(0xFF, 0xE0, 0xE4), 0);
        streak.GradientStops.Insert(1, new GradientStop(Color.FromRgb(0xFF, 0x80, 0x90), 0.6));
        streak.Freeze();
        foreach (var (angle, distance, delay) in SparkSpecs)
        {
            var scale = new ScaleTransform(0.4, 1);
            var move = new TranslateTransform(30, 0);
            var spark = new Rectangle
            {
                Width = 14, Height = 2, RadiusX = 1, RadiusY = 1, Fill = streak, Opacity = 0,
                RenderTransform = new TransformGroup { Children = { scale, move, new RotateTransform(angle) } },
            };
            Canvas.SetLeft(spark, Center.X);
            Canvas.SetTop(spark, Center.Y - 1);
            Sparks.Children.Add(spark);
            Loaded += (_, _) =>
            {
                if (!SystemParameters.ClientAreaAnimation) return;
                var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
                Repeat(move, TranslateTransform.XProperty, 2, delay, (0, 30, null), (2, distance, ease));
                Repeat(scale, ScaleTransform.ScaleXProperty, 2, delay, (0, 0.4, null), (2, 1.2, ease));
                Repeat(spark, OpacityProperty, 2, delay, (0, 0), (0.24, 1), (1.4, 0.8), (2, 0));
            };
        }
    }

    private void BuildArcs()
    {
        foreach (var (data, delay, light) in ArcSpecs)
        {
            var geometry = Geometry.Parse(data);
            // A wide faint stroke under a thin bright one stands in for a glow (no blur effect).
            var glow = new Path { Data = geometry, Stroke = new SolidColorBrush(Color.FromArgb(0x59, 0xFF, 0x2D, 0x46)), StrokeThickness = 6,
                StrokeLineJoin = PenLineJoin.Round, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round };
            var core = new Path { Data = geometry, Stroke = new SolidColorBrush(light ? Color.FromRgb(0xFF, 0xB3, 0xBC) : Color.FromRgb(0xFF, 0x5A, 0x6E)),
                StrokeThickness = 2.5, StrokeLineJoin = PenLineJoin.Round, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round };
            var arc = new Canvas { Opacity = 0, Children = { glow, core } };
            Arcs.Children.Add(arc);
            // Dash lengths are in multiples of the stroke width, so each stroke gets its own scale.
            foreach (var path in new[] { glow, core })
            {
                var unit = 100 / path.StrokeThickness;
                path.StrokeDashArray = new DoubleCollection { unit, unit };
                path.StrokeDashOffset = unit;
                Loaded += (_, _) =>
                {
                    if (!SystemParameters.ClientAreaAnimation) return;
                    Repeat(path, Shape.StrokeDashOffsetProperty, 2.4, delay, (0, unit), (0.72, 0), (1.2, -unit), (2.4, -unit));
                };
            }
            Loaded += (_, _) =>
            {
                if (!SystemParameters.ClientAreaAnimation) return;
                Repeat(arc, OpacityProperty, 2.4, delay, (0, 0), (0.2, 1), (0.72, 1), (1.2, 0), (2.4, 0));
            };
        }
    }

    private static void Forever(IAnimatable target, DependencyProperty property, double from, double to, double seconds,
        bool autoReverse, bool linear = false)
    {
        var animation = new DoubleAnimation(from, to, TimeSpan.FromSeconds(seconds))
        {
            AutoReverse = autoReverse,
            RepeatBehavior = RepeatBehavior.Forever,
            EasingFunction = linear ? null : new SineEase { EasingMode = EasingMode.EaseInOut },
        };
        target.BeginAnimation(property, animation);
    }

    /// <summary>A looping keyframe animation of <paramref name="period"/> seconds that starts after <paramref name="delay"/>.</summary>
    private static void Repeat(IAnimatable target, DependencyProperty property, double period, double delay,
        params (double At, double Value, IEasingFunction? Ease)[] frames)
    {
        var animation = new DoubleAnimationUsingKeyFrames
        {
            Duration = TimeSpan.FromSeconds(period),
            RepeatBehavior = RepeatBehavior.Forever,
            BeginTime = TimeSpan.FromSeconds(delay),
        };
        foreach (var (at, value, ease) in frames)
            animation.KeyFrames.Add(new EasingDoubleKeyFrame(value, KeyTime.FromTimeSpan(TimeSpan.FromSeconds(at)), ease));
        target.BeginAnimation(property, animation);
    }

    private static void Repeat(IAnimatable target, DependencyProperty property, double period, double delay,
        params (double At, double Value)[] frames) =>
        Repeat(target, property, period, delay, frames.Select(f => (f.At, f.Value, (IEasingFunction?)null)).ToArray());
}
