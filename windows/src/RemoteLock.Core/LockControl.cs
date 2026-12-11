namespace RemoteLock.Core;

/// <param name="Locked">The RemoteLock lock screen is showing.</param>
/// <param name="WindowsLocked">Windows' own sign-in screen is showing; RemoteLock cannot open it.</param>
public sealed record LockStatus(bool Locked, bool WindowsLocked);

public sealed record LockOutcome(bool Ok, string? Error = null)
{
    public static readonly LockOutcome Success = new(true);
    public static LockOutcome Fail(string error) => new(false, error);
}

public interface ILockController
{
    LockStatus Status { get; }
    event Action<LockStatus>? StatusChanged;
    Task<LockOutcome> LockAsync();
    /// <param name="by">Shown on the unlock animation, such as the phone's name. Null plays none.</param>
    Task<LockOutcome> UnlockAsync(string? by = null);
}

/// <summary>Lock state without any UI, for tests and the headless development host.</summary>
public sealed class SimulatedLockController(bool locked = true) : ILockController
{
    public LockStatus Status { get; private set; } = new(locked, false);
    public event Action<LockStatus>? StatusChanged;

    public Task<LockOutcome> LockAsync() => Set(Status with { Locked = true });

    public Task<LockOutcome> UnlockAsync(string? by = null) => Status.WindowsLocked
        ? Task.FromResult(LockOutcome.Fail("Windows is locked. Sign in on the laptop."))
        : Set(Status with { Locked = false });

    public void SetWindowsLocked(bool value) => _ = Set(Status with { WindowsLocked = value });

    private Task<LockOutcome> Set(LockStatus next)
    {
        if (next != Status) { Status = next; StatusChanged?.Invoke(next); }
        return Task.FromResult(LockOutcome.Success);
    }
}
