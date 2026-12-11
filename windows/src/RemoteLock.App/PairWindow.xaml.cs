using System.Windows;
using System.Windows.Media.Imaging;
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

    public PairWindow(RemoteLockServer server)
    {
        InitializeComponent();
        SetResourceReference(StyleProperty, "PageWindow");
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
            Code.Source = null;
            Status.Text = "No local network found. Connect to Wi-Fi, then show a new code.";
            return;
        }
        Code.Source = Render(_server.BeginPairing());
        _expires = DateTime.UtcNow + _server.Pairing.Lifetime;
        _timer.Start();
        Tick();
    }

    private void Tick()
    {
        var left = _expires - DateTime.UtcNow;
        if (_paired) return;
        if (left <= TimeSpan.Zero)
        {
            Code.Source = null;
            Status.Text = "This code expired.";
            _timer.Stop();
        }
        else Status.Text = $"Expires in {left:m\\:ss}";
    }

    private void OnPaired(PairedDevice device) => Dispatcher.BeginInvoke(() =>
    {
        _paired = true;
        _timer.Stop();
        Code.Source = null;
        Status.Text = $"Paired with {device.Name}. You can close this window.";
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
