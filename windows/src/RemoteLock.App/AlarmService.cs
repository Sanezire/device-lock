using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using RemoteLock.Core;

namespace RemoteLock.App;

/// <summary>"Find my laptop": a loud alarm at full volume until it's stopped, or gives up after a while.</summary>
public sealed class AlarmService : IAlarm, IDisposable
{
    /// <summary>Set while ringing, so the lock screen (another process) can show it.</summary>
    public const string EventName = @"Local\RemoteLock-alarm";

    private readonly EventWaitHandle _ringing = new(false, EventResetMode.ManualReset, EventName);
    private readonly Dispatcher _ui;
    private readonly IStore _store;
    private readonly Func<bool> _locked;
    private readonly DispatcherTimer _tick;
    private readonly object _gate = new();
    private System.Media.SoundPlayer? _player;
    private AlarmWindow? _window;
    private (float Level, bool Muted)? _saved;

    public AlarmService(Dispatcher ui, IStore store, Func<bool> locked)
    {
        _ui = ui;
        _store = store;
        _locked = locked;
        _tick = new DispatcherTimer(DispatcherPriority.Normal, ui) { Interval = TimeSpan.FromSeconds(1) };
        _tick.Tick += (_, _) => Tick();
    }

    public DateTimeOffset? RingingSince { get; private set; }

    public event Action? Changed;

    public string? Start(string from)
    {
        lock (_gate)
        {
            if (RingingSince is not null) return null;
            RingingSince = DateTimeOffset.UtcNow;
        }
        _ringing.Set();
        _ui.BeginInvoke(async () =>
        {
            _saved ??= SystemVolume.Read();
            SystemVolume.Loudest();
            _player ??= await IntroView.PreloadSound("find-alarm.wav");
            if (RingingSince is null) return; // stopped while loading
            try { _player?.PlayLooping(); } catch (Exception e) { Log.Error("Alarm sound failed", e); }
            ShowWindow();
            _tick.Start();
        });
        Changed?.Invoke();
        return null;
    }

    public void Stop()
    {
        lock (_gate)
        {
            if (RingingSince is null) return;
            RingingSince = null;
        }
        _ringing.Reset();
        _ui.BeginInvoke(() =>
        {
            _tick.Stop();
            try { _player?.Stop(); } catch (Exception e) { Log.Error("Alarm sound didn't stop", e); }
            if (_saved is { } saved) SystemVolume.Restore(saved.Level, saved.Muted);
            _saved = null;
            var window = _window;
            _window = null;
            window?.Close();
        });
        Changed?.Invoke();
    }

    /// <summary>The panel with STOP only shows while unlocked; locked, the lock screen shows a notice instead.</summary>
    public void LockChanged() => _ui.BeginInvoke(() => { if (RingingSince is not null) ShowWindow(); });

    private void ShowWindow()
    {
        if (_locked())
        {
            var window = _window;
            _window = null;
            window?.Close();
            return;
        }
        if (_window is not null) return;
        var owner = LockAppearance.Load(_store).Owner;
        var created = new AlarmWindow(owner);
        created.StopRequested += Stop;
        created.Closed += (_, _) => { if (_window == created) _window = null; };
        _window = created;
        created.Show();
    }

    private void Tick()
    {
        if (RingingSince is not { } since) return;
        if (DateTimeOffset.UtcNow - since >= Alarm.GivesUpAfter) { Stop(); return; }
        // Turning the volume down or muting doesn't silence it.
        SystemVolume.Loudest();
        if (_window is null && !_locked()) ShowWindow();
    }

    public void Dispose()
    {
        // Quitting while it rings: silence it and put the volume back right away.
        RingingSince = null;
        _tick.Stop();
        try { _player?.Stop(); } catch (Exception e) { Log.Error("Alarm sound didn't stop", e); }
        if (_saved is { } saved) SystemVolume.Restore(saved.Level, saved.Muted);
        _saved = null;
        _window?.Close();
        _ringing.Reset();
        _ringing.Dispose();
    }
}

public sealed class AlarmWindow : Window
{
    public event Action? StopRequested;

