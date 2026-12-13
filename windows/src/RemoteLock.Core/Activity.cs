namespace RemoteLock.Core;

/// <param name="Kind">locked, unlocked, failed, call or alert: decides the marker the phone draws.</param>
/// <param name="Count">How many times it happened in a row (wrong passwords are grouped).</param>
/// <param name="Photo">Id of the webcam photo taken for it (wrong passwords, when that setting is on).</param>
public sealed record ActivityEntry(long Id, DateTimeOffset At, string Kind, string Text, string? Detail, int Count = 1, string? Photo = null);

public static class ActivityKinds
{
    public const string Locked = "locked";
    public const string Unlocked = "unlocked";
    public const string Failed = "failed";
    public const string Call = "call";
    public const string Alert = "alert";
    public const string Message = "message";
    public const string File = "file";
    public const string Screenshot = "screenshot";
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

/// <summary>
/// The optional photo on a wrong password: kept encrypted on the laptop for 10 days, read by the paired phone only.
/// </summary>
public interface IPhotoStore
{
    /// <returns>The JPEG, or null if it's gone or the id isn't valid.</returns>
    byte[]? Read(string id);
    void Delete(string id);
}

public static class Photos
{
    public const int WrongTriesBeforePhoto = 3;
    public static readonly TimeSpan KeepFor = TimeSpan.FromDays(10);

    /// <summary>Ids are 32 lowercase hex characters, so they can never name another file.</summary>
    public static bool IsValidId(string? id) =>
        id is { Length: 32 } && id.All(c => c is >= '0' and <= '9' or >= 'a' and <= 'f');

    public static bool Enabled(IStore store) => store.GetSetting(SettingKeys.PhotoOnFailure) == "on";

    /// <summary>Puts a photo on the latest wrong-password entry.</summary>
    public static void Attach(IStore store, string id)
    {
        try
        {
            var latest = store.ListActivity(20).FirstOrDefault(e => e.Kind == ActivityKinds.Failed);
            if (latest is not null && latest.Photo is null) store.UpdateActivity(latest with { Photo = id });
        }
        catch (Exception) { /* best-effort */ }
    }

    /// <summary>Takes a deleted photo off its entry.</summary>
    public static void Detach(IStore store, string id)
    {
        foreach (var entry in store.ListActivity(ActivityLog.Keep).Where(e => e.Photo == id))
            store.UpdateActivity(entry with { Photo = null });
    }
}

/// <summary>A message from the phone shown at the top of the laptop's (unlocked) screen.</summary>
public interface IScreenMessages
{
    /// <param name="keep">Stays until closed on the laptop or cleared from the phone; otherwise 5 seconds.</param>
    /// <param name="onLockScreen">The laptop is locked: the text goes to the lock screen, so only play the sound.</param>
    void Show(string text, bool keep, bool sound, bool onLockScreen);
    void Clear();
}

/// <param name="Text">Up to 140 characters.</param>
public sealed record SendMessage(string? Text, bool Keep = false, bool Sound = true);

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
