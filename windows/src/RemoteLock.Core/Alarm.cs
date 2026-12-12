namespace RemoteLock.Core;

/// <summary>The "find my laptop" alarm: loud until stopped, or until it gives up by itself.</summary>
public interface IAlarm
{
    DateTimeOffset? RingingSince { get; }
    /// <summary>Returns why it couldn't start, or null.</summary>
    string? Start(string from);
    void Stop();
    event Action? Changed;
}

public static class Alarm
{
    public static readonly TimeSpan GivesUpAfter = TimeSpan.FromMinutes(10);
}

public sealed record AlarmMessage(bool Ringing, DateTimeOffset? Since, string Type = "alarm");
