namespace RemoteLock.Core;

/// <param name="Kind">locked, unlocked, failed, call or alert: decides the marker the phone draws.</param>
/// <param name="Count">How many times it happened in a row (wrong passwords are grouped).</param>
public sealed record ActivityEntry(long Id, DateTimeOffset At, string Kind, string Text, string? Detail, int Count = 1);

public static class ActivityKinds
{
    public const string Locked = "locked";
    public const string Unlocked = "unlocked";
    public const string Failed = "failed";
    public const string Call = "call";
    public const string Alert = "alert";
}

/// <summary>What happened to the laptop, newest first, shown on the phone's Activity screen.</summary>
public static class ActivityLog
{
    public const int Keep = 500;
    private static readonly TimeSpan GroupWithin = TimeSpan.FromMinutes(10);

    public static void Record(IStore store, string kind, string text, string? detail = null, DateTimeOffset? at = null)
    {
        var now = at ?? DateTimeOffset.UtcNow;
        try
        {
            // Wrong passwords in a row become one "Wrong password, 3 tries" line.
            if (kind == ActivityKinds.Failed && store.ListActivity(1) is [var last] &&
                last.Kind == kind && last.Text == text && now - last.At < GroupWithin)
            {
                store.UpdateActivity(last with { At = now, Count = last.Count + 1 });
                return;
            }
            store.AddActivity(new ActivityEntry(0, now, kind, text, detail));
        }
        catch (Exception) { /* history is best-effort and never blocks locking */ }
    }
}

/// <summary>A note from the paired phone, shown on the lock screen until cleared or the laptop unlocks.</summary>
public static class PhoneMessage
{
    public const int MaxLength = 140;

    public static string? Read(IStore store) => store.GetSetting(SettingKeys.PhoneMessage);

    public static DateTimeOffset? Since(IStore store) =>
        DateTimeOffset.TryParse(store.GetSetting(SettingKeys.PhoneMessageAt), System.Globalization.CultureInfo.InvariantCulture,
            System.Globalization.DateTimeStyles.None, out var at) ? at : null;

    /// <returns>An error to show, or null.</returns>
    public static string? Show(IStore store, string? text)
    {
        text = text?.Trim().ReplaceLineEndings(" ");
        if (string.IsNullOrEmpty(text)) return "Type a message first.";
        if (text.Length > MaxLength) return $"Keep the message to {MaxLength} characters.";
        store.SetSetting(SettingKeys.PhoneMessage, text);
        store.SetSetting(SettingKeys.PhoneMessageAt, DateTimeOffset.UtcNow.ToString("O", System.Globalization.CultureInfo.InvariantCulture));
        return null;
    }

    public static void Clear(IStore store)
    {
        store.SetSetting(SettingKeys.PhoneMessage, null);
        store.SetSetting(SettingKeys.PhoneMessageAt, null);
    }
}
