using System.Windows;
using RemoteLock.Core;

namespace RemoteLock.App;

public partial class App : Application
{
    private Mutex? _single;
    private TrayHost? _tray;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        ShutdownMode = ShutdownMode.OnExplicitShutdown;
        var args = e.Args;
        try
        {
            switch (args.FirstOrDefault())
            {
                case "--lock-screen" when args.Length >= 4:
                    LockScreen.Run(this, args[1], int.Parse(args[2]), int.Parse(args[3]));
                    break;
                case "--screenshots" when args.Length >= 2:
                    Diagnostics.Screenshots(args[1]);
                    Shutdown();
                    break;
                case "--self-test" when args.Length >= 2:
                    _ = Diagnostics.SelfTestAsync(this, args[1]);
                    break;
                case "--reset-password":
                    ResetPassword();
                    Shutdown();
                    break;
                default:
                    StartTray(background: args.Contains("--background"));
                    break;
            }
        }
        catch (Exception error)
        {
            Log.Error("Startup failed", error);
            if (args.FirstOrDefault() != "--lock-screen")
                MessageBox.Show($"{AppInfo.Name} could not start.\n\n{error.Message}", AppInfo.Name);
            Shutdown(1);
        }
    }

    private void StartTray(bool background)
    {
        _single = new Mutex(true, @"Local\RemoteLock-app", out var first);
        var show = new EventWaitHandle(false, EventResetMode.AutoReset, @"Local\RemoteLock-show");
        if (!first)
        {
            show.Set(); // ask the running copy to open its window
            Shutdown();
            return;
        }
        DispatcherUnhandledException += (_, args) =>
        {
            // A UI glitch must not take the background server and lock state down with it.
            Log.Error("Unhandled UI error", args.Exception);
            args.Handled = true;
        };
        _tray = new TrayHost(this);
        ThreadPool.RegisterWaitForSingleObject(show, (_, _) => Dispatcher.BeginInvoke(_tray.OpenSettings), null, -1, false);
        _tray.Start(openSettings: !background);
    }

    private static void ResetPassword()
    {
        var answer = MessageBox.Show(
            "Remove the lock screen password and all paired phones?", AppInfo.Name, MessageBoxButton.YesNo, MessageBoxImage.Warning);
        if (answer != MessageBoxResult.Yes) return;
        var store = AppData.OpenStore();
        new PasswordService(store).Clear();
        foreach (var device in store.ListDevices()) store.RemoveDevice(device.Id);
        MessageBox.Show($"Done. Restart {AppInfo.Name} and set a new password.", AppInfo.Name);
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _tray?.Dispose();
        _single?.Dispose();
        base.OnExit(e);
    }
}
