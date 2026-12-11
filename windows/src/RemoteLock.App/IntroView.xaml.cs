using System.Reflection;
using System.Windows;
using System.Windows.Controls;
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
        _started = DateTime.UtcNow;
        CompositionTarget.Rendering += CountFrame;
        // The self-test forces animation on, as build machines usually have Windows animations off.
        if (!SystemParameters.ClientAreaAnimation && Environment.GetEnvironmentVariable("REMOTELOCK_ANIMATE") != "1")
        {
            // Animations are turned off in Windows: show the finished frame briefly instead.
            ShowFinal();
            Add(this, OpacityProperty, (2.2, 1), (2.5, 0));
            Finish(2.5);
            return;
        }
        PlaySound(sound);

        var height = ActualHeight > 0 ? ActualHeight : 1080;
        // The sound charges up and peaks at 1.8 s, then cuts out: the name lands on that peak.
        Add(Veil, OpacityProperty, (0, 0), (0.35, 0.86));
        Add(Sweep, OpacityProperty, (0.15, Hidden), (0.2, 1), (0.9, 1), (0.95, 0));
        Add(SweepMove, TranslateTransform.YProperty, (0.15, 0), (0.9, height));
        // Logo flickers on like a light that's struggling, then holds.
        Add(Logo, OpacityProperty, (0.3, Hidden), (0.4, 1), (0.45, 0.15), (0.55, 1), (0.6, 0.35), (0.7, 1));
        Add(LogoScale, ScaleTransform.ScaleXProperty, (0.3, 0.82), (0.7, 1));
        Add(LogoScale, ScaleTransform.ScaleYProperty, (0.3, 0.82), (0.7, 1));
        Add(Hex, Shape.StrokeDashOffsetProperty, (0.3, 120), (1.0, 0));
        // The bolt flashes harder as the charge builds.
        Add(BoltGlow, DropShadowEffect.OpacityProperty, (0.8, 0), (0.85, 0.6), (0.95, 0), (1.2, 0), (1.25, 0.8), (1.35, 0), (1.75, 0), (1.8, 1), (2.2, 0.3));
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
        Finish(Total);
    }

    /// <summary>Ends the intro now (key press, click, or another screen skipped).</summary>
    public void Skip()
    {
        if (!_running) return;
        var fade = new DoubleAnimation(Opacity, 0, TimeSpan.FromMilliseconds(160));
        fade.Completed += (_, _) => Done();
        BeginAnimation(OpacityProperty, fade);
    }

    private void Finish(double seconds)
    {
        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(seconds) };
        timer.Tick += (_, _) => { timer.Stop(); Done(); };
        timer.Start();
    }

    private int _frames;
    private DateTime _started;

    private void CountFrame(object? sender, EventArgs e) => _frames++;

    private void Done()
    {
        if (!_running) return;
        _running = false;
        CompositionTarget.Rendering -= CountFrame;
        var seconds = (DateTime.UtcNow - _started).TotalSeconds;
        if (seconds > 0.5) Log.Info($"Intro: {_frames} frames in {seconds:0.00} s ({_frames / seconds:0} fps)");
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
