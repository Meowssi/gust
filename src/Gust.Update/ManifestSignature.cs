using System.Security.Cryptography;

namespace Gust.Update;

/// <summary>ECDSA P-256 with SHA-256 over the manifest's exact bytes; the signature is the raw 64 bytes.</summary>
public static class ManifestSignature
{
    private const int SignatureLength = 64;
    private const string P256 = "1.2.840.10045.3.1.7";
    private const DSASignatureFormat Format = DSASignatureFormat.IeeeP1363FixedFieldConcatenation;

    public static byte[] Sign(byte[] manifest, ECDsa key)
    {
        ArgumentNullException.ThrowIfNull(manifest);
        ArgumentNullException.ThrowIfNull(key);
        return key.SignData(manifest, HashAlgorithmName.SHA256, Format);
    }

    /// <summary>True when any one of the keys made this signature over these bytes. A key that cannot be read, or is not P-256, signs nothing.</summary>
    public static bool Verify(byte[] manifest, byte[] signature, IReadOnlyList<string> publicKeys)
    {
        ArgumentNullException.ThrowIfNull(manifest);
        ArgumentNullException.ThrowIfNull(signature);
        ArgumentNullException.ThrowIfNull(publicKeys);
        if (signature.Length != SignatureLength) return false;
        foreach (var publicKey in publicKeys)
        {
            try
            {
                using var key = ECDsa.Create();
                key.ImportSubjectPublicKeyInfo(Convert.FromBase64String(publicKey), out _);
                if (key.ExportParameters(false).Curve.Oid.Value != P256) continue;
                if (key.VerifyData(manifest, signature, HashAlgorithmName.SHA256, Format)) return true;
            }
            catch (Exception ex) when (ex is FormatException or CryptographicException)
            {
                // not a usable key; try the next
            }
        }
        return false;
    }
}
