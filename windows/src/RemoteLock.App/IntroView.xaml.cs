using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Threading;

namespace RemoteLock.App;

/// <summary>
/// The "Iraac has locked this device" intro. About 4.2 s; the title lands on the peak of the
/// charge-up sound at 1.8 s. Any key or click ends it early.
/// </summary>
public partial class IntroView : UserControl
{
    private const double Total = 4.2;
    /// <summary>Invisible but still drawn, so caches are ready before an element appears.</summary>
    private const double Hidden = 0.004;
    private bool _running;
    private System.Media.SoundPlayer? _sound;

    /// <summary>Loads the sound off the UI thread so starting it never stalls the first frames.</summary>
    public static Task<System.Media.SoundPlayer?> PreloadSound(string name = "lock-crackle.wav") => Task.Run(() =>
    {
        try
        {
            var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(name);
            if (stream is null) return null;
            var player = new System.Media.SoundPlayer(stream);
            player.Load();
            return player;
        }
        catch (Exception e) { Log.Error("Lock sound failed to load", e); return null; }
    });

    public IntroView()
    {
        InitializeComponent();
        Spaced.SetText(SubtitleText, "has locked this device");
        Spaced.SetText(Hint, "PRESS ANY KEY TO CONTINUE");
    }

    public event Action? Finished;
    /// <summary>The intro starts fading: whatever is behind it must be visible from now on.</summary>
    public event Action? Revealing;

    public void Configure(string owner, BitmapSource? backdrop)
    {
        Owner.Text = string.IsNullOrWhiteSpace(owner) ? "Iraac" : owner.Trim();
        Backdrop.Source = backdrop;
    }

    /// <param name="sound">Only one screen plays the sound.</param>
    public void Play(System.Media.SoundPlayer? sound)
    {
        _running = true;
        _frames = 0;
        _slowest = TimeSpan.Zero;
        _started = DateTime.UtcNow;
        CompositionTarget.Rendering += CountFrame;
        // The self-test forces animation on, as build machines usually have Windows animations off.
        if (!SystemParameters.ClientAreaAnimation && Environment.GetEnvironmentVariable("REMOTELOCK_ANIMATE") != "1")
        {
            // Animations are turned off in Windows: show the finished frame briefly instead.
            ShowFinal();
            Add(this, OpacityProperty, (2.2, 1), (2.5, 0));
            After(2.2, () => Revealing?.Invoke());
            Finish(2.5);
            return;
        }
        PlaySound(sound);

        var height = ActualHeight > 0 ? ActualHeight : 1080;
        // The sound charges up and peaks at 1.8 s, then cuts out: the name lands on that peak.
        if (Raw.Visibility == Visibility.Visible) Add(Raw, OpacityProperty, (0, 1), (0.35, 0));
        Add(Sweep, OpacityProperty, (0.15, Hidden), (0.2, 1), (0.9, 1), (0.95, 0));
        Add(SweepMove, TranslateTransform.YProperty, (0.15, 0), (0.9, height));
        // Logo flickers on like a light that's struggling, then holds.
        Add(Logo, OpacityProperty, (0.3, Hidden), (0.4, 1), (0.45, 0.15), (0.55, 1), (0.6, 0.35), (0.7, 1));
        Add(LogoScale, ScaleTransform.ScaleXProperty, (0.3, 0.82), (0.7, 1));
        Add(LogoScale, ScaleTransform.ScaleYProperty, (0.3, 0.82), (0.7, 1));
        Add(Hex, Shape.StrokeDashOffsetProperty, (0.3, 120), (1.0, 0));
        // The bolt flashes harder as the charge builds.
        Add(BoltFlash, OpacityProperty, (0.8, 0), (0.85, 0.6), (0.95, 0), (1.2, 0), (1.25, 0.8), (1.35, 0), (1.75, 0), (1.8, 1), (2.2, 0.3));
        Add(Sparks, OpacityProperty, (0.7, Hidden), (0.75, 1), (0.85, 0), (0.95, 1), (1.05, 0.25), (1.75, 0.25), (1.8, 1), (2.0, 0.4));
        Add(TitleWrap, OpacityProperty, (1.35, Hidden), (1.8, 1));
        Add(TitleScale, ScaleTransform.ScaleXProperty, (1.35, 1.6), (1.8, 1));
        Add(TitleShake, TranslateTransform.XProperty, (1.85, 0), (1.9, -6), (1.95, 4), (2.0, 0));
        Add(Subtitle, OpacityProperty, (2.0, Hidden), (2.4, 1));
        Add(SubtitleMove, TranslateTransform.YProperty, (2.0, 12), (2.4, 0));
        Add(LeftLine, ScaleTransform.ScaleXProperty, (2.1, 0), (2.5, 1));
        Add(RightLine, ScaleTransform.ScaleXProperty, (2.1, 0), (2.5, 1));
        Add(Hint, OpacityProperty, (2.5, Hidden), (2.8, 1));
        Add(this, OpacityProperty, (3.8, 1), (Total, 0));
        After(3.8, () => Revealing?.Invoke());
        Finish(Total);
    }

    /// <summary>Ends the intro now (key press, click, or another screen skipped).</summary>
    public void Skip()
    {
        if (!_running) return;
        Revealing?.Invoke();
        var fade = new DoubleAnimation(Opacity, 0, TimeSpan.FromMilliseconds(160));
        fade.Completed += (_, _) => Done();
        BeginAnimation(OpacityProperty, fade);
    }

