using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using System.Windows.Shapes;
using RemoteLock.Core;
using Forms = System.Windows.Forms;

namespace RemoteLock.App;

/// <summary>
/// The indicator on the normal desktop while the phone is watching, listening or controlling. The full banner
/// shows for a few seconds whenever something changes, then shrinks to a small chip in the chosen corner.
/// Hovering the chip shows the full message again. It never takes focus and can't be turned off.
/// </summary>
public sealed class CallBannerWindow : Window
{
    private static readonly TimeSpan FullFor = TimeSpan.FromSeconds(3);
    private readonly CallBanner _banner;
    private readonly Border _chip;
    private readonly TextBlock _chipText;
    private readonly DispatcherTimer _shrink = new() { Interval = FullFor };
    private readonly IStore _store;
    private bool _intro = true;
    private bool _hover;

    public CallBannerWindow(IStore store, string owner, bool screen, bool controlling)
    {
        _store = store;
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        Topmost = true;
        ShowInTaskbar = false;
        ShowActivated = false;
        ResizeMode = ResizeMode.NoResize;
        SizeToContent = SizeToContent.WidthAndHeight;
        Title = "Live view";

        _banner = new CallBanner { Owner = owner };
        var dot = new Ellipse { Width = 8, Height = 8, Fill = (Brush)Application.Current.FindResource("Red"), VerticalAlignment = VerticalAlignment.Center };
        _chipText = new TextBlock { FontSize = 11, FontWeight = FontWeights.Bold, Margin = new Thickness(8, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        _chip = new CutBorder
        {
            Cut = 8, Padding = new Thickness(10, 6, 10, 6),
            Background = new SolidColorBrush(Color.FromArgb(0xE0, 0x08, 0x08, 0x0A)),
            BorderBrush = new SolidColorBrush(Color.FromArgb(0x99, 0xFF, 0x3B, 0x4E)), BorderThickness = new Thickness(1),
            Child = new StackPanel { Orientation = Orientation.Horizontal, Children = { dot, _chipText } },
        };
        if (SystemParameters.ClientAreaAnimation)
            dot.BeginAnimation(OpacityProperty, new DoubleAnimation(1, 0.25, TimeSpan.FromSeconds(0.6)) { AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever });

        // A near-transparent background so hovering anywhere on it counts.
        Content = new Border { Background = new SolidColorBrush(Color.FromArgb(1, 0, 0, 0)), Child = new Grid { Children = { _banner, _chip } } };
        MouseEnter += (_, _) => { _hover = true; Layout(); };
        MouseLeave += (_, _) => { _hover = false; Layout(); };
        _shrink.Tick += (_, _) => { _shrink.Stop(); _intro = false; Layout(); };
        SizeChanged += (_, _) => Place();
        SourceInitialized += (_, _) =>
        {
            // Never steal focus or show in Alt+Tab.
            var handle = new WindowInteropHelper(this).Handle;
            var style = GetWindowLong(handle, -20);
            SetWindowLong(handle, -20, style | 0x08000000 | 0x00000080);
        };
        Update(screen, controlling);
    }

    /// <summary>Shows the full banner again for a few seconds, then shrinks back.</summary>
    public void Update(bool screen, bool controlling)
    {
        _banner.Screen = screen;
        _banner.Controlling = controlling;
        var parts = new List<string> { controlling ? "CONTROLLED" : "LIVE", screen ? "SCREEN" : "CAMERA", "MIC" };
        Spaced.SetText(_chipText, string.Join(" · ", parts));
        _intro = true;
        _shrink.Stop();
        _shrink.Start();
        Layout();
    }

    private bool Full => _intro || _hover;

    private void Layout()
    {
        _banner.Visibility = Full ? Visibility.Visible : Visibility.Collapsed;
        _chip.Visibility = Full ? Visibility.Collapsed : Visibility.Visible;
        Place();
    }

    private void Place()
    {
        if (!IsLoaded && ActualWidth == 0) return;
        var area = Forms.Screen.PrimaryScreen!.WorkingArea;
        var dpi = VisualTreeHelper.GetDpi(this);
        double left = area.Left / dpi.DpiScaleX, top = area.Top / dpi.DpiScaleY;
        double width = area.Width / dpi.DpiScaleX, height = area.Height / dpi.DpiScaleY;
        const double margin = 14;
        if (_intro && !_hover)
        {
            Left = left + (width - ActualWidth) / 2;
            Top = top + 24;
            return;
        }
        var corner = SettingDefaults.Corner(_store);
        Left = corner.EndsWith("left") ? left + margin : left + width - ActualWidth - margin;
        Top = corner.StartsWith("top") ? top + margin : top + height - ActualHeight - margin;
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern int GetWindowLong(IntPtr hwnd, int index);
    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern int SetWindowLong(IntPtr hwnd, int index, int value);
}
