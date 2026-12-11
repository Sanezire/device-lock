using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Threading;
using Forms = System.Windows.Forms;

namespace RemoteLock.App;

/// <summary>
/// "Access granted" animation on the normal desktop. It is shown covered (doors closed) while the lock
/// screen is still up, then plays as soon as Windows switches back, so the desktop never flashes.
/// </summary>
public partial class OutroWindow : Window
{
    private const double Total = 3.0;
    private readonly DispatcherTimer _wait = new() { Interval = TimeSpan.FromMilliseconds(30) };
    private readonly Task<System.Media.SoundPlayer?> _sound;
    private DateTime _waitingSince;
    private bool _started;

    public OutroWindow(LockAppearance look, BitmapSource? desktop, string by)
    {
        InitializeComponent();
        Desktop.Source = desktop;
        Spaced.SetText(Granted, "ACCESS GRANTED");
        Welcome.Text = $"Welcome back, {look.Owner}";
        Spaced.SetText(SourceText, by);
        for (var i = 0; i < 8; i++)
            Segments.Children.Add(new Rectangle { Fill = Brushes.White, Opacity = 0.15, Margin = new Thickness(2, 0, 2, 0) });
        _sound = look.Sound ? IntroView.PreloadSound("unlock-powerdown.wav") : Task.FromResult<System.Media.SoundPlayer?>(null);

        var bounds = Forms.Screen.PrimaryScreen!.Bounds;
        SourceInitialized += (_, _) => Native.SetWindowPos(new WindowInteropHelper(this).Handle,
            new IntPtr(-1), bounds.X, bounds.Y, bounds.Width, bounds.Height, 0x0010 | 0x0040); // no activate, show
        PreviewMouseDown += (_, _) => Skip();
        _wait.Tick += (_, _) => StartWhenVisible();
    }

    /// <summary>Shows the closed doors and completes once they have been drawn.</summary>
    public Task ShowCoveringAsync()
    {
        var rendered = new TaskCompletionSource();
        ContentRendered += (_, _) => rendered.TrySetResult();
        Show();
        _waitingSince = DateTime.UtcNow;
        _wait.Start();
        return rendered.Task;
    }

    /// <summary>A still of the middle of the animation, for screenshots.</summary>
    public void ShowStill()
    {
        RedHex.Opacity = 0; WhiteHex.Opacity = 1; ShackleLift.Y = -14; ShackleTurn.Angle = -28;
        Granted.Opacity = Welcome.Opacity = Source.Opacity = 1; GrantedMove.Y = WelcomeMove.Y = 0;
        foreach (UIElement segment in Segments.Children) segment.Opacity = 1;
    }

    private void StartWhenVisible()
    {
        if (Native.InputDesktopName() == Native.DefaultDesktop) Play();
        else if (DateTime.UtcNow - _waitingSince > TimeSpan.FromSeconds(8)) Close(); // the unlock never happened
    }

    private async void Play()
    {
        _wait.Stop();
        if (_started) return;
        _started = true;
        if (!SystemParameters.ClientAreaAnimation)
        {
            ShowStill();
            Add(this, OpacityProperty, (1.2, 1), (1.5, 0));
            Finish(1.5);
            return;
        }

        var half = ActualHeight / 2;
        Add(ShackleLift, TranslateTransform.YProperty, (0.15, 0), (0.45, -14));
        Add(ShackleTurn, RotateTransform.AngleProperty, (0.45, 0), (0.75, -28));
        Add(Wave, OpacityProperty, (0.2, 0), (0.25, 0.9), (1.3, 0));
        Add(WaveScale, ScaleTransform.ScaleXProperty, (0.2, 0.2), (1.3, 3.2));
        Add(WaveScale, ScaleTransform.ScaleYProperty, (0.2, 0.2), (1.3, 3.2));
        Add(RedHex, OpacityProperty, (0.35, 1), (0.75, 0));
        Add(WhiteHex, OpacityProperty, (0.35, 0), (0.75, 1));
        Add(Granted, OpacityProperty, (0.6, 0), (1.1, 1));
        Add(GrantedMove, TranslateTransform.YProperty, (0.6, 16), (1.1, 0));
        Add(Welcome, OpacityProperty, (0.6, 0), (1.1, 1));
        Add(WelcomeMove, TranslateTransform.YProperty, (0.6, 16), (1.1, 0));
        Add(Source, OpacityProperty, (0.9, 0), (1.3, 1));
        for (var i = 0; i < Segments.Children.Count; i++)
            Add(Segments.Children[i], OpacityProperty, (1.05 + 0.06 * i, 0.15), (1.1 + 0.06 * i, 1));
        // Blast doors: the content clears, a seam flashes, and the halves slide apart.
        Add(Center, OpacityProperty, (2.0, 1), (2.3, 0));
        Add(ContentScale, ScaleTransform.ScaleXProperty, (2.0, 1), (2.3, 1.15));
        Add(ContentScale, ScaleTransform.ScaleYProperty, (2.0, 1), (2.3, 1.15));
        Add(Seam, OpacityProperty, (2.0, 0), (2.2, 1), (2.6, 0));
        Add(TopMove, TranslateTransform.YProperty, (2.2, 0), (2.9, -half - 4));
        Add(BottomMove, TranslateTransform.YProperty, (2.2, 0), (2.9, half + 4));
        Finish(Total);

        try { (await _sound)?.Play(); }
        catch (Exception e) { Log.Error("Unlock sound failed", e); }
    }

    private void Skip()
    {
        _wait.Stop();
        var fade = new DoubleAnimation(Opacity, 0, TimeSpan.FromMilliseconds(150));
        fade.Completed += (_, _) => Close();
        BeginAnimation(OpacityProperty, fade);
    }

    private void Finish(double seconds)
    {
        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(seconds) };
        timer.Tick += (_, _) => { timer.Stop(); Close(); };
        timer.Start();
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
