using System.Text.RegularExpressions;

namespace RemoteLock.Core;

public static class SettingDefaults
{
    public const string Owner = "Iraac";
    public const int OutroTextMax = 40;
    /// <summary>The unlock overlay's line when none is set.</summary>
    public static string Welcome(string owner) => $"Welcome back, {owner}";
    public const string Message = "This laptop is locked.";
    public const string Background = "#060607";
    public static readonly string[] Backgrounds = ["#060607", "#3B0710", "#1E1E24"];
    public static readonly int[] IdleChoices = [0, 5, 10, 15, 30];
    public static readonly string[] Corners = ["top-right", "top-left", "bottom-right", "bottom-left"];

    public static string Corner(IStore store) =>
        store.GetSetting(SettingKeys.IndicatorCorner) is { } c && Corners.Contains(c) ? c : Corners[0];
}

/// <summary>The settings a paired phone can see and change. Password and pairing stay laptop-only.</summary>
public sealed record LaptopSettings(
    string OwnerName, string Message, string Background, bool HasPicture,
    bool Intro, bool Outro, bool Sound, bool? StartWithWindows, string Network, IReadOnlyList<PhoneView> Phones,
    bool Call = true, int AutoLockMinutes = 0, string? AutoLockAt = null,
    string? PhoneMessage = null, DateTimeOffset? PhoneMessageAt = null,
    bool Control = true, string IndicatorCorner = "top-right", bool Photo = false, string? ScreenMessage = null,
    string? OutroText = null);

public sealed record PhoneView(string Id, string Name, bool Online, DateTimeOffset? LastSeen, bool You);

/// <summary>Only the fields that are set change.</summary>
public sealed record SettingsChange
{
    public string? OwnerName { get; init; }
    /// <summary>The unlock overlay's line; "" goes back to "Welcome back, name".</summary>
    public string? OutroText { get; init; }
    public string? Message { get; init; }
    public string? Background { get; init; }
    public bool? ClearPicture { get; init; }
    public bool? Intro { get; init; }
    public bool? Outro { get; init; }
    public bool? Sound { get; init; }
    public bool? StartWithWindows { get; init; }
    public bool? Call { get; init; }
    /// <summary>Remote control of the mouse and keyboard from the phone's screen view.</summary>
    public bool? Control { get; init; }
    /// <summary>A webcam photo on the third wrong password of a lock.</summary>
    public bool? Photo { get; init; }
    /// <summary>Where the "being viewed / controlled" chip sits on the laptop's screen.</summary>
    public string? IndicatorCorner { get; init; }
    /// <summary>0 turns idle locking off.</summary>
    public int? AutoLockMinutes { get; init; }
    /// <summary>"HH:mm", or "" to turn the daily lock off.</summary>
    public string? AutoLockAt { get; init; }
}

public interface ISettingsService
{
    /// <summary>Everything except the phone list, which the server fills in.</summary>
    LaptopSettings Read();
    /// <summary>Returns an error to show, or null when applied.</summary>
    string? Apply(SettingsChange change);
    event Action? Changed;
    void NotifyPhonesChanged();
}

