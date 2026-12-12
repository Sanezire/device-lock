using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using System.Windows.Threading;
using RemoteLock.Core;
using Forms = System.Windows.Forms;

namespace RemoteLock.App;

/// <summary>Shows messages from the phone at the top centre of the laptop's screen.</summary>
public sealed class ScreenMessages(Dispatcher ui, IStore store, Func<bool> callBannerShowing) : IScreenMessages
{
    private ScreenMessageWindow? _window;
    private System.Media.SoundPlayer? _chime;

    public void Show(string text, bool keep, bool sound, bool onLockScreen)
    {
        if (sound) _ = PlayChimeAsync();
        if (onLockScreen) return;
        ui.BeginInvoke(() =>
        {
            _window?.Close();
            var owner = LockAppearance.Load(store).Owner;
            var window = new ScreenMessageWindow(owner, text, keep, callBannerShowing());
            window.Closed += (_, _) =>
            {
                if (_window != window) return;
                _window = null;
                // Closed on the laptop with ✕: the phone sees it's gone.
                if (keep && store.GetSetting(SettingKeys.ScreenMessage) == text) store.SetSetting(SettingKeys.ScreenMessage, null);
            };
            _window = window;
            window.Show();
        });
    }

    public void Clear() => ui.BeginInvoke(() =>
    {
        var window = _window;
        _window = null;
        window?.Close();
    });

    private async Task PlayChimeAsync()
    {
        try
        {
            _chime ??= await IntroView.PreloadSound("message-chime.wav");
            _chime?.Play();
        }
        catch (Exception e) { Log.Error("Message chime failed", e); }
    }
}

public sealed class ScreenMessageWindow : Window
{
    private static readonly TimeSpan ShowFor = TimeSpan.FromSeconds(5);

    public ScreenMessageWindow(string owner, string text, bool keep, bool belowCallBanner)
    {
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        Topmost = true;
        ShowInTaskbar = false;
        ShowActivated = false;
        ResizeMode = ResizeMode.NoResize;
        SizeToContent = SizeToContent.WidthAndHeight;
        Title = $"Message from {owner}";
        SetResourceReference(ForegroundProperty, "Text");
        SetResourceReference(FontFamilyProperty, "Display");
        var red = (Brush)Application.Current.FindResource("Red");

        var label = new TextBlock { Foreground = red, FontSize = 12, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 0, 0) };
        Spaced.SetText(label, $"MESSAGE FROM {owner.ToUpperInvariant()}");
        var header = new DockPanel { LastChildFill = true };
        if (keep)
        {
            var close = new Button
            {
                Content = "✕", Width = 30, Height = 30, Padding = new Thickness(0), FontSize = 14, Margin = new Thickness(12, 0, 0, 0),
                Background = new SolidColorBrush(Color.FromArgb(0x1F, 0xFF, 0xFF, 0xFF)), BorderThickness = new Thickness(0),
                Foreground = new SolidColorBrush(Color.FromRgb(0xC7, 0xC7, 0xCE)), Cursor = System.Windows.Input.Cursors.Hand,
            };
            System.Windows.Automation.AutomationProperties.SetName(close, "Close message");
            close.Click += (_, _) => Close();
            DockPanel.SetDock(close, Dock.Right);
            header.Children.Add(close);
        }
        header.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Children = { Logo(), label } });

        var body = new StackPanel { Width = 440 };
        body.Children.Add(header);
        body.Children.Add(new TextBlock
        {
            Text = text, FontSize = 20, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 8, 0, keep ? 0 : 14), LineHeight = 26,
        });
        Rectangle? bar = null;
        if (!keep)
        {
            bar = new Rectangle { Fill = red, Height = 3, HorizontalAlignment = HorizontalAlignment.Left, Width = 480 };
            body.Children.Add(new Border { Background = new SolidColorBrush(Color.FromArgb(0x1F, 0xFF, 0xFF, 0xFF)), Margin = new Thickness(-20, 0, -20, 0), Child = bar });
        }
        Content = new CutBorder
        {
            Cut = 14, BorderThickness = 1, Padding = new Thickness(20, 14, 20, keep ? 16 : 0),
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
            if (bar is not null)
            {
                bar.BeginAnimation(WidthProperty, new DoubleAnimation(480, 0, ShowFor));
                var timer = new DispatcherTimer { Interval = ShowFor };
                timer.Tick += (_, _) => { timer.Stop(); Close(); };
                timer.Start();
            }
        };
        SourceInitialized += (_, _) =>
        {
            // Never steal focus from what the person is doing.
            var handle = new WindowInteropHelper(this).Handle;
            SetWindowLong(handle, -20, GetWindowLong(handle, -20) | 0x08000000 | 0x00000080);
        };
    }

    internal static FrameworkElement Logo() => new Viewbox
    {
        Width = 20, Height = 22, VerticalAlignment = VerticalAlignment.Center,
        Child = new Canvas
        {
            Width = 170, Height = 178,
            RenderTransform = new TranslateTransform(10, 6),
            Children =
            {
                new System.Windows.Shapes.Path { Data = Geometry.Parse("M75,4 L144,44 L144,122 L75,162 L6,122 L6,44 Z"), Stroke = (Brush)Application.Current.FindResource("Red"), StrokeThickness = 12 },
                new System.Windows.Shapes.Path { Data = Geometry.Parse("M48,42 H102 L96,54 H82 V112 H96 L102,124 H48 L54,112 H68 V54 H54 Z"), Fill = new SolidColorBrush(Color.FromRgb(0xF5, 0xF5, 0xF7)) },
            },
        },
    };

    [System.Runtime.InteropServices.DllImport("user32.dll")] internal static extern int GetWindowLong(IntPtr hwnd, int index);
    [System.Runtime.InteropServices.DllImport("user32.dll")] internal static extern int SetWindowLong(IntPtr hwnd, int index, int value);
}
