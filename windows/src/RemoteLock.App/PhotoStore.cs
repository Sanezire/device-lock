using System.Security.Cryptography;
using RemoteLock.Core;
using Windows.Media.Capture;
using Windows.Media.MediaProperties;
using Windows.Storage.Streams;

namespace RemoteLock.App;

/// <summary>
/// Photos taken on a wrong password, kept as files encrypted to this Windows account (DPAPI) and deleted after
/// 10 days. Only the paired phone can read them, over its signed connection. Never uploaded anywhere else.
/// </summary>
public sealed class PhotoStore : IPhotoStore
{
    private static readonly byte[] Purpose = "RemoteLock wrong-password photo"u8.ToArray();
    private static string Folder => Path.Combine(AppData.Folder, "photos");

    public string Save(byte[] jpeg)
    {
        Directory.CreateDirectory(Folder);
        var id = Guid.NewGuid().ToString("N");
        File.WriteAllBytes(PathOf(id), ProtectedData.Protect(jpeg, Purpose, DataProtectionScope.CurrentUser));
        return id;
    }

    public byte[]? Read(string id)
    {
        if (!Photos.IsValidId(id) || !File.Exists(PathOf(id))) return null;
        try { return ProtectedData.Unprotect(File.ReadAllBytes(PathOf(id)), Purpose, DataProtectionScope.CurrentUser); }
        catch (CryptographicException) { return null; }
    }

    public void Delete(string id)
    {
        if (!Photos.IsValidId(id)) return;
        try { File.Delete(PathOf(id)); } catch (IOException) { }
    }

    /// <summary>Deletes photos older than 10 days and takes them off their activity entries.</summary>
    public void DeleteExpired(IStore store)
    {
        if (!Directory.Exists(Folder)) return;
        foreach (var file in Directory.GetFiles(Folder, "*.bin"))
        {
            if (File.GetLastWriteTimeUtc(file) > DateTime.UtcNow - Photos.KeepFor) continue;
            var id = Path.GetFileNameWithoutExtension(file);
            try { File.Delete(file); } catch (IOException) { continue; }
            try { Photos.Detach(store, id); } catch (Exception e) { Log.Error("Photo entry not updated", e); }
        }
    }

    private static string PathOf(string id) => Path.Combine(Folder, id + ".bin");

    /// <summary>Takes one still from the webcam. Returns null if the camera is busy, blocked or missing.</summary>
    public static async Task<byte[]?> CaptureAsync()
    {
        MediaCapture? capture = null;
        try
        {
            capture = new MediaCapture();
            await capture.InitializeAsync(new MediaCaptureInitializationSettings
            {
                StreamingCaptureMode = StreamingCaptureMode.Video,
                MemoryPreference = MediaCaptureMemoryPreference.Cpu,
            });
            await Task.Delay(800); // let the camera adjust its exposure, or the photo comes out dark
            using var stream = new InMemoryRandomAccessStream();
            await capture.CapturePhotoToStreamAsync(ImageEncodingProperties.CreateJpeg(), stream);
            using var reader = new DataReader(stream.GetInputStreamAt(0));
            var size = (uint)stream.Size;
            await reader.LoadAsync(size);
            var bytes = new byte[size];
            reader.ReadBytes(bytes);
            return bytes;
        }
        catch (Exception e)
        {
            Log.Error("Wrong-password photo not taken", e);
            return null;
        }
        finally { capture?.Dispose(); }
    }
}
