using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;

namespace RemoteLock.App;

/// <summary>A panel with the top-left and bottom-right corners cut off.</summary>
public sealed class CutBorder : Decorator
{
    public static readonly DependencyProperty BackgroundProperty = DependencyProperty.Register(nameof(Background), typeof(Brush),
        typeof(CutBorder), new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty BorderBrushProperty = DependencyProperty.Register(nameof(BorderBrush), typeof(Brush),
        typeof(CutBorder), new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty BorderThicknessProperty = DependencyProperty.Register(nameof(BorderThickness), typeof(double),
        typeof(CutBorder), new FrameworkPropertyMetadata(1.0, FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty CutProperty = DependencyProperty.Register(nameof(Cut), typeof(double),
        typeof(CutBorder), new FrameworkPropertyMetadata(16.0, FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty PaddingProperty = DependencyProperty.Register(nameof(Padding), typeof(Thickness),
        typeof(CutBorder), new FrameworkPropertyMetadata(new Thickness(), FrameworkPropertyMetadataOptions.AffectsMeasure));

    public Brush? Background { get => (Brush?)GetValue(BackgroundProperty); set => SetValue(BackgroundProperty, value); }
    public Brush? BorderBrush { get => (Brush?)GetValue(BorderBrushProperty); set => SetValue(BorderBrushProperty, value); }
    public double BorderThickness { get => (double)GetValue(BorderThicknessProperty); set => SetValue(BorderThicknessProperty, value); }
    public double Cut { get => (double)GetValue(CutProperty); set => SetValue(CutProperty, value); }
    public Thickness Padding { get => (Thickness)GetValue(PaddingProperty); set => SetValue(PaddingProperty, value); }

    protected override Size MeasureOverride(Size available)
    {
        var p = Padding;
        var inner = new Size(Math.Max(0, available.Width - p.Left - p.Right), Math.Max(0, available.Height - p.Top - p.Bottom));
        Child?.Measure(inner);
        var child = Child?.DesiredSize ?? new Size();
        return new Size(child.Width + p.Left + p.Right, child.Height + p.Top + p.Bottom);
    }

    protected override Size ArrangeOverride(Size final)
    {
        var p = Padding;
        Child?.Arrange(new Rect(p.Left, p.Top, Math.Max(0, final.Width - p.Left - p.Right), Math.Max(0, final.Height - p.Top - p.Bottom)));
        return final;
    }

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth, h = ActualHeight, c = Math.Min(Cut, Math.Min(w, h) / 2);
        var inset = BorderBrush is null ? 0 : BorderThickness / 2;
        var shape = new StreamGeometry();
        using (var g = shape.Open())
        {
            g.BeginFigure(new Point(c, inset), true, true);
            g.LineTo(new Point(w - inset, inset), true, false);
            g.LineTo(new Point(w - inset, h - c), true, false);
            g.LineTo(new Point(w - c, h - inset), true, false);
            g.LineTo(new Point(inset, h - inset), true, false);
            g.LineTo(new Point(inset, c), true, false);
        }
        shape.Freeze();
        dc.DrawGeometry(Background, BorderBrush is null ? null : new Pen(BorderBrush, BorderThickness), shape);
    }
}

/// <summary>WPF has no letter spacing: this spreads short HUD labels with hair spaces.</summary>
public static class Spaced
{
    public static readonly DependencyProperty TextProperty = DependencyProperty.RegisterAttached("Text", typeof(string),
        typeof(Spaced), new PropertyMetadata(null, (d, e) =>
        {
            if (d is not TextBlock block) return;
            var text = (string?)e.NewValue ?? "";
            block.Text = string.Join(" ", text.ToCharArray());
            AutomationProperties.SetName(block, text);
        }));

    public static string? GetText(DependencyObject d) => (string?)d.GetValue(TextProperty);
    public static void SetText(DependencyObject d, string? value) => d.SetValue(TextProperty, value);
}

/// <summary>Dark title bar everywhere; frosted acrylic backdrop on Windows 11.</summary>
public static class Glass
{
    [DllImport("dwmapi.dll")] private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);
    [DllImport("dwmapi.dll")] private static extern int DwmExtendFrameIntoClientArea(IntPtr hwnd, ref Margins margins);

    [StructLayout(LayoutKind.Sequential)]
    private struct Margins { public int Left, Right, Top, Bottom; }

    public static void Apply(Window window) => window.SourceInitialized += (_, _) =>
    {
        try
        {
            var hwnd = new WindowInteropHelper(window).Handle;
            var dark = 1;
            DwmSetWindowAttribute(hwnd, 20, ref dark, sizeof(int)); // immersive dark mode
            if (Environment.OSVersion.Version.Build < 22621) return;
            var acrylic = 3;
            if (DwmSetWindowAttribute(hwnd, 38, ref acrylic, sizeof(int)) != 0) return; // system backdrop type
            var margins = new Margins { Left = -1, Right = -1, Top = -1, Bottom = -1 };
            DwmExtendFrameIntoClientArea(hwnd, ref margins);
            HwndSource.FromHwnd(hwnd)!.CompositionTarget!.BackgroundColor = Colors.Transparent;
            window.Background = new SolidColorBrush(Color.FromArgb(0xC8, 0x0A, 0x0A, 0x0C));
        }
        catch (Exception e) { Log.Error("Glass effect unavailable", e); }
    };
}

/// <summary>Small dark dialogs built in code.</summary>
public static class Dialog
{
    public static Window Create(string title, UIElement content, Window? owner = null, double width = 400)
    {
        var heading = new TextBlock { FontSize = 22, FontWeight = FontWeights.Bold, Text = title, Margin = new Thickness(0, 0, 0, 14) };
        var stripe = new Border { Height = 5, Margin = new Thickness(-26, -26, -26, 20) };
        stripe.SetResourceReference(Border.BackgroundProperty, "Hazard");
        var panel = new StackPanel { Margin = new Thickness(26) };
        panel.Children.Add(stripe);
        panel.Children.Add(heading);
        panel.Children.Add(content);
        var window = new Window
        {
            Title = title, Content = panel, Width = width, SizeToContent = SizeToContent.Height,
            ResizeMode = ResizeMode.NoResize, ShowInTaskbar = owner is null,
            WindowStartupLocation = owner is null ? WindowStartupLocation.CenterScreen : WindowStartupLocation.CenterOwner,
        };
        if (owner is { IsLoaded: true }) window.Owner = owner;
        window.SetResourceReference(FrameworkElement.StyleProperty, "PageWindow");
        Glass.Apply(window);
        return window;
    }

    public static TextBlock Label(string text) => new() { Text = text, Margin = new Thickness(0, 10, 0, 6), FontSize = 13 };

    public static TextBlock Message(string text, double top = 0)
    {
        var block = new TextBlock { Text = text, Margin = new Thickness(0, top, 0, 0), MinHeight = 20 };
        block.SetResourceReference(FrameworkElement.StyleProperty, "Note");
        return block;
    }

    public static Button Button(string text, bool red = false)
    {
        var button = new Button { Content = text };
        if (red) button.SetResourceReference(FrameworkElement.StyleProperty, "RedButton");
        return button;
    }

    public static void Show(Window? owner, string title, string message)
    {
        var ok = Button("OK", red: true);
        ok.IsDefault = true;
        ok.HorizontalAlignment = HorizontalAlignment.Right;
        ok.Margin = new Thickness(0, 18, 0, 0);
        var body = new StackPanel();
        body.Children.Add(Message(message));
        body.Children.Add(ok);
        var window = Create(title, body, owner);
        ok.Click += (_, _) => window.Close();
        window.ShowDialog();
    }

    public static bool Confirm(Window? owner, string title, string message, string yes)
    {
        var accept = Button(yes, red: true);
        var cancel = Button("CANCEL");
        cancel.IsCancel = true;
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 18, 0, 0) };
        cancel.Margin = new Thickness(0, 0, 8, 0);
        buttons.Children.Add(cancel);
        buttons.Children.Add(accept);
        var body = new StackPanel();
        body.Children.Add(Message(message));
        body.Children.Add(buttons);
        var window = Create(title, body, owner);
        accept.Click += (_, _) => window.DialogResult = true;
        return window.ShowDialog() == true;
    }
}
