namespace RemoteLock.Core;

/// <summary>What's playing on the laptop, and its main volume.</summary>
public sealed record MediaState(
    string? App, string? Title, string? Artist, bool Playing, bool CanPrevious, bool CanNext,
    int Volume, bool Muted, string? CoverId = null, string? Cover = null);

public sealed record MediaVolume(int? Level, int? Change, bool? Mute);

public sealed record MediaMessage(long Seq, MediaState Media, string Type = "media");

public interface IMedia
{
    /// <param name="knownCover">The cover the phone already has; it isn't sent again.</param>
    Task<MediaState> ReadAsync(string? knownCover);
    /// <summary>toggle, next or previous. Returns why it couldn't, or null.</summary>
    Task<string?> ControlAsync(string action);
    string? SetVolume(MediaVolume change);
}

public static class MediaActions
{
    public static readonly string[] All = ["toggle", "next", "previous"];
}
