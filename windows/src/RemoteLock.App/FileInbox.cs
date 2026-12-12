using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using RemoteLock.Core;
using Forms = System.Windows.Forms;

namespace RemoteLock.App;

/// <summary>Files from the phone go to Downloads; a banner says so once the laptop is unlocked.</summary>
public sealed class FileInbox(Dispatcher ui, IStore store, Func<bool> locked, Func<bool> callBannerShowing) : IFileInbox
{
    private readonly List<(string Path, long Bytes)> _batch = [];
    private FileBannerWindow? _window;
    private System.Media.SoundPlayer? _chime;

    public string Folder { get; } = DownloadsFolder();

    public void Received(string path, long bytes, string from) => ui.BeginInvoke(() =>
    {
        _batch.Add((path, bytes));
        if (!locked()) Show();
    });

    /// <summary>Files that came in while locked are announced after unlocking.</summary>
    public void Unlocked() => ui.BeginInvoke(() => { if (_batch.Count > 0 && _window is null) Show(); });

    private void Show()
    {
        var first = _window is null;
        var old = _window;
        var window = new FileBannerWindow(LockAppearance.Load(store).Owner, [.. _batch], callBannerShowing());
        window.Closed += (_, _) =>
        {
            if (_window != window) return; // replaced by a newer banner
            _window = null;
            _batch.Clear();
        };
        _window = window;
        old?.Close();
        window.Show();
        if (first) _ = PlayChimeAsync();
    }

    private async Task PlayChimeAsync()
    {
        try
        {
            _chime ??= await IntroView.PreloadSound("message-chime.wav");
            _chime?.Play();
        }
        catch (Exception e) { Log.Error("File chime failed", e); }
    }

    internal static string DownloadsFolder()
    {
        try
        {
            if (SHGetKnownFolderPath(new Guid("374DE290-123F-4565-9164-39C4925E467B"), 0, IntPtr.Zero, out var pointer) == 0)
            {
                try { if (Marshal.PtrToStringUni(pointer) is { Length: > 0 } path) return path; }
                finally { Marshal.FreeCoTaskMem(pointer); }
            }
        }
        catch (Exception e) { Log.Error("Couldn't find the Downloads folder", e); }
        return System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
    }

    [DllImport("shell32.dll")]
    private static extern int SHGetKnownFolderPath([MarshalAs(UnmanagedType.LPStruct)] Guid id, uint flags, IntPtr token, out IntPtr path);
}

public sealed class FileBannerWindow : Window
{
    public FileBannerWindow(string owner, IReadOnlyList<(string Path, long Bytes)> files, bool belowCallBanner)
    {
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        Topmost = true;
        ShowInTaskbar = false;
        ShowActivated = false;
        ResizeMode = ResizeMode.NoResize;
        SizeToContent = SizeToContent.WidthAndHeight;
        Title = $"Files from {owner}";
        SetResourceReference(ForegroundProperty, "Text");
        SetResourceReference(FontFamilyProperty, "Display");
        var red = (Brush)Application.Current.FindResource("Red");
        var soft = new SolidColorBrush(Color.FromRgb(0xC7, 0xC7, 0xCE));
        var muted = new SolidColorBrush(Color.FromRgb(0x9A, 0x9A, 0xA3));

        var label = new TextBlock { Foreground = red, FontSize = 12, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 0, 0) };
        Spaced.SetText(label, files.Count == 1 ? $"FILE FROM {owner.ToUpperInvariant()}" : $"{files.Count} FILES FROM {owner.ToUpperInvariant()}");
        var close = new Button
        {
            Content = "✕", Width = 30, Height = 30, Padding = new Thickness(0), FontSize = 14, Margin = new Thickness(12, 0, 0, 0),
            Background = new SolidColorBrush(Color.FromArgb(0x1F, 0xFF, 0xFF, 0xFF)), BorderThickness = new Thickness(0),
            Foreground = soft, Cursor = System.Windows.Input.Cursors.Hand,
        };
        System.Windows.Automation.AutomationProperties.SetName(close, "Close");
        close.Click += (_, _) => Close();
        DockPanel.SetDock(close, Dock.Right);
        var header = new DockPanel { LastChildFill = true };
        header.Children.Add(close);
        header.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Children = { ScreenMessageWindow.Logo(), label } });

        var latest = files[^1].Path;
        var name = System.IO.Path.GetFileName(latest);
        var body = new StackPanel { Width = 440 };
        body.Children.Add(header);
        body.Children.Add(new TextBlock
        {
            Text = files.Count == 1 ? name : $"{name} and {files.Count - 1} more", FontSize = 18, FontWeight = FontWeights.SemiBold,
            TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 8, 0, 2),
        });
        body.Children.Add(new TextBlock
        {
            Text = $"Saved in {System.IO.Path.GetFileName(System.IO.Path.GetDirectoryName(latest))} · {Size(files.Sum(f => f.Bytes))}",
            FontSize = 12, Foreground = muted, FontFamily = new FontFamily("Segoe UI"), Margin = new Thickness(0, 0, 0, 12),
        });
        var show = new Button
        {
            Content = "SHOW IN FOLDER", Height = 32, Padding = new Thickness(14, 0, 14, 0), HorizontalAlignment = HorizontalAlignment.Left,
            Background = red, Foreground = Brushes.White, BorderThickness = new Thickness(0), FontWeight = FontWeights.Bold, FontSize = 12,
            Cursor = System.Windows.Input.Cursors.Hand,
        };
        show.Click += (_, _) =>
        {
            try
            {
                var target = System.IO.File.Exists(latest) ? $"/select,\"{latest}\"" : $"\"{System.IO.Path.GetDirectoryName(latest)}\"";
                Process.Start(new ProcessStartInfo("explorer.exe", target) { UseShellExecute = true });
            }
            catch (Exception e) { Log.Error("Couldn't open the folder", e); }
            Close();
        };
        body.Children.Add(show);

        Content = new CutBorder
        {
            Cut = 14, BorderThickness = 1, Padding = new Thickness(20, 14, 20, 16),
            Background = new SolidColorBrush(Color.FromArgb(0xF0, 0x08, 0x08, 0x0A)),
            BorderBrush = new SolidColorBrush(Color.FromArgb(0x99, 0xFF, 0x3B, 0x4E)),
            Child = body,
        };

        Loaded += (_, _) =>
        {
            var area = Forms.Screen.PrimaryScreen!.WorkingArea;
            var dpi = VisualTreeHelper.GetDpi(this);
            Left = area.Left / dpi.DpiScaleX + (area.Width / dpi.DpiScaleX - ActualWidth) / 2;
            Top = area.Top / dpi.DpiScaleY + (belowCallBanner ? 112 : 24);
        };
        SourceInitialized += (_, _) =>
        {
            var handle = new WindowInteropHelper(this).Handle;
            ScreenMessageWindow.SetWindowLong(handle, -20, ScreenMessageWindow.GetWindowLong(handle, -20) | 0x08000000 | 0x00000080);
        };
    }

    private static string Size(long bytes) => bytes switch
    {
        < 1024 => $"{bytes} B",
        < 1024 * 1024 => $"{bytes / 1024.0:0} KB",
        < 1024L * 1024 * 1024 => $"{bytes / 1024.0 / 1024:0.0} MB",
        _ => $"{bytes / 1024.0 / 1024 / 1024:0.00} GB",
    };
}
