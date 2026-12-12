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
    public const string IntroEnabled = "intro.enabled";
    public const string IntroSound = "intro.sound";
    public const string OutroEnabled = "outro.enabled";
    public const string CallEnabled = "call.enabled";
    public const string AutoLockIdle = "autolock.idle";   // minutes, absent = off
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
