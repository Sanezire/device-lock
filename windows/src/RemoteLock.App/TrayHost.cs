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
    private FileInbox? _files;
    private AlarmService? _alarm;
    private bool _wasLocked;
    private readonly Application _app;
    private readonly Forms.NotifyIcon _icon = new();
    private SettingsWindow? _settings;
    private bool _prompting;

    public TrayHost(Application app)
    {
        _app = app;
        Store = AppData.OpenStore();
        Passwords = new PasswordService(Store);
        Locks = new DesktopLockController(Passwords, app.Dispatcher);
        PhoneSettings = new StoreSettingsService(Store, () => Startup.IsEnabled, Startup.Set, NetworkSummary);
        PhoneSettings.Changed += RaiseChanged;
        Calls = new CallService(Store);
        Calls.ActiveChanged += (active, screen, controlling) =>
            _app.Dispatcher.BeginInvoke(() => ShowCallBanner(active, screen, controlling));
        // Input from the phone only ever reaches the normal, unlocked desktop.
        Calls.CanControl = () => !Locks.Status.Locked && !Locks.Status.WindowsLocked &&
                                 Native.InputDesktopName() == Native.DefaultDesktop;
    }

    public CallService Calls { get; }
    public PhotoStore PhotoFiles { get; } = new();
    private readonly System.Windows.Threading.DispatcherTimer _photoCleanup = new() { Interval = TimeSpan.FromHours(1) };
    private readonly System.Windows.Threading.DispatcherTimer _autoLock = new() { Interval = TimeSpan.FromSeconds(15) };
    private DateOnly _lastDailyLock;

    private async void CheckAutoLock()
    {
        try
        {
            if (!Passwords.IsConfigured || Locks.Status.Locked || Locks.Status.WindowsLocked) return;
            if (!AutoLock.ShouldLock(Store, Native.IdleTime(), DateTime.Now, ref _lastDailyLock)) return;
            Log.Info("Auto-lock");
            var reason = AutoLock.Reason(Store, Native.IdleTime());
            if ((await Locks.LockAsync()).Ok) ActivityLog.Record(Store, ActivityKinds.Locked, "Locked automatically", reason);
        }
        catch (Exception e) { Log.Error("Auto-lock failed", e); }
    }
    private void CleanPhotos()
    {
        try { PhotoFiles.DeleteExpired(Store); }
        catch (Exception e) { Log.Error("Old photos not deleted", e); }
    }

    private CallBannerWindow? _banner;

    private void ShowCallBanner(bool active, bool screen, bool controlling)
    {
        if (!active)
        {
            _banner?.Close();
            _banner = null;
            return;
        }
        if (_banner is null)
        {
            _banner = new CallBannerWindow(Store, LockAppearance.Load(Store).Owner, screen, controlling);
            _banner.Show();
        }
        else _banner.Update(screen, controlling);
    }

    /// <summary>What a paired phone can see and change. Password and pairing stay on the laptop.</summary>
    public StoreSettingsService PhoneSettings { get; }

    private string NetworkSummary()
    {
        var port = Server?.Info.Port ?? Protocol.DefaultPort;
        return string.Join("\n", LocalNetwork.Addresses().Select(a => $"{a.Interface}: {a.Address}, port {port}"));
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
        menu.Items.Add($"Quit {AppInfo.Name}", null, (_, _) => Quit());
        _icon.ContextMenuStrip = menu;
        _icon.DoubleClick += (_, _) => OpenSettings();
        _icon.Text = AppInfo.Name;
        _icon.Icon = LoadIcon();
        _icon.Visible = true;

        _photoCleanup.Tick += (_, _) => CleanPhotos();
        _photoCleanup.Start();
        CleanPhotos();
        _autoLock.Tick += (_, _) => CheckAutoLock();
        _autoLock.Start();
        Locks.StatusChanged += status =>
        {
            RaiseChanged();
            if (status.Locked || status.WindowsLocked) Calls.StopControlAll("The laptop locked, so control stopped.");
            // Locking closes settings, so unlocking from the phone doesn't leave them open.
            if (status.Locked) _app.Dispatcher.BeginInvoke(() => _settings?.Close());
            if (!status.Locked && !status.WindowsLocked) _files?.Unlocked();
            // Unlocking (with the password, or from the phone) stops the find alarm.
            var lockedNow = status.Locked || status.WindowsLocked;
            if (_wasLocked && !lockedNow) _alarm?.Stop();
            _wasLocked = lockedNow;
            _alarm?.LockChanged();
        };
        NetworkChange.NetworkAddressChanged += OnNetworkChanged;

        _files = new FileInbox(_app.Dispatcher, Store, () => Locks.Status.Locked || Locks.Status.WindowsLocked, () => _banner is not null);
        _ = Task.Run(() => IncomingFiles.CleanStale(_files.Folder));
        _wasLocked = Locks.Status.Locked || Locks.Status.WindowsLocked;
        _alarm = new AlarmService(_app.Dispatcher, Store, () => Locks.Status.Locked || Locks.Status.WindowsLocked);
        try
        {
            Server = await RemoteLockServer.StartAsync(new ServerOptions
            {
                Store = Store, Locks = Locks, Protector = new DpapiProtector(),
                Settings = PhoneSettings,
                Calls = Calls,
                Photos = PhotoFiles,
                ScreenMessages = new ScreenMessages(_app.Dispatcher, Store, () => _banner is not null),
                Files = _files,
                Alarm = _alarm,
                Media = new MediaControl(),
                LaptopInfo = new LaptopInfo(),
                Screenshots = new Screenshots(_app.Dispatcher, Store),
                Folders = new LaptopFolders(new Dictionary<string, string>
                {
                    ["downloads"] = _files.Folder,
                    ["desktop"] = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
                    ["documents"] = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
                }),
                Power = new PowerControl(_app.Dispatcher, () => Locks.Status, () => LockAppearance.Load(Store).Owner),
            });
            Server.Sessions.Changed += RaiseChanged;
        }
        catch (Exception e)
        {
            // Local locking keeps working without the server.
            Log.Error("Server failed to start", e);
            ServerError = $"Phones can't connect: {e.Message}";
            _icon.ShowBalloonTip(5000, AppInfo.Name, ServerError, Forms.ToolTipIcon.Warning);
        }

        if (openSettings || !Passwords.IsConfigured) OpenSettings();
        RaiseChanged();
    }

    public async Task LockAsync(int testSeconds = 0)
    {
        var wasLocked = Locks.Status.Locked;
        var outcome = await Locks.LockAsync(testSeconds);
        if (outcome.Ok)
        {
            if (!wasLocked)
                ActivityLog.Record(Store, ActivityKinds.Locked, testSeconds > 0 ? "Test lock started" : "Locked on the laptop",
                    testSeconds > 0 ? $"Releases after {testSeconds} seconds" : "From the tray menu");
            return;
        }
        Dialog.Show(null, "Can't lock", outcome.Error ?? "The lock screen could not start.");
        if (!Passwords.IsConfigured) OpenSettings();
    }

    /// <param name="confirmed">True when called from the already unlocked settings window.</param>
    public void Pair(bool confirmed = false)
    {
        if (Server is null) { Dialog.Show(null, "Pairing unavailable", ServerError ?? "The server is still starting."); return; }
        if (!Passwords.IsConfigured)
        {
            Dialog.Show(null, "Set a password first", "Set a lock password before pairing a phone.");
            OpenSettings();
            return;
        }
        // Registering a phone grants unlock rights, so confirm it is the owner.
        if (!confirmed && !PasswordPrompt.Confirm(Passwords, "Enter your lock password to add a phone.")) return;
        new PairWindow(Server).ShowDialog();
        RaiseChanged();
    }

    public void OpenSettings()
    {
        if (_settings is null)
        {
            // Settings can remove the password, phones or the startup entry, so they need the owner.
            if (_prompting) return;
            _prompting = true;
            try
            {
                if (Passwords.IsConfigured &&
                    !PasswordPrompt.Confirm(Passwords, $"Enter your lock password to open {AppInfo.Name} settings.")) return;
            }
            finally { _prompting = false; }
            if (_settings is not null) { _settings.Activate(); return; } // opened while the prompt was up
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

    /// <summary>The red diamond app icon, at the tray's size.</summary>
    private static Drawing.Icon LoadIcon()
    {
        using var stream = typeof(TrayHost).Assembly.GetManifestResourceStream("app.ico")!;
        return new Drawing.Icon(stream, Forms.SystemInformation.SmallIconSize);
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
        _alarm?.Dispose();
        Calls.Dispose();
        _icon.Visible = false;
        _icon.Dispose();
        Locks.Dispose();
        // Run off the UI thread to avoid deadlocking on its own synchronization context.
        if (Server is { } server) Task.Run(async () => await server.DisposeAsync()).Wait(TimeSpan.FromSeconds(3));
    }
}
