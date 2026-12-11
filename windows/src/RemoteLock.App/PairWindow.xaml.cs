using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Threading;
using QRCoder;
using RemoteLock.Core;
using RemoteLock.Server;

namespace RemoteLock.App;

public partial class PairWindow : Window
{
    private readonly RemoteLockServer _server;
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(1) };
    private DateTime _expires;
    private bool _paired;

    public PairWindow(RemoteLockServer server, bool glass = true)
    {
        InitializeComponent();
        SetResourceReference(StyleProperty, "PageWindow");
        if (glass) Glass.Apply(this);
        Spaced.SetText(Kicker, "NEW DEVICE");
        for (var i = 0; i < 8; i++) Segments.Children.Add(new Rectangle { Margin = new Thickness(i == 0 ? 0 : 1.5, 0, i == 7 ? 0 : 1.5, 0) });
        _server = server;
        _server.Pairing.Paired += OnPaired;
        _timer.Tick += (_, _) => Tick();
        Closed += (_, _) =>
        {
            _timer.Stop();
            _server.Pairing.Paired -= OnPaired;
            _server.Pairing.Cancel(); // the code is useless once the window closes
        };
        OnRenew(this, new RoutedEventArgs());
    }

    private void OnRenew(object sender, RoutedEventArgs e)
    {
        _paired = false;
        if (LocalNetwork.Addresses().Count == 0)
        {
            ShowMessage("No local network found. Connect to Wi-Fi, then get a new code.");
            Spaced.SetText(Status, "OFFLINE");
            Remaining.Text = "";
            Fill(0);
            return;
        }
        Code.Source = Render(_server.BeginPairing());
        Code.Visibility = Visibility.Visible;
        Empty.Visibility = Visibility.Collapsed;
        _expires = DateTime.UtcNow + _server.Pairing.Lifetime;
        _timer.Start();
        Tick();
    }

    private void OnClose(object sender, RoutedEventArgs e) => Close();

    private void Tick()
    {
        if (_paired) return;
        var left = _expires - DateTime.UtcNow;
        if (left <= TimeSpan.Zero)
        {
            ShowMessage("This code expired. Get a new code to keep pairing.");
            Spaced.SetText(Status, "CODE EXPIRED");
            Remaining.Text = "0:00";
            Fill(0);
            _timer.Stop();
            return;
        }
        Spaced.SetText(Status, "CODE EXPIRES");
        Remaining.Text = $"{left:m\\:ss}";
        Fill(left.TotalSeconds / _server.Pairing.Lifetime.TotalSeconds);
    }

    private void Fill(double fraction)
    {
        var lit = (int)Math.Ceiling(fraction * Segments.Children.Count);
        for (var i = 0; i < Segments.Children.Count; i++)
            ((Rectangle)Segments.Children[i]).SetResourceReference(Shape.FillProperty, i < lit ? "Red" : "Raised");
    }

    private void ShowMessage(string text)
    {
        Code.Source = null;
        Code.Visibility = Visibility.Hidden;
        Empty.Text = text;
        Empty.Visibility = Visibility.Visible;
    }

    private void OnPaired(PairedDevice device) => Dispatcher.BeginInvoke(() =>
    {
        _paired = true;
        _timer.Stop();
        ShowMessage($"Linked with {device.Name}. You can close this window.");
        Spaced.SetText(Status, "PAIRED");
        Remaining.Text = "";
        Fill(1);
    });

    public static BitmapImage Render(string text)
    {
        using var generator = new QRCodeGenerator();
        using var data = generator.CreateQrCode(text, QRCodeGenerator.ECCLevel.M);
        var png = new PngByteQRCode(data).GetGraphic(8);
        var image = new BitmapImage();
        image.BeginInit();
        image.CacheOption = BitmapCacheOption.OnLoad;
        image.StreamSource = new MemoryStream(png);
        image.EndInit();
        return image;
    }
}