    private static void After(double seconds, Action action)
    {
        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(seconds) };
        timer.Tick += (_, _) => { timer.Stop(); action(); };
        timer.Start();
    }

    /// <summary>
    /// Flattens the static background into one image and the glowing name into another, once,
    /// before the animation runs. Call after layout.
    /// </summary>
    public void Bake()
    {
        try
        {
            UpdateLayout(); // the intro was collapsed until now, so it has no size yet
            var dpi = VisualTreeHelper.GetDpi(this);
            Baked.Source = Snap(Layers, ActualWidth, ActualHeight, dpi);
            if (Baked.Source is null) return;
            if (Backdrop.Source is { } raw) { Raw.Source = raw; Raw.Visibility = Visibility.Visible; Raw.Opacity = 1; }
            Baked.Visibility = Visibility.Visible;
            Layers.Visibility = Visibility.Collapsed;

            // Same box as before (the -48 margin stays), now holding a picture of the glowing name.
            if (Snap(TitleArt, TitleArt.ActualWidth, TitleArt.ActualHeight, dpi) is { } title)
            {
                var size = new Size(TitleArt.ActualWidth, TitleArt.ActualHeight);
                TitleArt.Padding = new Thickness(0);
                TitleArt.Child = new Image { Source = title, Width = size.Width, Height = size.Height, Stretch = Stretch.Fill };
            }
        }
        catch (Exception e) { Log.Error("Intro bake failed; drawing live instead", e); }
    }

    private static BitmapSource? Snap(Visual visual, double width, double height, DpiScale dpi)
    {
        var w = (int)Math.Ceiling(width * dpi.DpiScaleX);
        var h = (int)Math.Ceiling(height * dpi.DpiScaleY);
        if (w <= 0 || h <= 0) return null;
        // Drawing through a VisualBrush ignores the element's position in its parent.
        var drawing = new DrawingVisual();
        using (var dc = drawing.RenderOpen())
            dc.DrawRectangle(new VisualBrush(visual) { Stretch = Stretch.None, AlignmentX = AlignmentX.Left, AlignmentY = AlignmentY.Top },
                null, new Rect(0, 0, width, height));
        var bitmap = new RenderTargetBitmap(w, h, dpi.PixelsPerInchX, dpi.PixelsPerInchY, PixelFormats.Pbgra32);
        bitmap.Render(drawing);
        bitmap.Freeze();
        return bitmap;
    }

    private void Finish(double seconds)
    {
        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(seconds) };
        timer.Tick += (_, _) => { timer.Stop(); Done(); };
        timer.Start();
    }

    private int _frames;
    private DateTime _started;
    private TimeSpan _lastFrame, _slowest;

    private void CountFrame(object? sender, EventArgs e)
    {
        // RenderingTime only advances on real frames; repeated values are the same frame.
        var now = ((RenderingEventArgs)e).RenderingTime;
        if (now == _lastFrame) return;
        if (_frames > 0 && now - _lastFrame > _slowest) _slowest = now - _lastFrame;
        _lastFrame = now;
        _frames++;
    }

    private void Done()
    {
        if (!_running) return;
        _running = false;
        CompositionTarget.Rendering -= CountFrame;
        var seconds = (DateTime.UtcNow - _started).TotalSeconds;
        var tier = RenderCapability.Tier >> 16;
        var source = PresentationSource.FromVisual(this) as HwndSource;
        var software = source?.CompositionTarget?.RenderMode == RenderMode.SoftwareOnly;
        if (seconds > 0.5)
            Log.Info($"Intro: {_frames} frames in {seconds:0.00} s ({_frames / seconds:0} fps), slowest frame {_slowest.TotalMilliseconds:0} ms, " +
                     $"render tier {tier}{(software ? " software-only" : "")}, {ActualWidth:0}x{ActualHeight:0}");
        Finished?.Invoke();
    }

    /// <summary>The last frame, for screenshots and when animations are off.</summary>
    public void ShowFinal()
    {
        Logo.Opacity = 1; LogoScale.ScaleX = LogoScale.ScaleY = 1; Hex.StrokeDashOffset = 0;
        Sparks.Opacity = 0.4; TitleWrap.Opacity = 1; TitleScale.ScaleX = 1;
        Subtitle.Opacity = 1; SubtitleMove.Y = 0; LeftLine.ScaleX = RightLine.ScaleX = 1; Hint.Opacity = 1;
    }

    private void PlaySound(System.Media.SoundPlayer? sound)
    {
        if (sound is null) return;
        _sound = sound;
        try { sound.Play(); }
        catch (Exception e) { Log.Error("Lock sound failed", e); }
    }

    private static void Add(IAnimatable target, DependencyProperty property, params (double At, double Value)[] frames)
    {
        var animation = new DoubleAnimationUsingKeyFrames { FillBehavior = FillBehavior.HoldEnd };
        animation.KeyFrames.Add(new DiscreteDoubleKeyFrame(frames[0].Value, KeyTime.FromTimeSpan(TimeSpan.Zero)));
        foreach (var (at, value) in frames)
            animation.KeyFrames.Add(new EasingDoubleKeyFrame(value, KeyTime.FromTimeSpan(TimeSpan.FromSeconds(at)),
                new CubicEase { EasingMode = EasingMode.EaseOut }));
        target.BeginAnimation(property, animation);
    }
}
