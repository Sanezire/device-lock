using System.Net.NetworkInformation;
using System.Windows;
using RemoteLock.Core;
using RemoteLock.Server;
using Drawing = System.Drawing;
using Forms = System.Windows.Forms;

namespace RemoteLock.App;

/// <summary>The background application: tray icon, local server and lock controller.</summary>
public sealed class TrayHost : IDisposable
{
    private readonly Application _app;
    private readonly Forms.NotifyIcon _icon = new();
    private SettingsWindow? _settings;

    public TrayHost(Application app)
    {
        _app = app;
        Store = AppData.OpenStore();
        Passwords = new PasswordService(Store);
        Locks = new DesktopLockController(Passwords, app.Dispatcher);
    }

    public IStore Store { get; }
    public PasswordService Passwords { get; }
    public DesktopLockController Locks { get; }
    public RemoteLockServer? Server { get; private set; }
    public string? ServerError { get; private set; }

    /// <summary>Phones, addresses or lock state changed.</summary>
    public event Action? Changed;

    public async void Start(bool openSettings)
    {
        var menu = new Forms.ContextMenuStrip();
        menu.Renderer = new ToolStripDark();
        menu.ForeColor = Drawing.Color.FromArgb(0xF5, 0xF5, 0xF7);
        menu.BackColor = Drawing.Color.FromArgb(0x0C, 0x0C, 0x0E);
        menu.Font = new Drawing.Font("Segoe UI", 10f);
        menu.Items.Add("Lock now", null, async (_, _) => await LockAsync());
        menu.Items.Add("Test lock (30 seconds)", null, async (_, _) => await LockAsync(30));
        menu.Items.Add("Pair a phone", null, (_, _) => Pair());
        menu.Items.Add("Settings", null, (_, _) => OpenSettings());
        menu.Items.Add(new Forms.ToolStripSeparator());
        menu.Items.Add("Quit RemoteLock", null, (_, _) => Quit());
        _icon.ContextMenuStrip = menu;
        _icon.DoubleClick += (_, _) => OpenSettings();
        _icon.Text = "RemoteLock";
        _icon.Icon = DrawIcon();
        _icon.Visible = true;

        Locks.StatusChanged += _ => RaiseChanged();
        NetworkChange.NetworkAddressChanged += OnNetworkChanged;

        try
        {
            Server = await RemoteLockServer.StartAsync(new ServerOptions
            {
                Store = Store, Locks = Locks, Protector = new DpapiProtector(),
            });
            Server.Sessions.Changed += RaiseChanged;
        }
        catch (Exception e)
        {
            // Local locking keeps working without the server.
            Log.Error("Server failed to start", e);
            ServerError = $"Phones can't connect: {e.Message}";
            _icon.ShowBalloonTip(5000, "RemoteLock", ServerError, Forms.ToolTipIcon.Warning);
        }

        if (openSettings || !Passwords.IsConfigured) OpenSettings();
        RaiseChanged();
    }

    public async Task LockAsync(int testSeconds = 0)
    {
        var outcome = await Locks.LockAsync(testSeconds);
        if (outcome.Ok) return;
        Dialog.Show(null, "Can't lock", outcome.Error ?? "The lock screen could not start.");
        if (!Passwords.IsConfigured) OpenSettings();
    }

    public void Pair()
    {
        if (Server is null) { Dialog.Show(null, "Pairing unavailable", ServerError ?? "The server is still starting."); return; }
        if (!Passwords.IsConfigured)
        {
            Dialog.Show(null, "Set a password first", "Set a lock password before pairing a phone.");
            OpenSettings();
            return;
        }
        // Registering a phone grants unlock rights, so confirm it is the owner.
        if (!PasswordPrompt.Confirm(Passwords, "Enter your lock password to add a phone.")) return;
        new PairWindow(Server).ShowDialog();
        RaiseChanged();
    }

    public void OpenSettings()
    {
        if (_settings is null)
        {
            _settings = new SettingsWindow(this);
            _settings.Closed += (_, _) => _settings = null;
            _settings.Show();
        }
        if (_settings.WindowState == WindowState.Minimized) _settings.WindowState = WindowState.Normal;
        _settings.Activate();
    }

    private void Quit()
    {
        if (Passwords.IsConfigured && !PasswordPrompt.Confirm(Passwords, "Enter your lock password to quit.")) return;
        _app.Shutdown();
    }

    private void OnNetworkChanged(object? sender, EventArgs e) => RaiseChanged();

    private void RaiseChanged() => _app.Dispatcher.BeginInvoke(() => Changed?.Invoke());

    private static Drawing.Icon DrawIcon()
    {
        using var bitmap = new Drawing.Bitmap(32, 32);
        using (var g = Drawing.Graphics.FromImage(bitmap))
        {
            g.SmoothingMode = Drawing.Drawing2D.SmoothingMode.AntiAlias;
            using var red = new Drawing.SolidBrush(Drawing.Color.FromArgb(0xE8, 0x10, 0x2A));
            g.FillPolygon(red, new[] { new Drawing.Point(16, 0), new Drawing.Point(32, 16), new Drawing.Point(16, 32), new Drawing.Point(0, 16) });
            using var white = new Drawing.Pen(Drawing.Color.White, 2.6f);
            g.DrawArc(white, 11, 7, 10, 11, 180, 180);
            using var body = new Drawing.SolidBrush(Drawing.Color.White);
            g.FillRectangle(body, 9, 13, 14, 10);
        }
        var handle = bitmap.GetHicon();
        var icon = (Drawing.Icon)Drawing.Icon.FromHandle(handle).Clone();
        Native.DestroyIcon(handle);
        return icon;
    }

    /// <summary>Black and red tray menu.</summary>
    private sealed class ToolStripDark() : Forms.ToolStripProfessionalRenderer(new DarkColors())
    {
        protected override void OnRenderItemText(Forms.ToolStripItemTextRenderEventArgs e)
        {
            e.TextColor = Drawing.Color.FromArgb(0xF5, 0xF5, 0xF7);
            base.OnRenderItemText(e);
        }
    }

    private sealed class DarkColors : Forms.ProfessionalColorTable
    {
        private static readonly Drawing.Color Back = Drawing.Color.FromArgb(0x0C, 0x0C, 0x0E);
        private static readonly Drawing.Color Red = Drawing.Color.FromArgb(0xE8, 0x10, 0x2A);
        private static readonly Drawing.Color Line = Drawing.Color.FromArgb(0x33, 0x33, 0x38);
        public override Drawing.Color ToolStripDropDownBackground => Back;
        public override Drawing.Color ImageMarginGradientBegin => Back;
        public override Drawing.Color ImageMarginGradientMiddle => Back;
        public override Drawing.Color ImageMarginGradientEnd => Back;
        public override Drawing.Color MenuBorder => Line;
        public override Drawing.Color MenuItemBorder => Red;
        public override Drawing.Color MenuItemSelected => Red;
        public override Drawing.Color MenuItemSelectedGradientBegin => Red;
        public override Drawing.Color MenuItemSelectedGradientEnd => Red;
        public override Drawing.Color SeparatorDark => Line;
        public override Drawing.Color SeparatorLight => Back;
    }

    public void Dispose()
    {
        NetworkChange.NetworkAddressChanged -= OnNetworkChanged;
        _icon.Visible = false;
        _icon.Dispose();
        Locks.Dispose();
        // Run off the UI thread to avoid deadlocking on its own synchronization context.
        if (Server is { } server) Task.Run(async () => await server.DisposeAsync()).Wait(TimeSpan.FromSeconds(3));
    }
}
