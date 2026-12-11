using System.Diagnostics;
using System.Windows;
using System.Windows.Interop;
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

public sealed record LockAppearance(string Message, string Color, string? Image)
{
    public const string DefaultMessage = "This laptop is locked.";
    public const string DefaultColor = "#101A2B";

    public static LockAppearance Load(IStore store) => new(
        store.GetSetting(SettingKeys.LockMessage) ?? DefaultMessage,
        store.GetSetting(SettingKeys.BackgroundColor) ?? DefaultColor,
        store.GetSetting(SettingKeys.BackgroundImage));
}
