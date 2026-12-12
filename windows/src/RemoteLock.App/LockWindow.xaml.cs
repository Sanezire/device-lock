using System.Windows;
using System.Windows.Input;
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
    private readonly int _testSeconds;
    private DateTime? _testEnds;
    private bool _checking;
    private readonly bool _photo;
    private int _wrongTries;
    private bool _photoTaken;

    /// <param name="passwords">Null for secondary monitors, which only show the clock and message.</param>
    public LockWindow(LockAppearance appearance, PasswordService? passwords, int testSeconds = 0)
    {
        InitializeComponent();
        _passwords = passwords;
        _testSeconds = testSeconds;
        Spaced.SetText(Brand, AppInfo.Name.ToUpperInvariant());
        Spaced.SetText(Machine, Environment.MachineName.ToUpperInvariant());
        Spaced.SetText(Restricted, "ACCESS RESTRICTED");
        Message.Text = appearance.Message;
        var phones = appearance.PairedPhones;
        PhoneState.Visibility = phones > 0 ? Visibility.Visible : Visibility.Collapsed;
        Spaced.SetText(Phones, phones == 1 ? "1 PHONE PAIRED" : $"{phones} PHONES PAIRED");
        Apply(appearance);
        _photo = appearance.Photo && passwords is not null;
        PhotoNotice.Visibility = _photo ? Visibility.Visible : Visibility.Collapsed;
        if (passwords is null) { Entry.Visibility = Visibility.Collapsed; Emblem.Visibility = Visibility.Collapsed; }
        _timer.Tick += (_, _) => Tick();
        _timer.Start();
        Tick();
        PreviewKeyDown += OnAnyKey;
        PreviewMouseDown += (_, _) => { if (IntroShowing) IntroSkipRequested?.Invoke(); };
        Intro.Finished += () =>
        {
            Root.Visibility = Visibility.Visible;
            Intro.Visibility = Visibility.Collapsed;
            if (_testSeconds > 0) _testEnds = DateTime.UtcNow.AddSeconds(_testSeconds);
            FocusPassword();
        };
        if (testSeconds > 0) _testEnds = DateTime.UtcNow.AddSeconds(testSeconds + 5);
    }

    public event Action? Unlocked;

    public void ShowCallNotice(bool live, bool screen, string owner)
    {
        CallNotice.Owner = owner;
        CallNotice.Screen = screen;
        CallNotice.Visibility = live ? Visibility.Visible : Visibility.Collapsed;
    }
    public void ShowAlarm(bool ringing, string owner)
    {
        var showing = AlarmNotice.Visibility == Visibility.Visible;
        if (ringing == showing) return;
        AlarmNotice.Visibility = ringing ? Visibility.Visible : Visibility.Collapsed;
        if (!ringing) { AlarmDot.BeginAnimation(OpacityProperty, null); return; }
        Spaced.SetText(AlarmLabel, "FIND MY LAPTOP");
        AlarmText.Text = $"{owner} is looking for this laptop";
        if (SystemParameters.ClientAreaAnimation)
            AlarmDot.BeginAnimation(OpacityProperty, new System.Windows.Media.Animation.DoubleAnimation(1, 0.3, TimeSpan.FromSeconds(0.5))
                { AutoReverse = true, RepeatBehavior = System.Windows.Media.Animation.RepeatBehavior.Forever });
    }

    public void ShowPhoneMessage(string? text, string owner)
    {
        NotePanel.Visibility = string.IsNullOrEmpty(text) ? Visibility.Collapsed : Visibility.Visible;
        if (text is null || NoteText.Text == text) return;
        NoteText.Text = text;
        Spaced.SetText(NoteFrom, $"MESSAGE FROM {owner.ToUpperInvariant()}");
    }

    /// <summary>Raised when the person presses a key or clicks during the intro.</summary>
    public event Action? IntroSkipRequested;

    public bool IntroShowing => Intro.Visibility == Visibility.Visible;

    /// <summary>Shows the intro's first frame. <see cref="StartIntro"/> sets it moving.</summary>
    public void ShowIntro(string owner, System.Media.SoundPlayer? sound, bool animate = true)
    {
        Intro.Configure(owner);
        Intro.Visibility = Visibility.Visible;
        _introSound = sound;
        if (!animate) { Intro.ShowFinal(); return; }
        // The lock screen is fully covered until the intro fades, so don't spend frames drawing it.
        Root.Visibility = Visibility.Hidden;
        Intro.Revealing += () => Root.Visibility = Visibility.Visible;
        Intro.Bake();
        ContentRendered += (_, _) => IntroDrawn = true;
        if (IsVisible) Dispatcher.BeginInvoke(() => IntroDrawn = true, DispatcherPriority.ContextIdle);
    }

    /// <summary>True once the window has drawn the intro's first frame.</summary>
    public bool IntroDrawn { get; private set; }

    public void StartIntro()
    {
        if (IntroShowing) Intro.Play(_introSound);
    }

    private System.Media.SoundPlayer? _introSound;

    public void SkipIntro() => Intro.Skip();

    public void FocusPassword()
    {
        if (!IntroShowing) Password.Focus();
    }

    private void OnAnyKey(object sender, KeyEventArgs e)
    {
        if (!IntroShowing) return;
        e.Handled = true; // keys during the intro skip it and never reach the password box
        IntroSkipRequested?.Invoke();
    }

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
        Clock.Text = now.ToString("HH:mm");
        Spaced.SetText(Date, now.ToString("ddd d MMM yyyy").ToUpperInvariant());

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
        if (_passwords is null || IntroShowing || _checking || _throttle.RemainingDelay > TimeSpan.Zero || Password.Password.Length == 0) return;
        _checking = true;
        var attempt = Password.Password;
        Password.Clear();
        Feedback.Text = "Checking…";
        var ok = await Task.Run(() => _passwords.Verify(attempt));
        _checking = false;
        if (ok) { Unlocked?.Invoke(); return; }
        _throttle.RecordFailure();
        ActivityLog.Record(_passwords.Store, ActivityKinds.Failed, "Wrong password", "On the lock screen");
        // One photo per lock, on the third wrong try, so a typo or two doesn't photograph the owner.
        if (_photo && !_photoTaken && ++_wrongTries >= Photos.WrongTriesBeforePhoto)
        {
            _photoTaken = true;
            var store = _passwords.Store;
            _ = Task.Run(async () =>
            {
                if (await PhotoStore.CaptureAsync() is { } jpeg) Photos.Attach(store, new PhotoStore().Save(jpeg));
            });
        }
        Feedback.Text = "That password is not right.";
        FocusPassword();
    }
}
