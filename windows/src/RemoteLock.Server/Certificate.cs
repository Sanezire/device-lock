using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using RemoteLock.Core;

namespace RemoteLock.Server;

/// <summary>Encrypts the TLS private key at rest. Windows uses DPAPI.</summary>
public interface ISecretProtector
{
    byte[] Protect(byte[] data);
    byte[] Unprotect(byte[] data);
}

public sealed class PlainProtector : ISecretProtector
{
    public byte[] Protect(byte[] data) => data;
    public byte[] Unprotect(byte[] data) => data;
}

public static class ServerCertificate
{
    private const string Key = "tls.certificate";

    /// <summary>The same self-signed certificate on every start; phones pin its fingerprint.</summary>
    public static X509Certificate2 LoadOrCreate(IStore store, ISecretProtector protector)
    {
        var saved = store.GetSetting(Key);
        if (saved is not null)
        {
            try { return Load(protector.Unprotect(Convert.FromBase64String(saved))); }
            catch (CryptographicException) { /* unreadable (copied profile): make a new one, phones re-pair */ }
        }

        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var request = new CertificateRequest("CN=RemoteLock", key, HashAlgorithmName.SHA256);
        request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension([new Oid("1.3.6.1.5.5.7.3.1")], false));
        var now = DateTimeOffset.UtcNow;
        using var created = request.CreateSelfSigned(now.AddDays(-2), now.AddYears(10));
        var pfx = created.Export(X509ContentType.Pkcs12);
        store.SetSetting(Key, Convert.ToBase64String(protector.Protect(pfx)));
        return Load(pfx);
    }

    // Not ephemeral: Windows TLS (SChannel) cannot use in-memory-only keys.
    private static X509Certificate2 Load(byte[] pfx) => X509CertificateLoader.LoadPkcs12(pfx, null);

    public static string Fingerprint(X509Certificate2 certificate) =>
        Base64Url.Encode(SHA256.HashData(certificate.RawData));
}
