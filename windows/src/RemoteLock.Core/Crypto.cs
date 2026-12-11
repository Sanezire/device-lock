using System.Security.Cryptography;
using System.Text;

namespace RemoteLock.Core;

public static class Base64Url
{
    public static string Encode(ReadOnlySpan<byte> bytes) =>
        Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    public static byte[] Decode(string text)
    {
        var s = text.Replace('-', '+').Replace('_', '/');
        return Convert.FromBase64String(s.PadRight(s.Length + (4 - s.Length % 4) % 4, '='));
    }
}

public static class DeviceSignature
{
    /// <summary>True only for a P-256 public key in SubjectPublicKeyInfo form.</summary>
    public static bool IsValidPublicKey(string publicKey) => TryImport(publicKey, out var key) && Dispose(key);

    public static bool Verify(string publicKey, string payload, string signature)
    {
        if (!TryImport(publicKey, out var key)) return false;
        using (key)
        {
            try
            {
                return key!.VerifyData(Encoding.UTF8.GetBytes(payload), Base64Url.Decode(signature),
                    HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence);
            }
            catch (Exception e) when (e is FormatException or CryptographicException) { return false; }
        }
    }

    private static bool TryImport(string publicKey, out ECDsa? key)
    {
        key = ECDsa.Create();
        try
        {
            var bytes = Base64Url.Decode(publicKey);
            key.ImportSubjectPublicKeyInfo(bytes, out var read);
            if (read == bytes.Length && key.KeySize == 256) return true;
        }
        catch (Exception e) when (e is FormatException or CryptographicException) { }
        key.Dispose();
        key = null;
        return false;
    }

    private static bool Dispose(IDisposable? d) { d?.Dispose(); return true; }
}
