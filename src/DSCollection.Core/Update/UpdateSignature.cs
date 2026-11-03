using System.Security.Cryptography;

namespace DSCollection.Core.Update;

/// <summary>
/// Signs and checks a channel index with ECDSA P-256 / SHA-256. The launcher trusts only the public keys in
/// <see cref="UpdateKeys"/>; the private key stays on the release PC (C:\Modding\keys, never in the repo or a feed).
/// </summary>
public static class UpdateSignature
{
    public static string Sign(byte[] data, string privateKeyPem)
    {
        using var key = ECDsa.Create();
        key.ImportFromPem(privateKeyPem);
        if (key.KeySize != 256) throw new UpdateException("the signing key must be ECDSA P-256");
        return Convert.ToBase64String(key.SignData(data, HashAlgorithmName.SHA256));
    }

    /// <summary>The public key (SubjectPublicKeyInfo, base64) of a private key PEM: what goes in <see cref="UpdateKeys"/>.</summary>
    public static string PublicKeyOf(string privateKeyPem)
    {
        using var key = ECDsa.Create();
        key.ImportFromPem(privateKeyPem);
        return Convert.ToBase64String(key.ExportSubjectPublicKeyInfo());
    }

    /// <summary>A new P-256 key as a PKCS#8 PEM.</summary>
    public static string NewPrivateKeyPem()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        return key.ExportPkcs8PrivateKeyPem();
    }

    /// <summary>True when <paramref name="signatureBase64"/> is a valid signature of <paramref name="data"/> by any of <paramref name="publicKeys"/>.</summary>
    public static bool Verify(byte[] data, string signatureBase64, IEnumerable<string> publicKeys)
    {
        byte[] sig;
        try { sig = Convert.FromBase64String(signatureBase64.Trim()); }
        catch (FormatException) { return false; }
        foreach (var pk in publicKeys)
        {
            using var key = ECDsa.Create();
            try { key.ImportSubjectPublicKeyInfo(Convert.FromBase64String(pk), out _); }
            catch (Exception e) when (e is CryptographicException or FormatException) { continue; }
            if (key.VerifyData(data, sig, HashAlgorithmName.SHA256)) return true;
        }
        return false;
    }
}

/// <summary>The release keys the launcher trusts. A new key is added here (and shipped) before the old one is retired.</summary>
public static class UpdateKeys
{
    /// <summary>Release key 1 (2026-11-03). Private half: C:\Modding\keys\dsc-update-signing.pem on Michael's PC.</summary>
    public const string Release1 = "MFkwEwYHKoZIzj0CAQYIKoZIzj0DAQcDQgAEH/1ZB+pQwY13eId7eM33bv1/FShmWBhmHyJ3EbX2QSmrOy0S2GT0e3MXm+NiBoghvzzU+nzJUKn3oEWlgmUvBQ==";

    public static IReadOnlyList<string> Trusted { get; } = [Release1];
}
