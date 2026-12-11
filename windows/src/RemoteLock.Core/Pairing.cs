using System.Security.Cryptography;
using System.Text;

namespace RemoteLock.Core;

/// <summary>Issues the single-use secret carried by the pairing QR code.</summary>
public sealed class PairingService(TimeProvider? clock = null)
{
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;
    private readonly Lock _gate = new();
    private string? _token;
    private DateTimeOffset _expires;
    private int _misses;

    public TimeSpan Lifetime { get; set; } = TimeSpan.FromMinutes(2);

    /// <summary>Raised after a phone has been registered.</summary>
    public event Action<PairedDevice>? Paired;

    public string Begin()
    {
        lock (_gate)
        {
            _token = Base64Url.Encode(RandomNumberGenerator.GetBytes(32));
            _expires = _clock.GetUtcNow() + Lifetime;
            _misses = 0;
            return _token;
        }
    }

    public void Cancel() { lock (_gate) _token = null; }

    public bool TryConsume(string token)
    {
        lock (_gate)
        {
            if (_token is null || _clock.GetUtcNow() > _expires) { _token = null; return false; }
            if (!CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(_token), Encoding.UTF8.GetBytes(token)))
            {
                if (++_misses >= 5) _token = null;
                return false;
            }
            _token = null;
            return true;
        }
    }

    public void NotifyPaired(PairedDevice device) => Paired?.Invoke(device);
}
