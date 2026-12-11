using System.Diagnostics;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using RemoteLock.Core;
using Forms = System.Windows.Forms;

namespace RemoteLock.App;

/// <summary>The child process that lives on the private desktop.</summary>
public static class LockScreen
{
    public static void Run(Application app, string desktopName, int parentId, int testSeconds)
    {
        var store = AppData.OpenStore();
        var passwords = new PasswordService(store);
        var appearance = LockAppearance.Load(store);
        var finished = false;

        async void Finish(int code)
        {
            if (finished) return;
            finished = true;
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
        var backdrop = appearance.Intro ? IntroBackdrop.Take() : null;
        var sound = appearance.Intro && appearance.Sound ? IntroView.PreloadSound().GetAwaiter().GetResult() : null;
        if (appearance.Intro)
        {
            for (var i = 0; i < windows.Count; i++)
            {
                var window = windows[i];
                var isMain = i == 0;
                window.IntroSkipRequested += () => windows.ForEach(w => w.SkipIntro());
                window.Loaded += (_, _) => window.ShowIntro(appearance.Owner, isMain ? backdrop : null, isMain ? sound : null);
            }
        }
        main.Loaded += (_, _) =>
        {
            if (EventWaitHandle.TryOpenExisting($@"Local\{desktopName}", out var ready))
                using (ready) ready.Set();
        };
        foreach (var window in windows) window.Show();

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
    string Message, string Color, string? Image, string Owner, bool Intro, bool Sound, int PairedPhones)
{
    public const string DefaultMessage = "This laptop is locked.";
    public const string DefaultColor = "#060607";
    public const string DefaultOwner = "Iraac";

    public static LockAppearance Load(IStore store) => new(
        store.GetSetting(SettingKeys.LockMessage) ?? DefaultMessage,
        // The old navy default is replaced by the new black.
        store.GetSetting(SettingKeys.BackgroundColor) is { } c && c != "#101A2B" ? c : DefaultColor,
        store.GetSetting(SettingKeys.BackgroundImage),
        store.GetSetting(SettingKeys.OwnerName) ?? DefaultOwner,
        store.GetSetting(SettingKeys.IntroEnabled) != "off",
        store.GetSetting(SettingKeys.IntroSound) != "off",
        store.ListDevices().Count);
}

/// <summary>A tiny, already unreadable snapshot of the desktop for the intro's blurred background.</summary>
public static class IntroBackdrop
{
    private static string FilePath => Path.Combine(AppData.Folder, "intro-backdrop.png");

    /// <summary>Runs in the tray app just before the desktop switch.</summary>
    public static void Capture()
    {
        try
        {
            var bounds = Forms.Screen.PrimaryScreen!.Bounds;
            using var full = new System.Drawing.Bitmap(bounds.Width, bounds.Height);
            using (var g = System.Drawing.Graphics.FromImage(full))
                g.CopyFromScreen(bounds.Location, System.Drawing.Point.Empty, bounds.Size);
            // Shrink to 160 px wide so nothing on screen is legible, even before blurring.
            var height = Math.Max(1, bounds.Height * 160 / Math.Max(1, bounds.Width));
            using var small = new System.Drawing.Bitmap(full, new System.Drawing.Size(160, height));
            Directory.CreateDirectory(AppData.Folder);
            small.Save(FilePath, System.Drawing.Imaging.ImageFormat.Png);
        }
        catch (Exception e) { Log.Error("Desktop snapshot failed", e); }
    }

    /// <summary>Runs in the lock screen; the file is deleted once read.</summary>
    public static BitmapSource? Take()
    {
        try
        {
            if (!File.Exists(FilePath)) return null;
            var image = new BitmapImage();
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.UriSource = new Uri(FilePath);
            image.EndInit();
            image.Freeze();
            File.Delete(FilePath);
            return image;
        }
        catch (Exception e) { Log.Error("Desktop snapshot unreadable", e); return null; }
    }
}
