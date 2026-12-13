using System.Security.Cryptography;

namespace RemoteLock.Core;

// ---- Laptop status ----

/// <summary>Battery, network, time since start and free space, for the phone's status panel.</summary>
public sealed record LaptopStats(int? Battery, bool Charging, string? Network, long UptimeSeconds, long? DiskFree, long? DiskTotal);

public interface ILaptopInfo
{
    LaptopStats Read();
}

public sealed record StatsMessage(long Seq, LaptopStats Stats, string Type = "stats");

// ---- Screenshot ----

public sealed record Screenshot(byte[] Jpeg, int Width, int Height);

public interface IScreenshots
{
    /// <summary>Every screen joined into one picture; the laptop shows that it was taken.</summary>
    Task<Screenshot?> CaptureAsync();
}

public sealed record ScreenshotMessage(long Seq, string Jpeg, int Width, int Height, DateTimeOffset At, string Type = "screenshot");

// ---- Files from the laptop ----

public sealed record FileRequest(string? Root, string? Path);

public sealed record FileEntry(string Name, bool Folder, long Size, DateTimeOffset Modified);

public sealed record FileListMessage(long Seq, string Root, string Path, IReadOnlyList<FileEntry> Entries, bool More, string Type = "fileList");

public sealed record FileDownStart(long Seq, string Id, string Name, long Size, string Type = "fileDown");
public sealed record FileDataMessage(string Id, long Offset, string Data, string Type = "fileData");
public sealed record FileDoneMessage(string Id, string Sha256, string Type = "fileDone");

/// <summary>
/// Downloads, Desktop and Documents, and folders inside them; nothing outside. Shortcuts that point elsewhere
/// (links and junctions) are left out, so a path can't escape its folder.
/// </summary>
public sealed class LaptopFolders(IReadOnlyDictionary<string, string> roots)
{
    public const int MaxEntries = 500;
    public const long MaxBytes = IncomingFiles.MaxBytes;
    public const int ChunkBytes = 128 * 1024;

    public IReadOnlyDictionary<string, string> Roots { get; } = roots;

    /// <summary>The real path for (root, relative path), or null if it isn't inside the root.</summary>
    public string? Resolve(FileRequest? request)
    {
        if (request?.Root is null || !Roots.TryGetValue(request.Root, out var root)) return null;
        var relative = (request.Path ?? "").Replace('\\', '/').Trim('/');
        var parts = relative.Length == 0 ? [] : relative.Split('/');
        if (parts.Any(p => p.Length == 0 || p == "." || p == ".." || p.Contains(':'))) return null;
        try
        {
            var rootFull = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar);
            var current = rootFull;
            foreach (var part in parts)
            {
                current = Path.Combine(current, part);
                if (!File.Exists(current) && !Directory.Exists(current)) return null;
                if (File.GetAttributes(current).HasFlag(FileAttributes.ReparsePoint)) return null;
            }
            var full = Path.GetFullPath(current);
            return full == rootFull || full.StartsWith(rootFull + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) ? full : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return null;
        }
    }

    public (IReadOnlyList<FileEntry> Entries, bool More)? List(FileRequest? request)
    {
        var folder = Resolve(request);
        if (folder is null || !Directory.Exists(folder)) return null;
        try
        {
            var entries = new List<FileEntry>();
            foreach (var path in Directory.EnumerateFileSystemEntries(folder))
            {
                try
                {
                    var attributes = File.GetAttributes(path);
                    if (attributes.HasFlag(FileAttributes.Hidden) || attributes.HasFlag(FileAttributes.System) ||
                        attributes.HasFlag(FileAttributes.ReparsePoint)) continue;
                    var name = Path.GetFileName(path);
                    if (name.EndsWith(IncomingFiles.PartExtension, StringComparison.OrdinalIgnoreCase)) continue;
                    var folderEntry = attributes.HasFlag(FileAttributes.Directory);
                    var info = folderEntry ? (FileSystemInfo)new DirectoryInfo(path) : new FileInfo(path);
                    entries.Add(new FileEntry(name, folderEntry, folderEntry ? 0 : ((FileInfo)info).Length, info.LastWriteTimeUtc));
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            }
            var sorted = entries.OrderByDescending(e => e.Folder).ThenBy(e => e.Name, StringComparer.OrdinalIgnoreCase).ToList();
            return (sorted.Take(MaxEntries).ToList(), sorted.Count > MaxEntries);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>Streams the file in pieces; returns its SHA-256, or null if it couldn't be read.</summary>
    public static async Task<string?> StreamAsync(string path, Func<long, byte[], int, Task> send, CancellationToken cancel)
    {
        try
        {
            await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete,
                ChunkBytes, FileOptions.Asynchronous | FileOptions.SequentialScan);
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            var buffer = new byte[ChunkBytes];
            long offset = 0;
            while (true)
            {
                var read = 0;
                while (read < buffer.Length)
                {
                    var n = await stream.ReadAsync(buffer.AsMemory(read), cancel);
                    if (n == 0) break;
                    read += n;
                }
                if (read == 0) break;
                hash.AppendData(buffer, 0, read);
                await send(offset, buffer, read);
                offset += read;
                if (read < buffer.Length) break;
            }
            return Convert.ToHexStringLower(hash.GetHashAndReset());
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }
}
