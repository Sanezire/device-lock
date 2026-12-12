using RemoteLock.Core;

sealed class FakeMedia : IMedia
{
    public bool Playing = true;
    public int Volume = 40;
    public bool Muted;
    public List<string> Actions { get; } = [];

    public Task<MediaState> ReadAsync(string? knownCover) => Task.FromResult(new MediaState(
        "Spotify", "Midnight City", "M83", Playing, true, true, Volume, Muted, "c1", knownCover == "c1" ? null : "AAAA"));

    public Task<string?> ControlAsync(string action)
    {
        Actions.Add(action);
        if (action == "toggle") Playing = !Playing;
        return Task.FromResult<string?>(null);
    }

    public string? SetVolume(MediaVolume change)
    {
        if (change.Level is { } level) Volume = level;
        if (change.Change is { } delta) Volume = Math.Clamp(Volume + delta, 0, 100);
        if (change.Mute is { } mute) Muted = mute;
        return null;
    }
}
