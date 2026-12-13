using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using RemoteLock.Core;
using Forms = System.Windows.Forms;

namespace RemoteLock.App;

/// <summary>Battery, network, time since start and free space on the system drive.</summary>
public sealed class LaptopInfo : ILaptopInfo
{
    private (DateTime At, string? Name) _network;

    public LaptopStats Read()
    {
        var power = Forms.SystemInformation.PowerStatus;
        var hasBattery = !power.BatteryChargeStatus.HasFlag(Forms.BatteryChargeStatus.NoSystemBattery) &&
                         power.BatteryChargeStatus != Forms.BatteryChargeStatus.Unknown && power.BatteryLifePercent <= 1f;
        int? battery = hasBattery ? (int)Math.Round(power.BatteryLifePercent * 100) : null;
        var charging = power.PowerLineStatus == Forms.PowerLineStatus.Online;
        long? free = null, total = null;
        try
        {
            var drive = new System.IO.DriveInfo(System.IO.Path.GetPathRoot(Environment.SystemDirectory)!);
            free = drive.AvailableFreeSpace;
            total = drive.TotalSize;
        }
        catch (Exception e) when (e is System.IO.IOException or UnauthorizedAccessException) { }
        return new LaptopStats(battery, charging, Network(), Environment.TickCount64 / 1000, free, total);
    }

    /// <summary>The Wi-Fi name, or "Ethernet". Asked of Windows at most once a minute.</summary>
    private string? Network()
    {
        if (DateTime.UtcNow - _network.At < TimeSpan.FromMinutes(1)) return _network.Name;
        string? name = null;
        try
        {
            var up = NetworkInterface.GetAllNetworkInterfaces()
                .Where(n => n.OperationalStatus == OperationalStatus.Up && n.GetIPProperties().GatewayAddresses.Count > 0 &&
                            n.NetworkInterfaceType is not (NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel) &&
                            !n.Description.Contains("Tailscale", StringComparison.OrdinalIgnoreCase))
                .ToList();
            if (up.Any(n => n.NetworkInterfaceType == NetworkInterfaceType.Wireless80211)) name = WifiName() ?? "Wi-Fi";
            else if (up.Count > 0) name = "Ethernet";
        }
        catch (NetworkInformationException) { }
        _network = (DateTime.UtcNow, name);
        return name;
    }

    private static string? WifiName()
    {
        try
        {
            using var netsh = Process.Start(new ProcessStartInfo("netsh", "wlan show interfaces")
            {
                RedirectStandardOutput = true, UseShellExecute = false, CreateNoWindow = true,
            });
            if (netsh is null) return null;
            var output = netsh.StandardOutput.ReadToEnd();
            netsh.WaitForExit(3000);
            foreach (var line in output.Split('\n'))
            {
                var parts = line.Split(':', 2);
                if (parts.Length == 2 && parts[0].Trim() == "SSID") return parts[1].Trim() is { Length: > 0 } ssid ? ssid : null;
            }
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException) { }
        return null;
    }
}

/// <summary>One picture of every screen, joined. The laptop says so in a corner for a few seconds.</summary>
public sealed class Screenshots(Dispatcher ui, IStore store) : IScreenshots
{
    private const uint DesktopReadAll = 0x02000000;
    [DllImport("user32.dll", SetLastError = true)] private static extern IntPtr OpenInputDesktop(int flags, bool inherit, uint access);
    [DllImport("user32.dll", SetLastError = true)] private static extern bool SetThreadDesktop(IntPtr desktop);
    [DllImport("user32.dll")] private static extern bool CloseDesktop(IntPtr desktop);

    public Task<RemoteLock.Core.Screenshot?> CaptureAsync()
    {
        var done = new TaskCompletionSource<RemoteLock.Core.Screenshot?>();
        // A thread of its own that can attach to whichever desktop is showing, the lock screen's included.
        var thread = new Thread(() =>
        {
            var desktop = OpenInputDesktop(0, false, DesktopReadAll);
            try
            {
                if (desktop != IntPtr.Zero) SetThreadDesktop(desktop);
                done.TrySetResult(Capture());
            }
            catch (Exception e)
            {
                Log.Error("Screenshot failed", e);
                done.TrySetResult(null);
            }
            finally { if (desktop != IntPtr.Zero) CloseDesktop(desktop); }
        }) { IsBackground = true, Name = "Screenshot" };
        thread.Start();
        // Shown straight after, so the notice isn't in the picture itself.
        done.Task.ContinueWith(_ => ui.BeginInvoke(() => new ScreenshotNotice(LockAppearance.Load(store).Owner, SettingDefaults.Corner(store)).Show()),
            TaskScheduler.Default);
        return done.Task;
    }

