using System.Security.Cryptography;
using System.Text;

namespace RemoteLock.Core;

/// <summary>Lock screen password plus a one-time-shown recovery code. Only salted hashes are stored.</summary>
public sealed class PasswordService(IStore store, int iterations = 600_000)
{
    public const int MinimumLength = 6;
    private const string CodeAlphabet = "ABCDEFGHJKLMNPQRSTUVWXYZ23456789";

    public IStore Store => store;

    public bool IsConfigured => store.GetSetting(SettingKeys.PasswordHash) is not null;

    /// <summary>Stores the password and returns a fresh recovery code.</summary>
    public string SetPassword(string password)
    {
        if (password.Length < MinimumLength)
            throw new ArgumentException($"Use at least {MinimumLength} characters.");
        var code = string.Join("-", Enumerable.Range(0, 4)
            .Select(_ => RandomNumberGenerator.GetString(CodeAlphabet, 5)));
        // Recovery first: if the second write never happens, the old password keeps working.
        store.SetSetting(SettingKeys.RecoveryHash, Hash(Normalize(code)));
        store.SetSetting(SettingKeys.PasswordHash, Hash(password));
        return code;
    }

    public bool Verify(string attempt) =>
        Matches(store.GetSetting(SettingKeys.PasswordHash), attempt) ||
        Matches(store.GetSetting(SettingKeys.RecoveryHash), Normalize(attempt));

    public void Clear()
    {
        store.SetSetting(SettingKeys.PasswordHash, null);
        store.SetSetting(SettingKeys.RecoveryHash, null);
    }

    private static string Normalize(string code) => code.Replace("-", "").Replace(" ", "").ToUpperInvariant();

    private string Hash(string secret)
    {
        var salt = RandomNumberGenerator.GetBytes(16);
        return $"{iterations}.{Base64Url.Encode(salt)}.{Base64Url.Encode(Derive(secret, salt, iterations))}";
    }

    private static bool Matches(string? stored, string attempt)
    {
        var parts = stored?.Split('.');
        if (parts is not { Length: 3 } || !int.TryParse(parts[0], out var rounds)) return false;
        return CryptographicOperations.FixedTimeEquals(
            Derive(attempt, Base64Url.Decode(parts[1]), rounds), Base64Url.Decode(parts[2]));
    }

    private static byte[] Derive(string secret, byte[] salt, int rounds) =>
        Rfc2898DeriveBytes.Pbkdf2(Encoding.UTF8.GetBytes(secret), salt, rounds, HashAlgorithmName.SHA256, 32);
}

/// <summary>Slows down guessing. Delays are capped so the owner is never shut out for good.</summary>
public sealed class AttemptThrottle(TimeProvider? clock = null)
{
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;
    private int _failures;
    private DateTimeOffset _blockedUntil;

    public TimeSpan RemainingDelay
    {
        get
        {
            var left = _blockedUntil - _clock.GetUtcNow();
            return left > TimeSpan.Zero ? left : TimeSpan.Zero;
        }
    }

    public void RecordFailure()
    {
        _failures++;
        // 5 s, 10 s, ... up to a minute; after 20 wrong tries, 5 minutes each (the owner still has the phone
        // and Windows sign-in, so this never locks them out).
        var delay = _failures >= 20 ? 300 : _failures >= 5 ? Math.Min(60, 5 * (_failures - 4)) : 0;
        if (delay > 0) _blockedUntil = _clock.GetUtcNow() + TimeSpan.FromSeconds(delay);
    }

    public void Reset() { _failures = 0; _blockedUntil = default; }
}
