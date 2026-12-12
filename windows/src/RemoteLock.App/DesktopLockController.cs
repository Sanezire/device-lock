using System.Windows.Media.Imaging;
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

    /// <param name="Unlocking">Set by the lock screen when the password was accepted, before it leaves.</param>
    /// <param name="OutroReady">Set by us once the unlock animation is up and covering the desktop.</param>
    private sealed record Session(IntPtr Desktop, IntPtr Process, int ProcessId, bool Test,
        EventWaitHandle Unlocking, EventWaitHandle OutroReady);

    private readonly PasswordService _passwords;
    private readonly Dispatcher _ui;
    private readonly Action _fallback;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private Session? _session;
    private OutroWindow? _outro;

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

            CancelOutro();
            PhoneMessage.Clear(_passwords.Store); // a note is for the lock it was sent to
            var session = await Task.Run(() => Start(testSeconds));
            if (session is null) return LockOutcome.Fail("The lock screen could not start.");
            _session = session;
            _escapeRecorded = false;
            ThreadPool.RegisterWaitForSingleObject(session.Unlocking, (_, timedOut) =>
            {
                if (!timedOut) _ = OnPasswordAcceptedAsync(session);
            }, null, -1, executeOnlyOnce: true);
            Publish(Status with { Locked = true });
            _ = WatchAsync(session);
            if (testSeconds > 0) _ = ReleaseAfterAsync(session, testSeconds + 10);
            return LockOutcome.Success;
        }
        finally { _gate.Release(); }
    }

    public async Task<LockOutcome> UnlockAsync(string? by = null)
    {
        await _gate.WaitAsync();
        try
        {
            if (_session is not { } session) return LockOutcome.Success;
            // Put the animation up on the normal desktop first, so it is what appears when we switch back.
            if (by is not null) await PrepareOutroAsync(by);
            if (!Native.SwitchToDefault())
            {
                CancelOutro();
                return LockOutcome.Fail("Windows is showing its own security screen. Sign in on the laptop.");
            }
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
        var unlocking = new EventWaitHandle(false, EventResetMode.ManualReset, $@"Local\{name}-unlocking");
        var outroReady = new EventWaitHandle(false, EventResetMode.ManualReset, $@"Local\{name}-outro");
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
            if (shown) return new Session(desktop, process, id, testSeconds > 0, unlocking, outroReady);
        }
        catch (Exception e) { Log.Error("Lock screen failed to start", e); }

        if (process != IntPtr.Zero)
        {
            Native.TerminateProcess(process, 1);
            Native.CloseHandle(process);
        }
        if (desktop != IntPtr.Zero) Native.CloseDesktop(desktop);
        unlocking.Dispose();
        outroReady.Dispose();
        return null;
    }

    private async Task OnPasswordAcceptedAsync(Session session)
    {
        Record(ActivityKinds.Unlocked, session.Test ? "Test lock ended" : "Unlocked with password",
            session.Test ? null : "On the laptop");
        try { await PrepareOutroAsync(session.Test ? "TEST LOCK ENDED" : "UNLOCKED WITH PASSWORD"); }
        finally
        {
            // The lock screen waits for this (briefly) before it switches back to the normal desktop.
            try { session.OutroReady.Set(); } catch (ObjectDisposedException) { }
        }
    }

    /// <summary>Shows the unlock animation, still covered, on the normal desktop. Never waits more than a second.</summary>
    private async Task PrepareOutroAsync(string by)
    {
        try
        {
            var look = LockAppearance.Load(_passwords.Store);
            if (!look.Outro) return;
            var shown = _ui.InvokeAsync(async () =>
            {
                _outro?.Close();
                var window = new OutroWindow(look, by);
                window.Closed += (_, _) => { if (_outro == window) _outro = null; };
                _outro = window;
                await window.ShowCoveringAsync();
            }).Task.Unwrap();
            await Task.WhenAny(shown, Task.Delay(1000));
        }
        catch (Exception e) { Log.Error("Unlock animation failed", e); }
    }

    private void CancelOutro() => _ui.BeginInvoke(() => _outro?.Close());

    public bool OutroShowing => _outro is not null;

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
                if (Native.WaitForSingleObject(session.Process, 0) != 0)
                {
                    KeepOnLockDesktop(session);
                    continue;
                }

                Native.GetExitCodeProcess(session.Process, out var code);
                _session = null;
                await Native.ReturnToDefaultAsync();
                Close(session);
                if (code != UnlockedByUser)
                {
                    CancelOutro();
                    Log.Error($"Lock screen ended unexpectedly (code {code}); locking Windows instead.");
                    Record(ActivityKinds.Alert, "Lock screen closed unexpectedly", "Windows lock used instead");
                    _fallback();
                }
                Publish(Status with { Locked = false });
                return;
            }
            finally { _gate.Release(); }
        }
    }

    private bool _escapeRecorded;

    /// <summary>
    /// Windows can move input back to the normal desktop while we are locked, for example when Task Manager
    /// is chosen from the Ctrl+Alt+Del screen. Unless the lock screen is leaving (password accepted) or
    /// Windows' own lock is up, move it straight back.
    /// </summary>
    private void KeepOnLockDesktop(Session session)
    {
        if (Status.WindowsLocked || session.Unlocking.WaitOne(0)) return;
        if (Native.InputDesktopName() != Native.DefaultDesktop) return;
        if (!Native.SwitchDesktop(session.Desktop)) return;
        Log.Info("Input left the lock screen; switched it back");
        if (_escapeRecorded) return;
        _escapeRecorded = true;
        Record(ActivityKinds.Alert, "Blocked leaving the lock screen", "Switched back from the normal desktop");
    }

    private async Task ReleaseAfterAsync(Session session, int seconds)
    {
        await Task.Delay(TimeSpan.FromSeconds(seconds));
        if (_session != session) return;
        if ((await UnlockAsync("TEST LOCK ENDED")).Ok) Record(ActivityKinds.Unlocked, "Test lock ended");
    }

    private async void OnSessionSwitch(object sender, SessionSwitchEventArgs e)
    {
        try
        {
            if (e.Reason == SessionSwitchReason.SessionLock) Publish(Status with { WindowsLocked = true });
            if (e.Reason != SessionSwitchReason.SessionUnlock) return;
            Publish(Status with { WindowsLocked = false });
            // The owner just proved who they are to Windows, so release our lock too (recovery path).
            var wasLocked = _session is not null;
            var ok = false;
            for (var i = 0; i < 10 && !(ok = (await UnlockAsync()).Ok); i++) await Task.Delay(500);
            if (ok && wasLocked) Record(ActivityKinds.Unlocked, "Unlocked by Windows sign-in", "Windows + L recovery");
        }
        catch (Exception error) { Log.Error("Session switch handling failed", error); }
    }

    private void Publish(LockStatus status)
    {
        if (status == Status) return;
        if (Status.Locked && !status.Locked)
            try { PhoneMessage.Clear(_passwords.Store); } catch (Exception e) { Log.Error("Phone message not cleared", e); }
        Status = status;
        _ui.BeginInvoke(() => Native.KeepAwake(status.Locked));
        StatusChanged?.Invoke(status);
    }

    private void Record(string kind, string text, string? detail = null) =>
        ActivityLog.Record(_passwords.Store, kind, text, detail);

    private static void Close(Session session)
    {
        Native.CloseHandle(session.Process);
        Native.CloseDesktop(session.Desktop);
        session.Unlocking.Dispose();
        session.OutroReady.Dispose();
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
