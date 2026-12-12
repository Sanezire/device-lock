using System.Runtime.InteropServices;
using RemoteLock.Core;
using Windows.Graphics.Imaging;
using Windows.Media.Control;
using Windows.Storage.Streams;

namespace RemoteLock.App;

/// <summary>Whatever is playing (through the Windows media controls) and the main volume, for the phone.</summary>
public sealed class MediaControl : IMedia
{
    private GlobalSystemMediaTransportControlsSessionManager? _manager;
    private (string Id, string? Jpeg)? _cover;

    private async Task<GlobalSystemMediaTransportControlsSession?> SessionAsync()
    {
        try
        {
            _manager ??= await GlobalSystemMediaTransportControlsSessionManager.RequestAsync();
            return _manager.GetCurrentSession();
        }
        catch (Exception e) { Log.Error("Media controls unavailable", e); return null; }
    }

    public async Task<MediaState> ReadAsync(string? knownCover)
    {
        var volume = SystemVolume.Read();
        var level = (int)Math.Round((volume?.Level ?? 0) * 100);
        var muted = volume?.Muted ?? false;
        var session = await SessionAsync();
        if (session is null) return new MediaState(null, null, null, false, false, false, level, muted);
        try
        {
            var info = session.GetPlaybackInfo();
            var properties = await session.TryGetMediaPropertiesAsync();
            var title = properties?.Title is { Length: > 0 } t ? t : null;
            var artist = properties?.Artist is { Length: > 0 } a ? a : properties?.AlbumArtist is { Length: > 0 } aa ? aa : null;
            string? coverId = null, cover = null;
            if (properties?.Thumbnail is { } thumbnail && title is not null)
            {
                coverId = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(
                    System.Text.Encoding.UTF8.GetBytes($"{session.SourceAppUserModelId}|{title}|{artist}")))[..16];
                if (_cover?.Id != coverId) _cover = (coverId, await CoverAsync(thumbnail));
                if (_cover?.Jpeg is null) coverId = null;
                else if (knownCover != coverId) cover = _cover.Value.Jpeg;
            }
            return new MediaState(AppName(session.SourceAppUserModelId), title, artist,
                info.PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing,
                info.Controls.IsPreviousEnabled, info.Controls.IsNextEnabled, level, muted, coverId, cover);
        }
        catch (Exception e)
        {
            Log.Error("Couldn't read what's playing", e);
            return new MediaState(null, null, null, false, false, false, level, muted);
        }
    }

    public async Task<string?> ControlAsync(string action)
    {
        var session = await SessionAsync();
        if (session is null)
        {
            // Nothing in the media controls: the play/pause key may still wake the last player.
            if (action != "toggle") return "Nothing is playing on the laptop.";
            PressMediaKey(0xB3);
            return null;
        }
        try
        {
            var done = action switch
            {
                "next" => await session.TrySkipNextAsync(),
                "previous" => await session.TrySkipPreviousAsync(),
                _ => await session.TryTogglePlayPauseAsync(),
            };
            return done ? null : "The app that's playing didn't accept that.";
        }
        catch (Exception e)
        {
            Log.Error("Media command failed", e);
            return "The app that's playing didn't accept that.";
        }
    }

    public string? SetVolume(MediaVolume change)
    {
        var current = SystemVolume.Read();
        if (current is null) return "The laptop's volume couldn't be read.";
        var level = change.Level is { } l ? l : (int)Math.Round(current.Value.Level * 100) + (change.Change ?? 0);
        if ((change.Level is not null || change.Change is not null) && !SystemVolume.SetLevel(Math.Clamp(level, 0, 100) / 100f))
            return "The laptop's volume couldn't be changed.";
        // Turning it up from the phone also unmutes, like the volume keys do.
        var mute = change.Mute ?? (change.Change > 0 ? false : null);
        if (mute is { } m && !SystemVolume.SetMute(m)) return "The laptop's volume couldn't be changed.";
        return null;
    }

    private static async Task<string?> CoverAsync(IRandomAccessStreamReference thumbnail)
    {
        try
        {
            using var source = await thumbnail.OpenReadAsync();
            var decoder = await BitmapDecoder.CreateAsync(source);
            using var bitmap = await decoder.GetSoftwareBitmapAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Ignore);
            using var output = new InMemoryRandomAccessStream();
            var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.JpegEncoderId, output);
            encoder.SetSoftwareBitmap(bitmap);
            var scale = Math.Min(1.0, 200.0 / Math.Max(decoder.PixelWidth, decoder.PixelHeight));
            encoder.BitmapTransform.ScaledWidth = (uint)Math.Max(1, decoder.PixelWidth * scale);
            encoder.BitmapTransform.ScaledHeight = (uint)Math.Max(1, decoder.PixelHeight * scale);
            encoder.BitmapTransform.InterpolationMode = BitmapInterpolationMode.Fant;
            await encoder.FlushAsync();
            using var reader = new DataReader(output.GetInputStreamAt(0));
            var size = (uint)output.Size;
            await reader.LoadAsync(size);
            var bytes = new byte[size];
            reader.ReadBytes(bytes);
            return Convert.ToBase64String(bytes);
        }
        catch (Exception e)
        {
            Log.Error("Couldn't read the cover", e);
            return null;
        }
    }

    private static string AppName(string id)
    {
        var plain = id.Split('!')[0];
        if (plain.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) plain = plain[..^4];
        plain = plain.Split('\\', '/').Last();
        return plain.ToLowerInvariant() switch
        {
            "chrome" => "Chrome",
            "msedge" => "Edge",
            "firefox" or "308046b0af4a39cb" => "Firefox",
            "spotify" => "Spotify",
            "vlc" => "VLC",
            _ when plain.Contains("ZuneMusic", StringComparison.OrdinalIgnoreCase) => "Media Player",
            _ when plain.Contains("Spotify", StringComparison.OrdinalIgnoreCase) => "Spotify",
            _ => plain.Length > 0 ? plain : "An app",
        };
    }

    private static void PressMediaKey(byte key)
    {
        keybd_event(key, 0, 1 /* extended */, IntPtr.Zero);
        keybd_event(key, 0, 1 | 2 /* key up */, IntPtr.Zero);
    }

    [DllImport("user32.dll")]
    private static extern void keybd_event(byte key, byte scan, uint flags, IntPtr extra);
}
