using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using RemoteLock.Core;
using Forms = System.Windows.Forms;

namespace RemoteLock.App;

/// <summary>
/// Sleep, restart and shut down from the phone. Restart and shut down give whoever is at the laptop a
/// 15-second countdown to save their work; sleep gives 3 seconds. While locked nobody can save anything, so
/// the countdown is skipped down to a couple of seconds.
/// </summary>
public sealed class PowerControl(Dispatcher ui, Func<LockStatus> status, Func<string> owner) : IPowerControl
{
    private int _pending;

    public string? Request(string action, string requestedBy)
    {
        if (!PowerActions.All.Contains(action)) return "Unknown power command.";
        if (Interlocked.Exchange(ref _pending, 1) == 1) return "The laptop is already about to sleep, restart or shut down.";
        var now = status();
        var locked = now.Locked || now.WindowsLocked;
        var seconds = action == "sleep" ? 3 : locked ? 2 : 15;
        Log.Info($"Power: {action} requested by {requestedBy}");
        ui.BeginInvoke(() =>
        {
            if (locked) _ = RunAfterAsync(action, seconds);
            else new PowerCountdownWindow(owner(), action, seconds, () => Run(action)).Show();
        });
        return null;
    }

    private async Task RunAfterAsync(string action, int seconds)
    {
        await Task.Delay(TimeSpan.FromSeconds(seconds));
        Run(action);
    }

    private void Run(string action)
    {
        try
        {
            switch (action)
            {
                case "sleep":
                    // Wake events stay enabled, so a wake-on-LAN packet can wake it.
                    if (!SetSuspendState(false, false, false)) Log.Error($"Sleep failed ({Marshal.GetLastWin32Error()})");
                    break;
                case "restart":
                    Shutdown("/r /f /t 0");
                    break;
                case "shutdown":
                    Shutdown("/s /f /t 0");
                    break;
            }
        }
        catch (Exception e) { Log.Error($"Power {action} failed", e); }
        finally { Interlocked.Exchange(ref _pending, 0); }
    }

    private static void Shutdown(string arguments)
    {
        using var process = Process.Start(new ProcessStartInfo(System.IO.Path.Combine(Environment.SystemDirectory, "shutdown.exe"), arguments)
        {
            CreateNoWindow = true, UseShellExecute = false,
        });
    }

    [DllImport("powrprof.dll", SetLastError = true)]
    private static extern bool SetSuspendState(bool hibernate, bool forceCritical, bool disableWakeEvent);
}

/// <summary>The countdown over the screen before the laptop restarts, shuts down or sleeps.</summary>
public sealed class PowerCountdownWindow : Window
{
    private readonly DispatcherTimer _tick = new() { Interval = TimeSpan.FromMilliseconds(100) };

    public PowerCountdownWindow(string owner, string action, int seconds, Action run)
    {
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = new SolidColorBrush(Color.FromArgb(0x73, 0, 0, 0));
        Topmost = true;
        ShowInTaskbar = false;
        ShowActivated = false;
        ResizeMode = ResizeMode.NoResize;
        Title = AppInfo.Name;
        var red = (Brush)Application.Current.FindResource("Red");

        var headline = action switch
        {
            "sleep" => $"{owner} is putting this laptop to sleep",
            "restart" => $"{owner} is restarting this laptop",
            _ => $"{owner} is shutting down this laptop",
        };
        var label = new TextBlock { Foreground = red, FontSize = 12, FontWeight = FontWeights.SemiBold };
        Spaced.SetText(label, AppInfo.Name.ToUpperInvariant());
        var count = new TextBlock { FontSize = 56, FontWeight = FontWeights.Bold, Foreground = new SolidColorBrush(Color.FromRgb(0xFF, 0x3B, 0x4E)), Text = seconds.ToString() };
        var bar = new Rectangle { Fill = red, Height = 4, HorizontalAlignment = HorizontalAlignment.Left, Width = 360 };
        var panel = new CutBorder
        {
            Cut = 14, Padding = new Thickness(30, 22, 30, 22), BorderThickness = 1,
            Background = new SolidColorBrush(Color.FromArgb(0xF0, 0x08, 0x08, 0x0A)),
            BorderBrush = new SolidColorBrush(Color.FromArgb(0xB3, 0xFF, 0x3B, 0x4E)),
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
            Child = new StackPanel
            {
                Width = 360,
                Children =
                {
                    label,
                    new TextBlock { Text = headline, FontSize = 24, FontWeight = FontWeights.Bold, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 0) },
                    new StackPanel
                    {
                        Orientation = Orientation.Horizontal, Margin = new Thickness(0, 12, 0, 0),
                        Children =
                        {
                            count,
                            new TextBlock
                            {
                                Text = action == "sleep" ? "seconds." : "seconds. Save your work now.",
                                FontFamily = (FontFamily)Application.Current.FindResource("Body"), FontSize = 15,
                                Foreground = new SolidColorBrush(Color.FromRgb(0xC7, 0xC7, 0xCE)),
                                VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(10, 0, 0, 10),
                            },
                        },
                    },
                    new Border { Background = new SolidColorBrush(Color.FromArgb(0x1F, 0xFF, 0xFF, 0xFF)), Margin = new Thickness(0, 16, 0, 0), Child = bar },
                },
            },
        };
        Content = new Grid { Children = { panel } };
        SetResourceReference(ForegroundProperty, "Text");
        SetResourceReference(FontFamilyProperty, "Display");

        Loaded += (_, _) =>
        {
            var bounds = Forms.Screen.PrimaryScreen!.Bounds;
            var dpi = VisualTreeHelper.GetDpi(this);
            Left = bounds.Left / dpi.DpiScaleX;
            Top = bounds.Top / dpi.DpiScaleY;
            Width = bounds.Width / dpi.DpiScaleX;
            Height = bounds.Height / dpi.DpiScaleY;
        };
        var ends = DateTime.UtcNow.AddSeconds(seconds);
        _tick.Tick += (_, _) =>
        {
            var left = ends - DateTime.UtcNow;
            count.Text = Math.Max(0, Math.Ceiling(left.TotalSeconds)).ToString("0");
            bar.Width = 360 * Math.Clamp(left.TotalSeconds / seconds, 0, 1);
            if (left > TimeSpan.Zero) return;
            _tick.Stop();
            Close();
            run();
        };
        _tick.Start();
    }
}
