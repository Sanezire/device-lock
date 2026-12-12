using System.Collections.Concurrent;

namespace RemoteLock.Core;

public sealed record PairedDevice(string Id, string Name, string PublicKey, DateTimeOffset PairedAt, DateTimeOffset? LastSeen);

public interface IStore
{
    string? GetSetting(string key);
    void SetSetting(string key, string? value);
    void AddDevice(PairedDevice device);
    PairedDevice? GetDevice(string id);
    IReadOnlyList<PairedDevice> ListDevices();
    void RemoveDevice(string id);
    void TouchDevice(string id, DateTimeOffset seen);
    /// <summary>Adds an event and keeps only the newest <see cref="ActivityLog.Keep"/>.</summary>
    void AddActivity(ActivityEntry entry);
    void UpdateActivity(ActivityEntry entry);
    /// <summary>Newest first.</summary>
    IReadOnlyList<ActivityEntry> ListActivity(int limit);
}

public static class SettingKeys
{
    public const string LaptopId = "laptop.id";
    public const string PasswordHash = "password.hash";
    public const string RecoveryHash = "recovery.hash";
    public const string LockMessage = "lock.message";
    public const string BackgroundImage = "lock.background.image";
    public const string BackgroundColor = "lock.background.color";
    public const string OwnerName = "intro.name";
    public const string OutroText = "outro.text";
    public const string IntroEnabled = "intro.enabled";
    public const string IntroSound = "intro.sound";
    public const string OutroEnabled = "outro.enabled";
    public const string CallEnabled = "call.enabled";
    public const string ControlEnabled = "control.enabled";
    public const string PhotoOnFailure = "photo.enabled";   // "on" takes a webcam photo on the 3rd wrong password; absent = off
    public const string IndicatorCorner = "indicator.corner";   // top-right (default), top-left, bottom-right, bottom-left
    public const string AutoLockIdle = "autolock.idle";   // minutes, absent = off
    public const string PhoneMessage = "lock.phone-message";       // shown on the lock screen until cleared or unlocked
    public const string PhoneMessageAt = "lock.phone-message.at";
    public const string ScreenMessage = "screen.message";   // a kept message showing at the top of the unlocked screen
    public const string AutoLockAt = "autolock.at";       // "HH:mm" local time, absent = off
}

public static class StoreExtensions
{
    public static string LaptopId(this IStore store)
    {
        var id = store.GetSetting(SettingKeys.LaptopId);
        if (id is null) store.SetSetting(SettingKeys.LaptopId, id = Guid.NewGuid().ToString("N"));
        return id;
    }
}

/// <summary>Used by tests and the headless development host.</summary>
public sealed class MemoryStore : IStore
{
    private readonly ConcurrentDictionary<string, string> _settings = new();
    private readonly ConcurrentDictionary<string, PairedDevice> _devices = new();
    private readonly List<ActivityEntry> _activity = [];
    private long _nextActivity;

    public void AddActivity(ActivityEntry entry)
    {
        lock (_activity)
        {
            _activity.Insert(0, entry with { Id = ++_nextActivity });
            if (_activity.Count > ActivityLog.Keep) _activity.RemoveRange(ActivityLog.Keep, _activity.Count - ActivityLog.Keep);
        }
    }

    public void UpdateActivity(ActivityEntry entry)
    {
        lock (_activity)
        {
            var i = _activity.FindIndex(e => e.Id == entry.Id);
            if (i >= 0) _activity[i] = entry;
        }
    }

    public IReadOnlyList<ActivityEntry> ListActivity(int limit)
    {
        lock (_activity) return _activity.Take(limit).ToList();
    }

    public string? GetSetting(string key) => _settings.GetValueOrDefault(key);

    public void SetSetting(string key, string? value)
    {
        if (value is null) _settings.TryRemove(key, out _);
        else _settings[key] = value;
    }

    public void AddDevice(PairedDevice device) => _devices[device.Id] = device;
    public PairedDevice? GetDevice(string id) => _devices.GetValueOrDefault(id);
    public IReadOnlyList<PairedDevice> ListDevices() => _devices.Values.OrderBy(d => d.PairedAt).ToList();
    public void RemoveDevice(string id) => _devices.TryRemove(id, out _);

    public void TouchDevice(string id, DateTimeOffset seen)
    {
        if (_devices.TryGetValue(id, out var d)) _devices[id] = d with { LastSeen = seen };
    }
}
