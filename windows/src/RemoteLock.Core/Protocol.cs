using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace RemoteLock.Core;

/// <summary>Wire protocol shared with the Android app. Keep in step with protocol/vectors.json.</summary>
public static class Protocol
{
    public const int Version = 1;
    public const string Path = "/ws";
    public const int DefaultPort = 47850;
    public const string ServiceType = "_remotelock._tcp";
    public const int MaxMessageBytes = 64 * 1024; // WebRTC offers are a few kilobytes

    public static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    public static string AuthPayload(string nonce, string fingerprint, string deviceId) =>
        $"remotelock/1|auth|{nonce}|{fingerprint}|{deviceId}";

    public static string PairPayload(string nonce, string fingerprint, string token, string publicKey) =>
        $"remotelock/1|pair|{nonce}|{fingerprint}|{token}|{publicKey}";

    public static string CommandPayload(string nonce, long seq, string command) =>
        $"remotelock/1|command|{nonce}|{seq}|{command}";

    /// <summary>A command with a body (JSON or an id): the signature covers the exact body text.</summary>
    public static string RequestPayload(string nonce, long seq, string command, string? body) =>
        body is null ? CommandPayload(nonce, seq, command) : $"{CommandPayload(nonce, seq, command)}|{body}";

    public static string PairingUri(string laptopId, string name, IEnumerable<string> hosts, int port, string fingerprint, string token)
    {
        var sb = new StringBuilder("remotelock://pair?v=").Append(Version);
        sb.Append("&id=").Append(Uri.EscapeDataString(laptopId));
        sb.Append("&n=").Append(Uri.EscapeDataString(name));
        sb.Append("&h=").Append(string.Join(",", hosts));
        sb.Append("&p=").Append(port);
        sb.Append("&fp=").Append(fingerprint);
        sb.Append("&t=").Append(token);
        return sb.ToString();
    }
}

/// <summary>Any message sent by the phone. Unused fields stay null.</summary>
public sealed record ClientMessage
{
    public string? Type { get; init; }
    public string? Token { get; init; }
    public string? DeviceId { get; init; }
    public string? DeviceName { get; init; }
    public string? PublicKey { get; init; }
    public string? Signature { get; init; }
    public string? Command { get; init; }
    public string? Body { get; init; }
    public long Seq { get; init; }
    // File pieces: their checksum was signed in fileStart, so the pieces themselves aren't signed.
    public string? Id { get; init; }
    public long Offset { get; init; }
    public string? Data { get; init; }
}

public sealed record ChallengeMessage(string Nonce, int V = Protocol.Version, string Type = "challenge");
public sealed record ReadyMessage(string DeviceId, string LaptopName, bool Locked, bool WindowsLocked,
    IReadOnlyList<string>? Hosts = null, IReadOnlyList<string>? Macs = null, string Type = "ready");
public sealed record StatusMessage(bool Locked, bool WindowsLocked, string Type = "status");
public sealed record ResultMessage(long Seq, bool Ok, string? Error, string Type = "result");
public sealed record ErrorMessage(string Code, string Message, string Type = "error");
public sealed record PongMessage(string Type = "pong");
public sealed record SettingsMessage(long Seq, LaptopSettings Settings, string Type = "settings");
public sealed record ActivityMessage(long Seq, IReadOnlyList<ActivityEntry> Entries, string Type = "activity");
public sealed record PhotoMessage(long Seq, string Id, string Data, string Type = "photo");
/// <summary>Pushed to connected phones when something new happens, for alerts.</summary>
public sealed record ActivityAddedMessage(ActivityEntry Entry, string Type = "activityAdded");