    public AlarmWindow(string owner)
    {
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = new SolidColorBrush(Color.FromArgb(0x8C, 0x08, 0x08, 0x0A));
        Topmost = true;
        ShowInTaskbar = false;
        ResizeMode = ResizeMode.NoResize;
        WindowState = WindowState.Maximized;
        Title = "Find my laptop";
        SetResourceReference(ForegroundProperty, "Text");
        SetResourceReference(FontFamilyProperty, "Display");
        var red = (Brush)Application.Current.FindResource("Red");

        var logo = ScreenMessageWindow.Logo();
        logo.Width = 44;
        logo.Height = 48;
        logo.HorizontalAlignment = HorizontalAlignment.Center;
        if (SystemParameters.ClientAreaAnimation) logo.BeginAnimation(OpacityProperty, new DoubleAnimation(1, 0.35, TimeSpan.FromSeconds(0.5)) { AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever });

        var label = new TextBlock { Foreground = red, FontSize = 12, FontWeight = FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 12, 0, 0) };
        Spaced.SetText(label, "FIND MY LAPTOP");
        var stop = new Button
        {
            Content = "STOP ALARM", Height = 48, Margin = new Thickness(0, 18, 0, 0), Background = red, Foreground = Brushes.White,
            BorderThickness = new Thickness(0), FontWeight = FontWeights.Bold, FontSize = 15, Cursor = System.Windows.Input.Cursors.Hand,
        };
        stop.Click += (_, _) => StopRequested?.Invoke();
        var body = new StackPanel { Width = 380 };
        body.Children.Add(logo);
        body.Children.Add(label);
        body.Children.Add(new TextBlock
        {
            Text = $"{owner} is looking for this laptop", FontSize = 24, FontWeight = FontWeights.Bold, TextWrapping = TextWrapping.Wrap,
            TextAlignment = TextAlignment.Center, Margin = new Thickness(0, 6, 0, 0),
        });
        body.Children.Add(stop);
        Content = new CutBorder
        {
            Cut = 14, BorderThickness = 1, Padding = new Thickness(28, 24, 28, 26), HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center, Background = new SolidColorBrush(Color.FromArgb(0xF5, 0x08, 0x08, 0x0A)),
            BorderBrush = red, Child = body,
        };
        Loaded += (_, _) => { Activate(); stop.Focus(); };
    }
}

/// <summary>The default speakers' volume, through the Windows Core Audio API.</summary>
internal static class SystemVolume
{
    private static Guid _context = Guid.Empty;

    public static (float Level, bool Muted)? Read()
    {
        try
        {
            var volume = Endpoint();
            Marshal.ThrowExceptionForHR(volume.GetMasterVolumeLevelScalar(out var level));
            Marshal.ThrowExceptionForHR(volume.GetMute(out var muted));
            return (level, muted);
        }
        catch (Exception e) { Log.Error("Couldn't read the volume", e); return null; }
    }

    public static void Loudest() => Restore(1f, false);

    public static bool SetLevel(float level)
    {
        try { return Endpoint().SetMasterVolumeLevelScalar(Math.Clamp(level, 0f, 1f), ref _context) >= 0; }
        catch (Exception e) { Log.Error("Couldn't change the volume", e); return false; }
    }

    public static bool SetMute(bool muted)
    {
        // S_FALSE (1) just means it was already like that.
        try { return Endpoint().SetMute(muted, ref _context) >= 0; }
        catch (Exception e) { Log.Error("Couldn't change the volume", e); return false; }
    }

    public static void Restore(float level, bool muted)
    {
        try
        {
            var volume = Endpoint();
            volume.SetMasterVolumeLevelScalar(Math.Clamp(level, 0f, 1f), ref _context);
            volume.SetMute(muted, ref _context);
        }
        catch (Exception e) { Log.Error("Couldn't change the volume", e); }
    }

    private static IAudioEndpointVolume Endpoint()
    {
        var enumerator = (IMMDeviceEnumerator)new MMDeviceEnumerator();
        Marshal.ThrowExceptionForHR(enumerator.GetDefaultAudioEndpoint(0 /* render */, 1 /* multimedia */, out var device));
        var iid = typeof(IAudioEndpointVolume).GUID;
        Marshal.ThrowExceptionForHR(device.Activate(ref iid, 23 /* CLSCTX_ALL */, IntPtr.Zero, out var volume));
        return (IAudioEndpointVolume)volume;
    }

    [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")]
    private class MMDeviceEnumerator;

    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDeviceEnumerator
    {
        [PreserveSig] int EnumAudioEndpoints(int dataFlow, int stateMask, out IntPtr devices);
        [PreserveSig] int GetDefaultAudioEndpoint(int dataFlow, int role, out IMMDevice device);
    }

    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDevice
    {
        [PreserveSig] int Activate(ref Guid iid, int clsCtx, IntPtr activationParams, [MarshalAs(UnmanagedType.IUnknown)] out object iface);
    }

    [ComImport, Guid("5CDF2C82-841E-4546-9722-0CF74078229A"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioEndpointVolume
    {
        [PreserveSig] int RegisterControlChangeNotify(IntPtr notify);
        [PreserveSig] int UnregisterControlChangeNotify(IntPtr notify);
        [PreserveSig] int GetChannelCount(out uint count);
        [PreserveSig] int SetMasterVolumeLevel(float db, ref Guid context);
        [PreserveSig] int SetMasterVolumeLevelScalar(float level, ref Guid context);
        [PreserveSig] int GetMasterVolumeLevel(out float db);
        [PreserveSig] int GetMasterVolumeLevelScalar(out float level);
        [PreserveSig] int SetChannelVolumeLevel(uint channel, float db, ref Guid context);
        [PreserveSig] int SetChannelVolumeLevelScalar(uint channel, float level, ref Guid context);
        [PreserveSig] int GetChannelVolumeLevel(uint channel, out float db);
        [PreserveSig] int GetChannelVolumeLevelScalar(uint channel, out float level);
        [PreserveSig] int SetMute([MarshalAs(UnmanagedType.Bool)] bool mute, ref Guid context);
        [PreserveSig] int GetMute([MarshalAs(UnmanagedType.Bool)] out bool mute);
    }
}
