using System.Windows.Threading;
using Microsoft.Win32;
using RemoteLock.Core;

namespace RemoteLock.App;

/// <summary>
/// Locks by moving input to a private Windows desktop that holds only the lock screen process, so there is
/// nothing to switch to. Every failure path returns to the normal desktop, falling back to the Windows lock.
/// </summary>
public sealed class DesktopLockController : ILockController, IDisposable
{
    public const int UnlockedByUser = 42;

    private sealed record Session(IntPtr Desktop, IntPtr Process, int ProcessId);

    private readonly PasswordService _passwords;
    private readonly Dispatcher _ui;
    private readonly Action _fallback;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private Session? _session;

    public DesktopLockController(PasswordService passwords, Dispatcher ui, Action? fallback = null)
    {
        _passwords = passwords;
        _ui = ui;
        _fallback = fallback ?? (() => Native.LockWorkStation());
        SystemEvents.SessionSwitch += OnSessionSwitch;
    }

    public LockStatus Status { get; private set; } = new(false, false);
    public event Action<LockStatus>? StatusChanged;

    public int? LockScreenProcessId => _session?.ProcessId;

    public Task<LockOutcome> LockAsync() => LockAsync(testSeconds: 0);

    /// <param name="testSeconds">Greater than zero releases the lock by itself after that long.</param>
    public async Task<LockOutcome> LockAsync(int testSeconds)
    {
        await _gate.WaitAsync();
        try
        {
            if (!_passwords.IsConfigured) return LockOutcome.Fail("Set a lock screen password on the laptop first.");
            if (Status.Locked) return LockOutcome.Success;
            if (Status.WindowsLocked) return LockOutcome.Fail("Windows is already locked.");

            if (LockAppearance.Load(_passwords.Store).Intro) await Task.Run(IntroBackdrop.Capture);
            var session = await Task.Run(() => Start(testSeconds));
            if (session is null) return LockOutcome.Fail("The lock screen could not start.");
            _session = session;
            Publish(Status with { Locked = true });
            _ = WatchAsync(session);
            if (testSeconds > 0) _ = ReleaseAfterAsync(session, testSeconds + 10);
            return LockOutcome.Success;
        }
        finally { _gate.Release(); }
    }

    public async Task<LockOutcome> UnlockAsync()
    {
        await _gate.WaitAsync();
        try
        {
            if (_session is not { } session) return LockOutcome.Success;
            if (!Native.SwitchToDefault())
                return LockOutcome.Fail("Windows is showing its own security screen. Sign in on the laptop.");
            _session = null;
            Native.TerminateProcess(session.Process, UnlockedByUser);
            Close(session);
            Publish(Status with { Locked = false });
            return LockOutcome.Success;
        }
        finally { _gate.Release(); }
    }

    private static Session? Start(int testSeconds)
    {
        var name = $"RemoteLock-{Guid.NewGuid():N}";
        IntPtr desktop = IntPtr.Zero, process = IntPtr.Zero;
        var shown = false;
        try
        {
            using var ready = new EventWaitHandle(false, EventResetMode.ManualReset, $@"Local\{name}");
            desktop = Native.CreateDesktop(name);
            (process, var id) = Native.StartOnDesktop(Environment.ProcessPath!,
                $"--lock-screen {name} {Environment.ProcessId} {testSeconds}", name);

            // Only switch once the lock screen says it is up, so a broken child never strands the user.
            for (var waited = 0; waited < 15_000; waited += 100)
            {
                if (ready.WaitOne(100))
                {
                    shown = Native.SwitchDesktop(desktop);
                    break;
                }
                if (Native.WaitForSingleObject(process, 0) == 0) break;
            }
            if (shown) return new Session(desktop, process, id);
        }
        catch (Exception e) { Log.Error("Lock screen failed to start", e); }

        if (process != IntPtr.Zero)
        {
            Native.TerminateProcess(process, 1);
            Native.CloseHandle(process);
        }
        if (desktop != IntPtr.Zero) Native.CloseDesktop(desktop);
        return null;
    }

    private async Task WatchAsync(Session session)
    {
        // A duplicate wait is safe: the handle is only closed by whoever clears _session.
        while (true)
        {
            await Task.Delay(200);
            await _gate.WaitAsync();
            try
            {
                if (_session != session) return;
                if (Native.WaitForSingleObject(session.Process, 0) != 0) continue;

                Native.GetExitCodeProcess(session.Process, out var code);
                _session = null;
                await Native.ReturnToDefaultAsync();
                Close(session);
                if (code != UnlockedByUser)
                {
                    Log.Error($"Lock screen ended unexpectedly (code {code}); locking Windows instead.");
                    _fallback();
                }
                Publish(Status with { Locked = false });
                return;
            }
            finally { _gate.Release(); }
        }
    }

    private async Task ReleaseAfterAsync(Session session, int seconds)
    {
        await Task.Delay(TimeSpan.FromSeconds(seconds));
        if (_session == session) await UnlockAsync();
    }

    private async void OnSessionSwitch(object sender, SessionSwitchEventArgs e)
    {
        try
        {
            if (e.Reason == SessionSwitchReason.SessionLock) Publish(Status with { WindowsLocked = true });
            if (e.Reason != SessionSwitchReason.SessionUnlock) return;
            Publish(Status with { WindowsLocked = false });
            // The owner just proved who they are to Windows, so release our lock too (recovery path).
            for (var i = 0; i < 10 && !(await UnlockAsync()).Ok; i++) await Task.Delay(500);
        }
        catch (Exception error) { Log.Error("Session switch handling failed", error); }
    }

    private void Publish(LockStatus status)
    {
        if (status == Status) return;
        Status = status;
        _ui.BeginInvoke(() => Native.KeepAwake(status.Locked));
        StatusChanged?.Invoke(status);
    }

    private static void Close(Session session)
    {
        Native.CloseHandle(session.Process);
        Native.CloseDesktop(session.Desktop);
    }

    public void Dispose()
    {
        SystemEvents.SessionSwitch -= OnSessionSwitch;
        // Exiting the app while locked is only possible during sign-out; leave input on the normal desktop.
        if (_session is { } session)
        {
            _session = null;
            Native.SwitchToDefault();
            Native.TerminateProcess(session.Process, UnlockedByUser);
            Close(session);
        }
    }
}
