using RemoteLock.Core;

sealed class FakeAlarm : IAlarm
{
    public DateTimeOffset? RingingSince { get; private set; }
    public string? From { get; private set; }
    public event Action? Changed;
    public string? Start(string from) { From = from; RingingSince = DateTimeOffset.UtcNow; Changed?.Invoke(); return null; }
    public void Stop() { if (RingingSince is null) return; RingingSince = null; Changed?.Invoke(); }
}
