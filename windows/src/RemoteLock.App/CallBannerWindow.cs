using System.Windows;
using System.Windows.Media;
using Forms = System.Windows.Forms;

namespace RemoteLock.App;

/// <summary>The call banner on the normal desktop: always on top, never takes focus.</summary>
public sealed class CallBannerWindow : Window
{
    public CallBannerWindow(string owner, bool screen)
    {
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        Topmost = true;
        ShowInTaskbar = false;
        ShowActivated = false;
        ResizeMode = ResizeMode.NoResize;
        SizeToContent = SizeToContent.WidthAndHeight;
        Title = "Live view";
        Content = new CallBanner { Owner = owner, Screen = screen };
        Loaded += (_, _) =>
        {
            var area = Forms.Screen.PrimaryScreen!.WorkingArea;
            var dpi = VisualTreeHelper.GetDpi(this);
            Left = area.Left / dpi.DpiScaleX + (area.Width / dpi.DpiScaleX - ActualWidth) / 2;
            Top = area.Top / dpi.DpiScaleY + 24;
        };
    }
}
