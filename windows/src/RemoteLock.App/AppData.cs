using System.Security.Cryptography;
using Microsoft.Win32;
using RemoteLock.Data;
using RemoteLock.Server;

namespace RemoteLock.App;

/// <summary>The name people see. Internal names (data folder, exe, startup entry) stay "RemoteLock" so settings carry over.</summary>
public static class AppInfo
{
    public const string Name = "Iraac's Lock";
}

public static class AppData
{
    public static string Folder =>
        Environment.GetEnvironmentVariable("REMOTELOCK_DATA") is { Length: > 0 } custom
            ? custom
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "RemoteLock");

    public static SqliteStore OpenStore() => new(Path.Combine(Folder, "remotelock.db"));
}

public static class Log
{
    public static void Info(string message) => Error(message);

    public static void Error(string message, Exception? error = null)
    {
        try
        {
            var path = Path.Combine(AppData.Folder, "remotelock.log");
            Directory.CreateDirectory(AppData.Folder);
            if (new FileInfo(path) is { Exists: true, Length: > 1_000_000 }) File.Delete(path);
            File.AppendAllText(path, $"{DateTime.Now:u} {message} {error}{Environment.NewLine}");
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}

/// <summary>Ties the TLS private key to this Windows account.</summary>
public sealed class DpapiProtector : ISecretProtector
{
    public byte[] Protect(byte[] data) => ProtectedData.Protect(data, null, DataProtectionScope.CurrentUser);
    public byte[] Unprotect(byte[] data) => ProtectedData.Unprotect(data, null, DataProtectionScope.CurrentUser);
}

/// <summary>Per-user "run at sign-in" entry; no administrator rights needed.</summary>
public static class Startup
{
    private const string Key = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string Name = "RemoteLock";

    public static bool IsEnabled
    {
        get
        {
            using var run = Registry.CurrentUser.OpenSubKey(Key);
            return run?.GetValue(Name) is not null;
        }
    }

    public static void Set(bool enabled)
    {
        using var run = Registry.CurrentUser.CreateSubKey(Key);
        if (enabled) run.SetValue(Name, $"\"{Environment.ProcessPath}\" --background");
        else run.DeleteValue(Name, throwOnMissingValue: false);
    }
}
