using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using RemoteLock.Core;

namespace RemoteLock.App;

public partial class LockWindow : Window
{
    private readonly PasswordService? _passwords;
    private readonly AttemptThrottle _throttle = new();
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(250) };
    private readonly DateTime? _testEnds;
    private bool _checking;

    /// <param name="passwords">Null for secondary monitors, which only show the clock and message.</param>
    public LockWindow(LockAppearance appearance, PasswordService? passwords, int testSeconds = 0)
    {
        InitializeComponent();
        _passwords = passwords;
        Message.Text = appearance.Message;
        Apply(appearance);
        if (passwords is null) Entry.Visibility = Visibility.Collapsed;
        if (testSeconds > 0) _testEnds = DateTime.UtcNow.AddSeconds(testSeconds);
        _timer.Tick += (_, _) => Tick();
        _timer.Start();
        Tick();
        Loaded += (_, _) => FocusPassword();
    }

    public event Action? Unlocked;

    public void FocusPassword() => Password.Focus();

    private void Apply(LockAppearance appearance)
    {
        try { Root.Background = (Brush)new BrushConverter().ConvertFromString(appearance.Color)!; }
        catch (FormatException) { }
        if (appearance.Image is null || !File.Exists(appearance.Image)) return;
        try
        {
            var image = new BitmapImage();
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.UriSource = new Uri(appearance.Image);
            image.EndInit();
            Wallpaper.Source = image;
            Scrim.Visibility = Visibility.Visible;
        }
        catch (Exception e) { Log.Error("Background picture could not be loaded", e); }
    }

    private void Tick()
    {
        var now = DateTime.Now;
        Clock.Text = now.ToString("t");
        Date.Text = now.ToString("D");

        var wait = _throttle.RemainingDelay;
        UnlockButton.IsEnabled = !_checking && wait == TimeSpan.Zero;
        if (wait > TimeSpan.Zero) Feedback.Text = $"Too many attempts. Try again in {Math.Ceiling(wait.TotalSeconds)} s.";
        else if (Feedback.Text.StartsWith("Too many")) Feedback.Text = "";

        if (_testEnds is not { } end) return;
        var left = end - DateTime.UtcNow;
        TestNotice.Visibility = Visibility.Visible;
        TestNotice.Text = $"Test lock: releases in {Math.Max(0, Math.Ceiling(left.TotalSeconds))} s.";
        if (left <= TimeSpan.Zero) Unlocked?.Invoke();
    }

    private async void OnUnlock(object sender, RoutedEventArgs e)
    {
        if (_passwords is null || _checking || _throttle.RemainingDelay > TimeSpan.Zero || Password.Password.Length == 0) return;
        _checking = true;
        var attempt = Password.Password;
        Password.Clear();
        Feedback.Text = "Checking…";
        var ok = await Task.Run(() => _passwords.Verify(attempt));
        _checking = false;
        if (ok) { Unlocked?.Invoke(); return; }
        _throttle.RecordFailure();
        Feedback.Text = "That password is not right.";
        FocusPassword();
    }
}