    private static RemoteLock.Core.Screenshot Capture()
    {
        var bounds = Forms.SystemInformation.VirtualScreen;
        using var full = new Bitmap(bounds.Width, bounds.Height, System.Drawing.Imaging.PixelFormat.Format24bppRgb);
        using (var g = Graphics.FromImage(full))
            g.CopyFromScreen(bounds.Location, System.Drawing.Point.Empty, bounds.Size, CopyPixelOperation.SourceCopy);
        // Very wide setups are scaled down so the picture stays a reasonable size for the phone.
        var scale = Math.Min(1.0, 3840.0 / bounds.Width);
        using var picture = scale < 1 ? new Bitmap(full, (int)(bounds.Width * scale), (int)(bounds.Height * scale)) : (Bitmap)full.Clone();
        var jpeg = ImageCodecInfo.GetImageEncoders().First(c => c.FormatID == ImageFormat.Jpeg.Guid);
        using var quality = new EncoderParameters(1);
        quality.Param[0] = new EncoderParameter(System.Drawing.Imaging.Encoder.Quality, 85L);
        using var output = new System.IO.MemoryStream();
        picture.Save(output, jpeg, quality);
        return new RemoteLock.Core.Screenshot(output.ToArray(), picture.Width, picture.Height);
    }
}

/// <summary>"SCREENSHOT TAKEN BY IRAAC" in the live view indicator's corner, for 3 seconds.</summary>
public sealed class ScreenshotNotice : Window
{
    public ScreenshotNotice(string owner, string corner)
    {
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = System.Windows.Media.Brushes.Transparent;
        Topmost = true;
        ShowInTaskbar = false;
        ShowActivated = false;
        ResizeMode = ResizeMode.NoResize;
        SizeToContent = SizeToContent.WidthAndHeight;
        SetResourceReference(FontFamilyProperty, "Display");
        var red = (System.Windows.Media.Brush)Application.Current.FindResource("Red");
        var text = new System.Windows.Controls.TextBlock
        {
            FontSize = 12, FontWeight = FontWeights.SemiBold, Foreground = System.Windows.Media.Brushes.White,
            VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 0, 0),
        };
        Spaced.SetText(text, $"SCREENSHOT TAKEN BY {owner.ToUpperInvariant()}");
        var row = new System.Windows.Controls.StackPanel { Orientation = System.Windows.Controls.Orientation.Horizontal };
        row.Children.Add(new System.Windows.Shapes.Ellipse { Width = 9, Height = 9, Fill = red, VerticalAlignment = VerticalAlignment.Center });
        row.Children.Add(text);
        Content = new CutBorder
        {
            Cut = 8, BorderThickness = 1, Padding = new Thickness(14, 9, 16, 10),
            Background = new SolidColorBrush(System.Windows.Media.Color.FromArgb(0xF0, 0x08, 0x08, 0x0A)),
            BorderBrush = new SolidColorBrush(System.Windows.Media.Color.FromArgb(0x99, 0xFF, 0x3B, 0x4E)),
            Child = row,
        };
        Loaded += (_, _) =>
        {
            var area = Forms.Screen.PrimaryScreen!.WorkingArea;
            var dpi = VisualTreeHelper.GetDpi(this);
            double left = area.Left / dpi.DpiScaleX, top = area.Top / dpi.DpiScaleY;
            double right = left + area.Width / dpi.DpiScaleX - ActualWidth, bottom = top + area.Height / dpi.DpiScaleY - ActualHeight;
            Left = corner.EndsWith("left") ? left + 16 : right - 16;
            Top = corner.StartsWith("bottom") ? bottom - 16 : top + 16;
            var close = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
            close.Tick += (_, _) => { close.Stop(); Close(); };
            close.Start();
        };
        SourceInitialized += (_, _) =>
        {
            var handle = new WindowInteropHelper(this).Handle;
            ScreenMessageWindow.SetWindowLong(handle, -20, ScreenMessageWindow.GetWindowLong(handle, -20) | 0x08000000 | 0x00000080 | 0x00000020);
        };
    }
}
