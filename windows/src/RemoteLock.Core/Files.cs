using System.Security.Cryptography;

namespace RemoteLock.Core;

/// <summary>Where files from the phone are saved, and who is told about them.</summary>
public interface IFileInbox
{
    string Folder { get; }
    void Received(string path, long bytes, string from);
}

public sealed record FileStart(string? Id, string? Name, long Size, string? Sha256);
public sealed record FileAckMessage(string Id, long Received, string Type = "fileAck");
public sealed record FileErrorMessage(string Id, string Error, string Type = "fileError");

public static class IncomingFiles
{
    public const long MaxBytes = 500L * 1024 * 1024;
    public const int ChunkBytes = 40 * 1024;
    public const string PartExtension = ".iraacpart";
    private const long KeepFree = 256L * 1024 * 1024;
    private static readonly char[] Invalid = ['<', '>', ':', '"', '/', '\\', '|', '?', '*'];
    private static readonly HashSet<string> Reserved = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL", "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9",
    };

    public static bool IsValidId(string? id) => Photos.IsValidId(id);

    /// <summary>A name Windows accepts, with no folders in it.</summary>
    public static string SafeName(string? name)
    {
        var last = (name ?? "").Split('/', '\\').LastOrDefault() ?? "";
        var clean = new string(last.Select(c => c < 32 || Invalid.Contains(c) ? '_' : c).ToArray()).Trim().TrimEnd('.', ' ');
        if (clean.Length == 0 || clean.All(c => c == '.' || c == '_')) clean = "file";
        var stem = clean.Split('.')[0].TrimEnd();
        if (Reserved.Contains(stem)) clean = "_" + clean;
        if (clean.Length > 150)
        {
            var extension = Path.GetExtension(clean);
            if (extension.Length > 20) extension = "";
            clean = clean[..(150 - extension.Length)].TrimEnd('.', ' ') + extension;
        }
        return clean;
    }

    /// <summary>The name itself, or "name (1).ext", "name (2).ext"... if it's taken.</summary>
    public static string UniquePath(string folder, string name)
    {
        var path = Path.Combine(folder, name);
        if (!File.Exists(path) && !Directory.Exists(path)) return path;
        var stem = Path.GetFileNameWithoutExtension(name);
        var extension = Path.GetExtension(name);
        for (var n = 1; n < 1000; n++)
        {
            path = Path.Combine(folder, $"{stem} ({n}){extension}");
            if (!File.Exists(path) && !Directory.Exists(path)) return path;
        }
        return Path.Combine(folder, $"{stem} ({Guid.NewGuid():N}){extension}");
    }

    /// <summary>Removes unfinished files left behind if the app stopped mid-transfer.</summary>
    public static void CleanStale(string folder)
    {
        try
        {
            foreach (var part in Directory.EnumerateFiles(folder, "." + "*" + PartExtension))
                try { File.Delete(part); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    public static (IncomingFile? File, string? Error) Begin(string folder, FileStart? start)
    {
        if (start is null || !IsValidId(start.Id) || start.Sha256 is null || start.Sha256.Length != 64 ||
            !start.Sha256.All(Uri.IsHexDigit) || start.Size < 0)
            return (null, "The file details were invalid.");
        if (start.Size > MaxBytes) return (null, "Files can be up to 500 MB.");
        try
        {
            Directory.CreateDirectory(folder);
            var free = new DriveInfo(Path.GetPathRoot(Path.GetFullPath(folder))!).AvailableFreeSpace;
            if (free < start.Size + KeepFree) return (null, "The laptop doesn't have enough free space for this file.");
            return (new IncomingFile(folder, start.Id!, SafeName(start.Name), start.Size, start.Sha256.ToLowerInvariant()), null);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return (null, "The laptop couldn't save to its Downloads folder.");
        }
    }
}

/// <summary>A file arriving in pieces. It only gets its real name once it's complete and matches its checksum.</summary>
public sealed class IncomingFile : IDisposable
{
    private readonly string _folder;
    private readonly string _part;
    private readonly string _sha256;
    private readonly FileStream _stream;
    private readonly IncrementalHash _hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
    private bool _done;

    internal IncomingFile(string folder, string id, string name, long size, string sha256)
    {
        _folder = folder;
        Id = id;
        Name = name;
        Size = size;
        _sha256 = sha256;
        _part = Path.Combine(folder, $".{id}{IncomingFiles.PartExtension}");
        _stream = new FileStream(_part, FileMode.Create, FileAccess.Write, FileShare.None);
        if (OperatingSystem.IsWindows()) File.SetAttributes(_part, FileAttributes.Hidden);
    }

    public string Id { get; }
    public string Name { get; }
    public long Size { get; }
    public long Received { get; private set; }

    public string? Write(long offset, ReadOnlySpan<byte> data)
    {
        if (_done) return "That file has already finished.";
        if (offset != Received) return "Part of the file went missing. Send it again.";
        if (Received + data.Length > Size) return "The file was bigger than announced.";
        _stream.Write(data);
        _hash.AppendData(data);
        Received += data.Length;
        return null;
    }

    public (string? Path, string? Error) Finish()
    {
        if (_done) return (null, "That file has already finished.");
        if (Received != Size) return (null, "The file didn't arrive completely. Send it again.");
        _done = true;
        _stream.Dispose();
        if (Convert.ToHexStringLower(_hash.GetHashAndReset()) != _sha256)
        {
            Delete();
            return (null, "The file was damaged on the way. Send it again.");
        }
        for (var attempt = 0; ; attempt++)
        {
            var path = IncomingFiles.UniquePath(_folder, Name);
            try
            {
                File.Move(_part, path);
                if (OperatingSystem.IsWindows())
                {
                    File.SetAttributes(path, File.GetAttributes(path) & ~FileAttributes.Hidden);
                    // Marked as downloaded, so Windows still warns before running a program from it.
                    try { File.WriteAllText(path + ":Zone.Identifier", "[ZoneTransfer]\r\nZoneId=3\r\n"); }
                    catch (Exception e) when (e is IOException or UnauthorizedAccessException or NotSupportedException) { }
                }
                return (path, null);
            }
            catch (IOException) when (attempt < 5 && File.Exists(path)) { }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                Delete();
                return (null, "The laptop couldn't save the file.");
            }
        }
    }

    private void Delete()
    {
        try { File.Delete(_part); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    public void Dispose()
    {
        _hash.Dispose();
        if (_done) return;
        _done = true;
        _stream.Dispose();
        Delete();
    }
}
