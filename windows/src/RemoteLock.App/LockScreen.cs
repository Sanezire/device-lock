using System.Diagnostics;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using RemoteLock.Core;
using Forms = System.Windows.Forms;

namespace RemoteLock.App;

/// <summary>The child process that lives on the private desktop.</summary>
public static class LockScreen
{
    /// <summary>
    /// Tells the tray app the password was accepted, so it can put the unlock animation up on the normal
    /// desktop first. Waits at most 800 ms: if the tray app is stuck, we leave anyway.
    /// </summary>
    private static Task WaitForOutroAsync(string desktopName) => Task.Run(() =>
    {
        try
        {
            if (!EventWaitHandle.TryOpenExisting($@"Local\{desktopName}-unlocking", out var unlocking)) return;
            using (unlocking) unlocking.Set();
            if (EventWaitHandle.TryOpenExisting($@"Local\{desktopName}-outro", out var ready))
                using (ready) ready.WaitOne(800);
        }
        catch (Exception e) { Log.Error("Unlock animation handshake failed", e); }
    });

    public static void Run(Application app, string desktopName, int parentId, int testSeconds)
    {
        var store = AppData.OpenStore();
        try { File.Delete(Path.Combine(AppData.Folder, "intro-backdrop.png")); } catch (IOException) { }
        var passwords = new PasswordService(store);
        var appearance = LockAppearance.Load(store);
        var finished = false;

        async void Finish(int code)
        {
            if (finished) return;
            finished = true;
            if (code == DesktopLockController.UnlockedByUser) await WaitForOutroAsync(desktopName);
            await Native.ReturnToDefaultAsync().ConfigureAwait(true);
            app.Shutdown(code);
        }

        // A crash here ends with a non-zero code and the parent locks Windows instead.
        app.DispatcherUnhandledException += (_, e) => Log.Error("Lock screen error", e.Exception);
        // Sign-out and shutdown must never be blocked.
        app.SessionEnding += (_, _) => finished = true;

        var windows = new List<LockWindow>();
        foreach (var screen in Forms.Screen.AllScreens.OrderByDescending(s => s.Primary))
        {
            var window = new LockWindow(appearance, screen.Primary ? passwords : null, testSeconds);
            window.Unlocked += () => Finish(DesktopLockController.UnlockedByUser);
            window.Closing += (_, e) => e.Cancel = !finished;
            var bounds = screen.Bounds;
            window.SourceInitialized += (_, _) => Native.SetWindowPos(new WindowInteropHelper(window).Handle,
                new IntPtr(-1), bounds.X, bounds.Y, bounds.Width, bounds.Height, 0x0040);
            windows.Add(window);
        }

        var main = windows[0];
        var sound = appearance.Intro && appearance.Sound ? IntroView.PreloadSound().GetAwaiter().GetResult() : null;
        if (appearance.Intro)
        {
            for (var i = 0; i < windows.Count; i++)
            {
                var window = windows[i];
                var isMain = i == 0;
                window.IntroSkipRequested += () => windows.ForEach(w => w.SkipIntro());
                window.Loaded += (_, _) => window.ShowIntro(appearance.Owner, isMain ? sound : null);
            }
            // The timeline used to start on Loaded, while Windows was still switching desktops, so its
            // first moments played unseen. Wait until this desktop is the visible one and every window has
            // drawn, then start all screens together. Never wait more than 3 s.
            var since = DateTime.UtcNow;
            var gate = new DispatcherTimer(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(15) };
            gate.Tick += (_, _) =>
            {
                var onScreen = Native.InputDesktopName() == desktopName && windows.All(w => w.IntroDrawn);
                if (!onScreen && DateTime.UtcNow - since < TimeSpan.FromSeconds(3)) return;
                gate.Stop();
                // One more frame so the first animated frame isn't the one that pays for the switch.
                EventHandler? next = null;
                next = (_, _) =>
                {
                    CompositionTarget.Rendering -= next;
                    windows.ForEach(w => w.StartIntro());
                };
                CompositionTarget.Rendering += next;
            };
            gate.Start();
        }
        main.Loaded += (_, _) =>
        {
            if (EventWaitHandle.TryOpenExisting($@"Local\{desktopName}", out var ready))
                using (ready) ready.Set();
        };
        foreach (var window in windows) window.Show();

        // The tray app raises this while the phone is watching; show the same banner on the lock screen.
        var callTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(400) };
        callTimer.Tick += (_, _) =>
        {
            bool live = false, screen = false;
            if (EventWaitHandle.TryOpenExisting(CallService.ActiveEventName, out var call))
                using (call) live = call.WaitOne(0);
            if (live && EventWaitHandle.TryOpenExisting(CallService.ScreenEventName, out var shared))
                using (shared) screen = shared.WaitOne(0);
            windows.ForEach(w => w.ShowCallNotice(live, screen, appearance.Owner));
            var ringing = false;
            if (EventWaitHandle.TryOpenExisting(AlarmService.EventName, out var alarm))
                using (alarm) ringing = alarm.WaitOne(0);
            windows.ForEach(w => w.ShowAlarm(ringing, appearance.Owner));
        };
        callTimer.Start();

        // A message from the phone appears and disappears without restarting the lock screen.
        var noteTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        void ShowNote()
        {
            string? note = null;
            try { note = PhoneMessage.Read(store); } catch (Exception e) { Log.Error("Phone message unreadable", e); }
            windows.ForEach(w => w.ShowPhoneMessage(note, appearance.Owner));
        }
        noteTimer.Tick += (_, _) => ShowNote();
        noteTimer.Start();
        ShowNote();

        var focus = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
        focus.Tick += (_, _) =>
        {
            if (windows.Any(w => w.IsActive) || Native.InputDesktopName() != desktopName) return;
            Native.SetForegroundWindow(new WindowInteropHelper(main).Handle);
            main.Activate();
            main.FocusPassword();
        };
        focus.Start();

        // If the background app dies, nobody could unlock remotely: hand over to the Windows lock.
        _ = Task.Run(async () =>
        {
            try
            {
                using var parent = Process.GetProcessById(parentId);
                await parent.WaitForExitAsync();
            }
            catch (ArgumentException) { /* already gone */ }
            await Native.ReturnToDefaultAsync();
            Native.LockWorkStation();
            Environment.Exit(1);
        });
    }
}

public sealed record LockAppearance(
    string Message, string Color, string? Image, string Owner, bool Intro, bool Sound, int PairedPhones, bool Outro, bool Photo = false,
    string? OutroText = null)
{
    public const string DefaultMessage = SettingDefaults.Message;
    public const string DefaultColor = SettingDefaults.Background;
    public const string DefaultOwner = SettingDefaults.Owner;

    public static LockAppearance Load(IStore store) => new(
        store.GetSetting(SettingKeys.LockMessage) ?? DefaultMessage,
        // The old navy default is replaced by the new black.
        store.GetSetting(SettingKeys.BackgroundColor) is { } c && c != "#101A2B" ? c : DefaultColor,
        store.GetSetting(SettingKeys.BackgroundImage),
        store.GetSetting(SettingKeys.OwnerName) ?? DefaultOwner,
        store.GetSetting(SettingKeys.IntroEnabled) != "off",
        store.GetSetting(SettingKeys.IntroSound) != "off",
        store.ListDevices().Count,
        store.GetSetting(SettingKeys.OutroEnabled) != "off",
        Photos.Enabled(store),
        store.GetSetting(SettingKeys.OutroText));

    /// <summary>What the unlock overlay says.</summary>
    public string Welcome => OutroText ?? SettingDefaults.Welcome(Owner);
}
