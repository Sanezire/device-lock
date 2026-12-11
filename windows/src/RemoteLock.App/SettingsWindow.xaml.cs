using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Win32;
using RemoteLock.Core;

namespace RemoteLock.App;

public partial class SettingsWindow : Window
{
    private readonly TrayHost? _host;
    private readonly IStore _store;
    private readonly PasswordService _passwords;

    public SettingsWindow(TrayHost host) : this(host.Store, host.Passwords, host)
    {
        host.Changed += Refresh;
        Closed += (_, _) => host.Changed -= Refresh;
        RunAtSignIn.IsChecked = Startup.IsEnabled;
    }

    internal SettingsWindow(IStore store, PasswordService passwords, TrayHost? host = null)
    {
        InitializeComponent();
        SetResourceReference(StyleProperty, "PageWindow");
        (_store, _passwords, _host) = (store, passwords, host);
        var appearance = LockAppearance.Load(store);
        MessageText.Text = appearance.Message;
        ColorText.Text = appearance.Color;
        PictureText.Text = appearance.Image ?? "";
        Refresh();
    }

    private void Refresh()
    {
        var configured = _passwords.IsConfigured;
        CurrentRow.Visibility = configured ? Visibility.Visible : Visibility.Collapsed;
        var connected = _host?.Server?.Sessions.ConnectedDeviceIds ?? [];
        StateLine.Text = !configured ? "Set a password to start using the lock."
            : _host?.ServerError ?? (connected.Count == 0 ? "No phone connected" : "Phone connected");

        Devices.Children.Clear();
        var devices = _store.ListDevices();
        if (devices.Count == 0)
            Devices.Children.Add(new TextBlock { Text = "No phones yet. Pair one to unlock this laptop remotely." });
        foreach (var device in devices)
        {
            var remove = new Button { Content = "Remove" };
            remove.Click += (_, _) =>
            {
                if (_host?.Server is { } server) server.RemoveDevice(device.Id);
                else _store.RemoveDevice(device.Id);
                Refresh();
            };
            DockPanel.SetDock(remove, Dock.Right);
            var state = connected.Contains(device.Id) ? "Connected now"
                : device.LastSeen is { } seen ? $"Last connected {seen.LocalDateTime:g}" : "Not connected yet";
            var text = new StackPanel();
            text.Children.Add(new TextBlock { Text = device.Name, FontWeight = FontWeights.SemiBold });
            text.Children.Add(new TextBlock { Text = state, Foreground = (Brush)FindResource("Slate") });
            var row = new DockPanel { Margin = new Thickness(0, 4, 0, 4) };
            row.Children.Add(remove);
            row.Children.Add(text);
            Devices.Children.Add(row);
        }

        var addresses = LocalNetwork.Addresses();
        var port = _host?.Server?.Info.Port ?? Protocol.DefaultPort;
        NetworkText.Text = (addresses.Count == 0
                ? "No local network found. The lock and password still work offline."
                : string.Join("\n", addresses.Select(a => $"{a.Interface}: {a.Address}, port {port}")))
            + "\nIf the phone can't connect, allow RemoteLock through Windows Firewall on private networks.";
    }

    private async void OnLockNow(object sender, RoutedEventArgs e) { if (_host is not null) await _host.LockAsync(); }

    private async void OnTestLock(object sender, RoutedEventArgs e) { if (_host is not null) await _host.LockAsync(30); }

    private void OnPair(object sender, RoutedEventArgs e) => _host?.Pair();

    private void OnSavePassword(object sender, RoutedEventArgs e)
    {
        var first = !_passwords.IsConfigured;
        if (!first && !_passwords.Verify(Current.Password)) { Say("The current password is not right."); return; }
        if (NewPassword.Password != Repeat.Password) { Say("The new passwords don't match."); return; }
        string code;
        try { code = _passwords.SetPassword(NewPassword.Password); }
        catch (ArgumentException error) { Say(error.Message); return; }
        Current.Clear(); NewPassword.Clear(); Repeat.Clear();
        if (first && _host is not null)
        {
            Startup.Set(true);
            RunAtSignIn.IsChecked = true;
        }
        ShowRecoveryCode(code);
        Refresh();
    }

    private void ShowRecoveryCode(string code)
    {
        var panel = new StackPanel { Margin = new Thickness(24) };
        panel.Children.Add(new TextBlock
        {
            TextWrapping = TextWrapping.Wrap,
            Text = "Write down this recovery code and keep it away from the laptop. It unlocks the lock screen if you forget the password, and it is shown only once.",
        });
        panel.Children.Add(new TextBox
        {
            Text = code, IsReadOnly = true, FontSize = 22, FontFamily = new FontFamily("Consolas"),
            Margin = new Thickness(0, 16, 0, 16), TextAlignment = TextAlignment.Center,
        });
        var done = new Button { Content = "I saved it", IsDefault = true, HorizontalAlignment = HorizontalAlignment.Right };
        panel.Children.Add(done);
        var window = new Window
        {
            Title = "Recovery code", Owner = this, Content = panel, Width = 420, SizeToContent = SizeToContent.Height,
            ResizeMode = ResizeMode.NoResize, WindowStartupLocation = WindowStartupLocation.CenterOwner,
        };
        window.SetResourceReference(StyleProperty, "PageWindow");
        done.Click += (_, _) => window.Close();
        window.ShowDialog();
    }

    private void OnChoosePicture(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog { Filter = "Pictures|*.jpg;*.jpeg;*.png;*.bmp" };
        if (dialog.ShowDialog(this) == true) PictureText.Text = dialog.FileName;
    }

    private void OnClearPicture(object sender, RoutedEventArgs e) => PictureText.Text = "";

    private void OnSaveAppearance(object sender, RoutedEventArgs e)
    {
        try { ColorConverter.ConvertFromString(ColorText.Text.Trim()); }
        catch (FormatException) { Say("Enter the color like #101A2B."); return; }
        _store.SetSetting(SettingKeys.LockMessage, MessageText.Text.Trim());
        _store.SetSetting(SettingKeys.BackgroundColor, ColorText.Text.Trim());
        _store.SetSetting(SettingKeys.BackgroundImage, PictureText.Text.Length == 0 ? null : PictureText.Text);
        Say("Lock screen saved.");
    }

    private void OnStartupChanged(object sender, RoutedEventArgs e) => Startup.Set(RunAtSignIn.IsChecked == true);

    private void Say(string message) => MessageBox.Show(this, message, "RemoteLock");
}