/// <summary>Settings kept in the store; startup and network details come from the host.</summary>
public sealed partial class StoreSettingsService(
    IStore store, Func<bool>? readStartup = null, Action<bool>? writeStartup = null, Func<string>? network = null) : ISettingsService
{
    public event Action? Changed;

    public void NotifyPhonesChanged() => Changed?.Invoke();

    public LaptopSettings Read() => new(
        store.GetSetting(SettingKeys.OwnerName) ?? SettingDefaults.Owner,
        store.GetSetting(SettingKeys.LockMessage) ?? SettingDefaults.Message,
        store.GetSetting(SettingKeys.BackgroundColor) is { } c && Colour().IsMatch(c) && c != "#101A2B" ? c : SettingDefaults.Background,
        store.GetSetting(SettingKeys.BackgroundImage) is not null,
        store.GetSetting(SettingKeys.IntroEnabled) != "off",
        store.GetSetting(SettingKeys.OutroEnabled) != "off",
        store.GetSetting(SettingKeys.IntroSound) != "off",
        readStartup?.Invoke(),
        network?.Invoke() ?? "",
        [],
        store.GetSetting(SettingKeys.CallEnabled) != "off",
        AutoLock.IdleMinutes(store),
        AutoLock.DailyTime(store),
        Core.PhoneMessage.Read(store),
        Core.PhoneMessage.Since(store),
        store.GetSetting(SettingKeys.ControlEnabled) != "off",
        SettingDefaults.Corner(store),
        Photos.Enabled(store),
        store.GetSetting(SettingKeys.ScreenMessage),
        store.GetSetting(SettingKeys.OutroText));

    public string? Apply(SettingsChange change)
    {
        if (change.OwnerName is { } owner)
        {
            owner = owner.Trim();
            if (owner.Length > 24) return "Keep the name to 24 characters.";
            store.SetSetting(SettingKeys.OwnerName, owner.Length == 0 ? null : owner);
        }
        if (change.OutroText is { } welcome)
        {
            welcome = welcome.Trim().ReplaceLineEndings(" ");
            if (welcome.Length > SettingDefaults.OutroTextMax) return $"Keep the unlock message to {SettingDefaults.OutroTextMax} characters.";
            store.SetSetting(SettingKeys.OutroText, welcome.Length == 0 ? null : welcome);
        }
        if (change.Message is { } message)
        {
            message = message.Trim();
            if (message.Length > 140) return "Keep the message to 140 characters.";
            store.SetSetting(SettingKeys.LockMessage, message.Length == 0 ? null : message);
        }
        if (change.Background is { } background)
        {
            if (!Colour().IsMatch(background)) return "That isn't a colour like #060607.";
            store.SetSetting(SettingKeys.BackgroundColor, background.ToUpperInvariant());
        }
        if (change.AutoLockMinutes is { } minutes)
        {
            if (!SettingDefaults.IdleChoices.Contains(minutes)) return "Choose off, 5, 10, 15 or 30 minutes.";
            store.SetSetting(SettingKeys.AutoLockIdle, minutes == 0 ? null : minutes.ToString());
        }
        if (change.AutoLockAt is { } at)
        {
            at = at.Trim();
            if (at.Length > 0 && !AutoLock.IsTime(at)) return "Enter the time as HH:mm, for example 22:30.";
            store.SetSetting(SettingKeys.AutoLockAt, at.Length == 0 ? null : at);
        }
        if (change.IndicatorCorner is { } corner)
        {
            if (!SettingDefaults.Corners.Contains(corner)) return "Choose a corner of the screen.";
            store.SetSetting(SettingKeys.IndicatorCorner, corner == SettingDefaults.Corners[0] ? null : corner);
        }
        if (change.Photo is { } photo) store.SetSetting(SettingKeys.PhotoOnFailure, photo ? "on" : null);
        if (change.Control is { } control) store.SetSetting(SettingKeys.ControlEnabled, control ? null : "off");
        if (change.Call is { } call) store.SetSetting(SettingKeys.CallEnabled, call ? null : "off");
        if (change.ClearPicture == true) store.SetSetting(SettingKeys.BackgroundImage, null);
        if (change.Intro is { } intro) store.SetSetting(SettingKeys.IntroEnabled, intro ? null : "off");
        if (change.Outro is { } outro) store.SetSetting(SettingKeys.OutroEnabled, outro ? null : "off");
        if (change.Sound is { } sound) store.SetSetting(SettingKeys.IntroSound, sound ? null : "off");
        if (change.StartWithWindows is { } startup)
        {
            if (writeStartup is null) return "This laptop can't change its startup setting.";
            writeStartup(startup);
        }
        Changed?.Invoke();
        return null;
    }

    [GeneratedRegex("^#[0-9A-Fa-f]{6}$")]
    private static partial Regex Colour();
}
