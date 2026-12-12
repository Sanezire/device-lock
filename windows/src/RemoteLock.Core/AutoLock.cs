using System.Globalization;

namespace RemoteLock.Core;

/// <summary>When the laptop should lock by itself: after being idle, or at a set time each day.</summary>
public static class AutoLock
{
    public static int IdleMinutes(IStore store) =>
        int.TryParse(store.GetSetting(SettingKeys.AutoLockIdle), out var m) && SettingDefaults.IdleChoices.Contains(m) ? m : 0;

    public static string? DailyTime(IStore store) => store.GetSetting(SettingKeys.AutoLockAt) is { } t && IsTime(t) ? t : null;

    public static bool IsTime(string text) =>
        text.Length == 5 && TimeOnly.TryParseExact(text, "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out _);

    /// <summary>Why <see cref="ShouldLock"/> locked, for the activity history.</summary>
    public static string Reason(IStore store, TimeSpan idle) =>
        IdleMinutes(store) is > 0 and var m && idle >= TimeSpan.FromMinutes(m)
            ? $"Idle for {m} minutes" : $"Daily lock at {DailyTime(store)}";

    /// <summary>
    /// Decides whether to lock now. <paramref name="lastDaily"/> is the day the daily lock last fired, so it fires
    /// once a day, within two minutes after the set time (a laptop asleep at that time doesn't lock on waking).
    /// </summary>
    public static bool ShouldLock(IStore store, TimeSpan idle, DateTime now, ref DateOnly lastDaily)
    {
        var minutes = IdleMinutes(store);
        if (minutes > 0 && idle >= TimeSpan.FromMinutes(minutes)) return true;
        if (DailyTime(store) is not { } text) return false;
        var at = TimeOnly.ParseExact(text, "HH:mm", CultureInfo.InvariantCulture).ToTimeSpan();
        var today = DateOnly.FromDateTime(now);
        if (lastDaily == today || now.TimeOfDay < at || now.TimeOfDay >= at + TimeSpan.FromMinutes(2)) return false;
        lastDaily = today;
        return true;
    }
}
