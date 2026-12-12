using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using Microsoft.Win32;
using RemoteLock.Core;

namespace RemoteLock.App;

public partial class SettingsWindow : Window
{
    private static readonly string[] Backgrounds = SettingDefaults.Backgrounds;
    private readonly TrayHost? _host;
    private readonly IStore _store;
    private readonly PasswordService _passwords;

    public SettingsWindow(TrayHost host) : this(host.Store, host.Passwords, host)
    {
        host.Changed += Refresh;
        Closed += (_, _) => host.Changed -= Refresh;
        RunAtSignIn.IsChecked = Startup.IsEnabled;
        Glass.Apply(this);
    }

    internal SettingsWindow(IStore store, PasswordService passwords, TrayHost? host = null)
    {
        InitializeComponent();
        SetResourceReference(StyleProperty, "PageWindow");
        (_store, _passwords, _host) = (store, passwords, host);
        Spaced.SetText(Brand, AppInfo.Name.ToUpperInvariant());
        Spaced.SetText(SecurityHeading, "■ SECURITY");
        Spaced.SetText(ScreenHeading, "■ LOCK SCREEN");
        Spaced.SetText(AutoLockHeading, "■ AUTO-LOCK");
        Spaced.SetText(PhonesHeading, "■ LINKED PHONES");
        Spaced.SetText(SystemHeading, "■ SYSTEM");
        Version.Text = $"v{typeof(SettingsWindow).Assembly.GetName().Version?.ToString(2)}";
        var appearance = LockAppearance.Load(store);
        OwnerText.Text = appearance.Owner;
        MessageText.Text = appearance.Message;
        IntroSwitch.IsChecked = appearance.Intro;
        SoundSwitch.IsChecked = appearance.Sound;
        OutroSwitch.IsChecked = appearance.Outro;
        BuildSwatches();

        InputBindings.Add(new KeyBinding(new RelayCommand(() => OnLockNow(this, new RoutedEventArgs())), Key.L, ModifierKeys.Control));
        InputBindings.Add(new KeyBinding(new RelayCommand(Close), Key.Escape, ModifierKeys.None));
        Refresh();
    }

    private void Refresh()
    {
        // A paired phone may have changed these.
        var look = LockAppearance.Load(_store);
        if (!OwnerText.IsKeyboardFocusWithin) OwnerText.Text = look.Owner;
        if (!MessageText.IsKeyboardFocusWithin) MessageText.Text = look.Message;
        IntroSwitch.IsChecked = look.Intro;
        OutroSwitch.IsChecked = look.Outro;
        CallSwitch.IsChecked = _store.GetSetting(SettingKeys.CallEnabled) != "off";
        ControlSwitch.IsChecked = _store.GetSetting(SettingKeys.ControlEnabled) != "off";
        PhotoSwitch.IsChecked = Photos.Enabled(_store);
        BuildCornerChoices();
        SoundSwitch.IsChecked = look.Sound;
        if (_host is not null) RunAtSignIn.IsChecked = Startup.IsEnabled;
        BuildSwatches();
        BuildIdleChoices();
        if (!DailyText.IsKeyboardFocusWithin) DailyText.Text = AutoLock.DailyTime(_store) ?? "";

        var configured = _passwords.IsConfigured;
        PasswordButton.Content = configured ? "CHANGE" : "SET";
        PasswordButton.Style = (Style)FindResource(configured ? typeof(Button) : "RedButton");
        PasswordState.Text = configured ? "Set, recovery code issued" : "Not set yet";
        LockNow.IsEnabled = configured;

        var connected = _host?.Server?.Sessions.ConnectedDeviceIds ?? [];
        var locked = _host?.Locks.Status.Locked == true;
        var state = !configured ? "SET A PASSWORD TO START"
            : _host?.ServerError is not null ? "PHONES CAN'T CONNECT"
            : $"{(locked ? "LOCKED" : "UNLOCKED")}, {(connected.Count == 1 ? "1 PHONE" : $"{connected.Count} PHONES")} ONLINE";
        Spaced.SetText(StateLine, state);

        Devices.Children.Clear();
        foreach (var device in _store.ListDevices())
        {
            var online = connected.Contains(device.Id);
            var remove = new Button { Content = "REMOVE", VerticalAlignment = VerticalAlignment.Center };
            remove.Click += (_, _) =>
            {
                if (!Dialog.Confirm(this, "Remove phone", $"{device.Name} will no longer be able to unlock this laptop.", "REMOVE")) return;
                if (_host?.Server is { } server) server.RemoveDevice(device.Id);
                else _store.RemoveDevice(device.Id);
                Refresh();
            };
            DockPanel.SetDock(remove, Dock.Right);
            var status = new TextBlock
            {
                Text = online ? "ONLINE" : device.LastSeen is { } seen ? $"Seen {seen.LocalDateTime:g}" : "Never connected",
                VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 12, 0), FontSize = 13,
            };
            status.SetResourceReference(TextBlock.ForegroundProperty, online ? "RedText" : "Muted");
            DockPanel.SetDock(status, Dock.Right);
            var marker = new Rectangle
            {
                Width = 8, Height = 8, Margin = new Thickness(0, 0, 12, 0), VerticalAlignment = VerticalAlignment.Center,
                RenderTransformOrigin = new Point(0.5, 0.5), RenderTransform = new RotateTransform(45),
            };
            marker.SetResourceReference(Shape.FillProperty, online ? "Red" : "Muted");
            var row = new DockPanel { MinHeight = 46 };
            row.Children.Add(remove);
            row.Children.Add(status);
            row.Children.Add(marker);
            row.Children.Add(new TextBlock { Text = device.Name, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis });
            var line = new Border { Child = row };
            line.SetResourceReference(StyleProperty, "RowLine");
            if (online) line.SetResourceReference(Border.BackgroundProperty, "RedTint");
            Devices.Children.Add(line);
        }

