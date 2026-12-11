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
/// The "Iraac has locked this device" intro. About 4.6 s; the title lands on the peak of the
/// 2.5 s charge-up sound. Any key or click ends it early.
/// </summary>
public partial class IntroView : UserControl
{
    private const double Total = 4.6;
    private bool _running;
    private System.Media.SoundPlayer? _sound;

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
    public void Play(bool sound)
    {
        _running = true;
        if (!SystemParameters.ClientAreaAnimation)
        {
            // Animations are turned off in Windows: show the finished frame briefly instead.
            ShowFinal();
            Add(this, OpacityProperty, (2.2, 1), (2.5, 0));
            Finish(2.5);
            return;
        }
        if (sound) PlaySound();

        var height = ActualHeight > 0 ? ActualHeight : 1080;
        Add(Veil, OpacityProperty, (0, 0), (0.4, 0.86));
        Add(Sweep, OpacityProperty, (0.2, 0), (0.25, 1), (1.0, 1), (1.05, 0));
        Add(SweepMove, TranslateTransform.YProperty, (0.2, 0), (1.0, height));
        // Logo flickers on like a light that's struggling, then holds.
        Add(Logo, OpacityProperty, (0.35, 0), (0.45, 1), (0.5, 0.15), (0.6, 1), (0.65, 0.35), (0.75, 1));
        Add(LogoScale, ScaleTransform.ScaleXProperty, (0.35, 0.82), (0.75, 1));
        Add(LogoScale, ScaleTransform.ScaleYProperty, (0.35, 0.82), (0.75, 1));
        Add(Hex, Shape.StrokeDashOffsetProperty, (0.35, 120), (1.1, 0));
        // The bolt flashes as the charge builds.
        Add(BoltGlow, DropShadowEffect.OpacityProperty, (1.0, 0), (1.05, 1), (1.15, 0), (1.5, 0), (1.55, 1), (1.7, 0), (2.4, 0), (2.45, 1), (2.8, 0.3));
        Add(Sparks, OpacityProperty, (0.75, 0), (0.8, 1), (0.9, 0), (1.0, 1), (1.1, 0.25), (2.4, 0.25), (2.45, 1), (2.6, 0.4));
        // The name slams in on the peak of the sound.
        Add(TitleWrap, OpacityProperty, (1.9, 0), (2.45, 1));
        Add(TitleScale, ScaleTransform.ScaleXProperty, (1.9, 1.6), (2.45, 1));
        Add(TitleBlur, BlurEffect.RadiusProperty, (1.9, 14), (2.45, 0));
        Add(TitleShake, TranslateTransform.XProperty, (2.55, 0), (2.6, -6), (2.65, 4), (2.7, 0));
        Add(TitleGlow, DropShadowEffect.BlurRadiusProperty, (2.45, 80), (2.9, 40));
        Add(Subtitle, OpacityProperty, (2.6, 0), (3.0, 1));
        Add(SubtitleMove, TranslateTransform.YProperty, (2.6, 12), (3.0, 0));
        Add(LeftLine, ScaleTransform.ScaleXProperty, (2.7, 0), (3.1, 1));
        Add(RightLine, ScaleTransform.ScaleXProperty, (2.7, 0), (3.1, 1));
        Add(Hint, OpacityProperty, (3.1, 0), (3.4, 1));
        Add(this, OpacityProperty, (4.2, 1), (Total, 0));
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

    private void Done()
    {
        if (!_running) return;
        _running = false;
        Finished?.Invoke();
    }

    /// <summary>The last frame, for screenshots and when animations are off.</summary>
    public void ShowFinal()
    {
        Logo.Opacity = 1; LogoScale.ScaleX = LogoScale.ScaleY = 1; Hex.StrokeDashOffset = 0;
        Sparks.Opacity = 0.4; TitleWrap.Opacity = 1; TitleScale.ScaleX = 1; TitleBlur.Radius = 0;
        Subtitle.Opacity = 1; SubtitleMove.Y = 0; LeftLine.ScaleX = RightLine.ScaleX = 1; Hint.Opacity = 1;
    }

    private void PlaySound()
    {
        try
        {
            var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("lock-crackle.wav");
            if (stream is null) return;
            _sound = new System.Media.SoundPlayer(stream);
            _sound.Play();
        }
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
