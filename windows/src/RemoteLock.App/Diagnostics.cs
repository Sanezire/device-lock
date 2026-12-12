using System.Diagnostics;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using RemoteLock.Core;

namespace RemoteLock.App;

/// <summary>Developer checks used by CI: <c>--screenshots dir</c> and <c>--self-test report.txt</c>.</summary>
internal static class Diagnostics
{
    public static void Screenshots(string folder)
    {
        Directory.CreateDirectory(folder);
        var store = new MemoryStore();
        var passwords = new PasswordService(store, 1000);
        passwords.SetPassword("example-password");
        store.AddDevice(new PairedDevice("1", "Pixel", "-", DateTimeOffset.Now, DateTimeOffset.Now));

        var appearance = LockAppearance.Load(store);
        Capture(new LockWindow(appearance, passwords), Path.Combine(folder, "lock-screen.png"), 1280, 720);
        var intro = new LockWindow(appearance, passwords);
        intro.ShowIntro(appearance.Owner, sound: null, animate: false);
        Capture(intro, Path.Combine(folder, "intro.png"), 1280, 720);
        Capture(new SettingsWindow(store, passwords), Path.Combine(folder, "settings.png"), 1000, 680);
        var outro = new OutroWindow(appearance, "UNLOCKED FROM INFINIX X6873");
        outro.ShowStill();
        Capture(outro, Path.Combine(folder, "unlock.png"), 1280, 720);

        var server = Task.Run(() => Server.RemoteLockServer.StartAsync(new Server.ServerOptions
        {
            Store = store, Locks = new SimulatedLockController(), Port = 0, Advertise = false,
        })).GetAwaiter().GetResult();
        Capture(new PairWindow(server, glass: false), Path.Combine(folder, "pairing.png"), 440, 660);
        Task.Run(async () => await server.DisposeAsync()).Wait(TimeSpan.FromSeconds(5));
    }

    private static void Capture(Window window, string path, int width, int height)
    {
        // Render the content tree directly so no visible desktop is required.
        var content = (FrameworkElement)window.Content;
        window.Content = null;
        var host = new System.Windows.Controls.Border
        {
            Child = content, Background = window.Background, Resources = window.Resources,
        };
        System.Windows.Documents.TextElement.SetForeground(host, window.Foreground);
        System.Windows.Documents.TextElement.SetFontFamily(host, window.FontFamily);
        System.Windows.Documents.TextElement.SetFontSize(host, window.FontSize);
        host.Measure(new Size(width, height));
        host.Arrange(new Rect(0, 0, width, height));
        host.UpdateLayout();
        var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(host);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var file = File.Create(path);
        encoder.Save(file);
    }

    /// <summary>Exercises the real desktop switch: lock, remote unlock, and a crashed lock screen.</summary>
    public static async Task SelfTestAsync(Application app, string report)
    {
        var lines = new List<string>();
        var failed = false;
        void Check(bool ok, string what)
        {
            lines.Add($"{(ok ? "ok  " : "FAIL")} {what}");
            failed |= !ok;
        }

        var folder = Path.Combine(Path.GetTempPath(), $"remotelock-selftest-{Guid.NewGuid():N}");
        Environment.SetEnvironmentVariable("REMOTELOCK_DATA", folder); // inherited by the lock screen process
        Environment.SetEnvironmentVariable("REMOTELOCK_ANIMATE", "1");
        var fellBack = false;
        try
        {
            var passwords = new PasswordService(AppData.OpenStore());
            passwords.SetPassword("self-test-password");

            if (Native.InputDesktopName() != Native.DefaultDesktop || !Native.SwitchToDefault())
            {
                lines.Add("SKIPPED no interactive desktop in this session");
            }
            else
            {
                using var locks = new DesktopLockController(passwords, app.Dispatcher, () => fellBack = true);

                var locked = await locks.LockAsync(30);
                Check(locked.Ok, $"lock {locked.Error}");
                Check(Native.InputDesktopName() != Native.DefaultDesktop, "input moved to the private desktop");
                await Task.Delay(1500);
                Check(locks.Status.Locked, "stays locked");
                // Something moving input to the normal desktop (Task Manager from Ctrl+Alt+Del) is undone.
                Native.SwitchToDefault();
                for (var i = 0; i < 20 && Native.InputDesktopName() == Native.DefaultDesktop; i++) await Task.Delay(100);
                Check(Native.InputDesktopName() != Native.DefaultDesktop && locks.Status.Locked, "switching away is undone");
                Check((await locks.UnlockAsync("UNLOCKED BY SELF TEST")).Ok, "unlock");
                Check(locks.OutroShowing, "unlock animation shown");
                Check(Native.InputDesktopName() == Native.DefaultDesktop, "back on the normal desktop");
                Check(!fellBack, "no fallback after a normal unlock");

                // Let one intro play out and report its measured frame rate.
                Check((await locks.LockAsync(30)).Ok, "lock for the intro");
                await Task.Delay(6000);
                Check((await locks.UnlockAsync()).Ok, "unlock after the intro");
                var log = Path.Combine(folder, "remotelock.log");
                var line = File.Exists(log) ? File.ReadLines(log).LastOrDefault(l => l.Contains("Intro:")) : null;
                lines.Add($"info {line?.Substring(line.IndexOf("Intro:")) ?? "intro did not report a frame rate"}");
                Check(line is not null, "intro started and finished on the lock desktop");

                Check((await locks.LockAsync(30)).Ok, "lock again");
                if (locks.LockScreenProcessId is { } id) Process.GetProcessById(id).Kill();
                for (var i = 0; i < 50 && locks.Status.Locked; i++) await Task.Delay(100);
                Check(!locks.Status.Locked && Native.InputDesktopName() == Native.DefaultDesktop, "crashed lock screen recovers");
                Check(fellBack, "crash falls back to the Windows lock");
            }
        }
        catch (Exception e) { Check(false, e.ToString()); }
        finally
        {
            Native.SwitchToDefault();
            File.WriteAllLines(report, lines);
            app.Shutdown(failed ? 1 : 0);
        }
    }
}