        var addresses = LocalNetwork.Addresses();
        var port = _host?.Server?.Info.Port ?? Protocol.DefaultPort;
        NetworkText.Text = (addresses.Count == 0
                ? "No local network. The lock and password still work offline."
                : string.Join("\n", addresses.Select(a => $"{a.Interface}: {a.Address}, port {port}")))
            + "\nIf your phone can't connect, allow RemoteLock.exe through Windows Firewall on private networks.";
    }

    private void BuildSwatches()
    {
        Swatches.Children.Clear();
        var current = LockAppearance.Load(_store).Color;
        foreach (var color in Backgrounds)
        {
            var brush = (Brush)new BrushConverter().ConvertFromString(color)!;
            var selected = string.Equals(current, color, StringComparison.OrdinalIgnoreCase);
            var swatch = new Button
            {
                Width = 30, Height = 30, MinHeight = 30, Padding = new Thickness(0), Margin = new Thickness(4, 0, 0, 0),
                Background = brush, ToolTip = color,
                BorderBrush = selected ? (Brush)FindResource("Red") : (Brush)FindResource("Line"),
            };
            AutomationProperties.SetName(swatch, $"Background {color}");
            swatch.Template = SwatchTemplate(selected);
            swatch.Click += (_, _) =>
            {
                _store.SetSetting(SettingKeys.BackgroundColor, color);
                BuildSwatches();
            };
            Swatches.Children.Add(swatch);
        }
        var picture = _store.GetSetting(SettingKeys.BackgroundImage);
        PictureButton.Content = picture is null ? "PICTURE" : "REMOVE PICTURE";
    }

    private void BuildIdleChoices()
    {
        IdleChoices.Children.Clear();
        var current = AutoLock.IdleMinutes(_store);
        foreach (var minutes in SettingDefaults.IdleChoices)
        {
            var choice = new Button
            {
                Content = minutes == 0 ? "OFF" : $"{minutes}M", MinWidth = 48, Margin = new Thickness(4, 0, 0, 0),
            };
            AutomationProperties.SetName(choice, minutes == 0 ? "Idle lock off" : $"Lock after {minutes} minutes idle");
            if (minutes == current) choice.SetResourceReference(StyleProperty, "RedButton");
            choice.Click += (_, _) =>
            {
                _store.SetSetting(SettingKeys.AutoLockIdle, minutes == 0 ? null : minutes.ToString());
                BuildIdleChoices();
            };
            IdleChoices.Children.Add(choice);
        }
    }

    private void OnDailyChanged(object sender, RoutedEventArgs e)
    {
        var text = DailyText.Text.Trim();
        if (text.Length > 0 && !AutoLock.IsTime(text))
        {
            Dialog.Show(this, "Check the time", "Enter the time as HH:mm, for example 22:30, or leave it empty.");
            DailyText.Text = AutoLock.DailyTime(_store) ?? "";
            return;
        }
        _store.SetSetting(SettingKeys.AutoLockAt, text.Length == 0 ? null : text);
    }

    private static ControlTemplate SwatchTemplate(bool selected)
    {
        var border = new FrameworkElementFactory(typeof(Border));
        border.SetValue(Border.BackgroundProperty, new TemplateBindingExtension(BackgroundProperty));
        border.SetValue(Border.BorderBrushProperty, new TemplateBindingExtension(BorderBrushProperty));
        border.SetValue(Border.BorderThicknessProperty, new Thickness(selected ? 2 : 1));
        return new ControlTemplate(typeof(Button)) { VisualTree = border };
    }

    private async void OnLockNow(object sender, RoutedEventArgs e) { if (_host is not null) await _host.LockAsync(); }

    private async void OnTestLock(object sender, RoutedEventArgs e) { if (_host is not null) await _host.LockAsync(30); }

    private void OnPair(object sender, RoutedEventArgs e) => _host?.Pair(confirmed: true);

    private void OnPassword(object sender, RoutedEventArgs e)
    {
        var first = !_passwords.IsConfigured;
        if (PasswordPrompt.SetPassword(_passwords, this) is null) return;
        if (first && _host is not null)
        {
            Startup.Set(true);
            RunAtSignIn.IsChecked = true;
        }
        Refresh();
    }

    private void OnSaveText(object sender, RoutedEventArgs e)
    {
        _store.SetSetting(SettingKeys.OwnerName, OwnerText.Text.Trim().Length == 0 ? null : OwnerText.Text.Trim());
        _store.SetSetting(SettingKeys.LockMessage, MessageText.Text.Trim().Length == 0 ? null : MessageText.Text.Trim());
    }

    private void OnIntroChanged(object sender, RoutedEventArgs e)
    {
        _store.SetSetting(SettingKeys.IntroEnabled, IntroSwitch.IsChecked == true ? null : "off");
        _store.SetSetting(SettingKeys.IntroSound, SoundSwitch.IsChecked == true ? null : "off");
        _store.SetSetting(SettingKeys.OutroEnabled, OutroSwitch.IsChecked == true ? null : "off");
        _store.SetSetting(SettingKeys.CallEnabled, CallSwitch.IsChecked == true ? null : "off");
        _store.SetSetting(SettingKeys.ControlEnabled, ControlSwitch.IsChecked == true ? null : "off");
        _store.SetSetting(SettingKeys.PhotoOnFailure, PhotoSwitch.IsChecked == true ? "on" : null);
    }

    private static readonly (string Value, string Label, string Name)[] CornerLabels =
        [("top-left", "↖", "Top left"), ("top-right", "↗", "Top right"), ("bottom-left", "↙", "Bottom left"), ("bottom-right", "↘", "Bottom right")];

    private void BuildCornerChoices()
    {
        CornerChoices.Children.Clear();
        var current = SettingDefaults.Corner(_store);
        foreach (var (value, label, name) in CornerLabels)
        {
            var choice = new Button { Content = label, MinWidth = 44, Margin = new Thickness(4, 0, 0, 0) };
            AutomationProperties.SetName(choice, $"Indicator in the {name.ToLowerInvariant()} corner");
            if (value == current) choice.SetResourceReference(StyleProperty, "RedButton");
            choice.Click += (_, _) =>
            {
                _store.SetSetting(SettingKeys.IndicatorCorner, value == SettingDefaults.Corners[0] ? null : value);
                BuildCornerChoices();
            };
            CornerChoices.Children.Add(choice);
        }
    }

    private void OnChoosePicture(object sender, RoutedEventArgs e)
    {
        if (_store.GetSetting(SettingKeys.BackgroundImage) is not null)
        {
            _store.SetSetting(SettingKeys.BackgroundImage, null);
        }
        else
        {
            var dialog = new OpenFileDialog { Filter = "Pictures|*.jpg;*.jpeg;*.png;*.bmp" };
            if (dialog.ShowDialog(this) != true) return;
            _store.SetSetting(SettingKeys.BackgroundImage, dialog.FileName);
        }
        BuildSwatches();
    }

    private void OnStartupChanged(object sender, RoutedEventArgs e) => Startup.Set(RunAtSignIn.IsChecked == true);
}

internal sealed class RelayCommand(Action action) : ICommand
{
    public event EventHandler? CanExecuteChanged { add { } remove { } }
    public bool CanExecute(object? parameter) => true;
    public void Execute(object? parameter) => action();
}
