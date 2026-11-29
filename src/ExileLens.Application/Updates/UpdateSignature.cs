using System.Security.Cryptography;

namespace ExileLens.Application.Updates;

/// <summary>How far an update's download could be verified before it is offered for install.</summary>
public enum UpdateVerification
{
    /// <summary>SHA256SUMS.txt is signed by the release key and lists this package.</summary>
    Verified,

    /// <summary>This build has no release public key (local or unofficial build), so nothing can be trusted.</summary>
    NoPublicKey,

    /// <summary>The release has no SHA256SUMS.txt, or it does not list this package.</summary>
    NoChecksum,

    /// <summary>The release has no SHA256SUMS.txt.sig (published before update signing existed).</summary>
    NoSignature,

    /// <summary>SHA256SUMS.txt.sig does not match the checksum file for the release public key.</summary>
    BadSignature,
}

/// <summary>
/// Release update signing: CI signs SHA256SUMS.txt with the ECDSA P-256 private key (UPDATE_SIGNING_KEY secret,
/// <c>openssl dgst -sha256 -sign</c>, DER signature) and builds the matching public key (UPDATE_PUBLIC_KEY variable,
/// base64 SubjectPublicKeyInfo) into the app. A download is installed only when its SHA-256 comes from a checksum
/// file whose signature verifies, so a swapped package or checksum file on the release is rejected.
/// </summary>
public static class UpdateSignature
{
    public const string ChecksumAsset = "SHA256SUMS.txt";
    public const string SignatureAsset = ChecksumAsset + ".sig";

    /// <summary>A DER ECDSA P-256 signature is at most 72 bytes; anything far larger is not ours.</summary>
    public const int MaxSignatureBytes = 512;

    /// <summary>Upper bound for the checksum file (a few lines per package); protects against huge downloads.</summary>
    public const int MaxChecksumBytes = 64 * 1024;

    /// <summary>
    /// True when <paramref name="signature"/> (DER, as written by openssl) is a valid ECDSA P-256 / SHA-256 signature of
    /// <paramref name="data"/> for <paramref name="publicKeyBase64"/>. Malformed keys or signatures return false.
    /// </summary>
    public static bool Verify(ReadOnlySpan<byte> data, ReadOnlySpan<byte> signature, string? publicKeyBase64)
    {
        if (string.IsNullOrWhiteSpace(publicKeyBase64) || signature.IsEmpty || signature.Length > MaxSignatureBytes)
        {
            return false;
        }

        try
        {
            using var ecdsa = ECDsa.Create();
            ecdsa.ImportSubjectPublicKeyInfo(Convert.FromBase64String(publicKeyBase64.Trim()), out _);
            return ecdsa.KeySize == 256
                && ecdsa.VerifyData(data, signature, HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence);
        }
        catch (Exception ex) when (ex is FormatException or CryptographicException)
        {
            return false;
        }
    }

    /// <summary>
    /// Verifies the release's checksum file and returns the expected SHA-256 of <paramref name="assetName"/>; the hash is
    /// null unless the result is <see cref="UpdateVerification.Verified"/>.
    /// </summary>
    public static (string? Sha256, UpdateVerification Result) VerifyChecksums(
        byte[]? checksums, byte[]? signature, string? publicKeyBase64, string assetName)
    {
        if (string.IsNullOrWhiteSpace(publicKeyBase64))
        {
            return (null, UpdateVerification.NoPublicKey);
        }

        if (checksums is null)
        {
            return (null, UpdateVerification.NoChecksum);
        }

        if (signature is null)
        {
            return (null, UpdateVerification.NoSignature);
        }

        if (!Verify(checksums, signature, publicKeyBase64))
        {
            return (null, UpdateVerification.BadSignature);
        }

        var sha = PlatformAssetMatcher.FindChecksum(System.Text.Encoding.UTF8.GetString(checksums), assetName);
        return sha is null ? (null, UpdateVerification.NoChecksum) : (sha, UpdateVerification.Verified);
    }
}

/// <summary>User-facing reason why an update can only be installed by hand.</summary>
public static class UpdateVerificationText
{
    public static string ManualOnly(UpdateVerification verification) => verification switch
    {
        UpdateVerification.Verified => string.Empty,
        UpdateVerification.NoPublicKey =>
            "This build has no release signing key, so it can only be downloaded manually from the release page.",
        UpdateVerification.NoSignature =>
            "It is not signed, so it can only be downloaded manually from the release page.",
        UpdateVerification.BadSignature =>
            "Its signature does not match Exile Lens's release key, so it will not be installed. Check the release page.",
        _ => "It has no published checksum, so it can only be downloaded manually from the release page.",
    };
}
