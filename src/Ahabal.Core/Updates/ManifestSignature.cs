using System.Security.Cryptography;

namespace Ahabal.Core.Updates;

/// <summary>Why a signature check ended the way it did, in terms a screen can report.</summary>
/// <param name="Verified">True only when some trusted key signed exactly these bytes.</param>
/// <param name="KeyFingerprint">Which key verified it. Null unless <paramref name="Verified"/>.</param>
/// <param name="Problem">Why not, when not. Null on success.</param>
public sealed record SignatureResult(bool Verified, string? KeyFingerprint, string? Problem)
{
    public static SignatureResult Ok(string fingerprint) => new(true, fingerprint, null);
    public static SignatureResult Failed(string problem) => new(false, null, problem);
}

/// <summary>
/// Verifies a detached signature over the exact bytes of a release manifest.
/// </summary>
/// <remarks>
/// Two decisions here are the ones that matter, and both are about ordering.
///
/// **The signature covers the raw bytes, not the parsed object.** The manifest is fetched,
/// verified as a byte array, and only then handed to a JSON parser. Signing a re-serialised
/// object instead would mean deciding what "the same document" is — whitespace, key order,
/// number formatting, Unicode escaping — and every one of those is a place where a verifier
/// and a signer can disagree, which is a place where a forged document can be made to pass.
/// Bytes have no such ambiguity. It also means no untrusted input reaches the parser before
/// its origin is known, which is the ordering that makes a parser bug stop being a way in.
///
/// **Every trusted key is tried, and failure is indistinguishable between them.** Key
/// rotation needs more than one key to be acceptable at once; nothing else about the result
/// varies by which one was tried.
/// </remarks>
public static class ManifestSignature
{
    /// <summary>The largest signature we will even look at. A P-256 signature is 64 bytes.</summary>
    private const int MaxSignatureBytes = 256;

    /// <summary>
    /// Whether one of the trusted keys signed <paramref name="manifestBytes"/>.
    /// </summary>
    /// <param name="manifestBytes">The manifest file exactly as it arrived.</param>
    /// <param name="signatureBase64">The detached signature file's contents.</param>
    /// <param name="trustedKeys">
    /// Base64 SubjectPublicKeyInfo keys. Defaults to <see cref="ReleaseKeys.TrustedPublicKeys"/>;
    /// passed explicitly by the tests, which must not depend on what a build happens to trust.
    /// </param>
    public static SignatureResult Verify(
        ReadOnlySpan<byte> manifestBytes,
        string? signatureBase64,
        IReadOnlyList<string>? trustedKeys = null)
    {
        var keys = trustedKeys ?? ReleaseKeys.TrustedPublicKeys;

        if (keys.Count == 0)
        {
            return SignatureResult.Failed(
                ReleaseKeys.NotConfiguredReason
                ?? "לא הוגדר מפתח חתימה, ולכן אין מול מה לאמת את העדכון.");
        }

        if (string.IsNullOrWhiteSpace(signatureBase64))
        {
            return SignatureResult.Failed("לקובץ הגרסה לא צורפה חתימה.");
        }

        byte[] signature;
        try
        {
            signature = Convert.FromBase64String(signatureBase64.Trim());
        }
        catch (FormatException)
        {
            return SignatureResult.Failed("החתימה שצורפה אינה בקידוד תקין.");
        }

        // A length check before any cryptography. Not for safety — VerifyData handles a
        // wrong length perfectly well — but so that an obviously-not-a-signature file is
        // reported as that rather than as a failed verification, which reads as tampering.
        if (signature.Length is 0 or > MaxSignatureBytes)
        {
            return SignatureResult.Failed("החתימה שצורפה אינה באורך של חתימה.");
        }

        foreach (var key in keys)
        {
            if (Matches(manifestBytes, signature, key)) return SignatureResult.Ok(ReleaseKeys.Fingerprint(key));
        }

        return SignatureResult.Failed(
            "החתימה על פרטי הגרסה אינה תואמת לאף מפתח שהתוכנה סומכת עליו. " +
            "הקובץ שונה בדרך, או שנחתם על ידי מישהו אחר. העדכון לא יותקן.");
    }

    private static bool Matches(ReadOnlySpan<byte> manifestBytes, byte[] signature, string publicKeyBase64)
    {
        try
        {
            using var ecdsa = ECDsa.Create();
            ecdsa.ImportSubjectPublicKeyInfo(Convert.FromBase64String(publicKeyBase64), out _);

            // IeeeP1363FixedFieldConcatenation stated rather than left to the default: the
            // signing script and this verifier are written years apart and read by different
            // people, and a DER-encoded signature checked as P1363 fails in exactly the way
            // a forgery does. Naming the format makes that a build-time agreement instead of
            // a runtime mystery.
            return ecdsa.VerifyData(
                manifestBytes, signature, HashAlgorithmName.SHA256,
                DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
        }
        catch (FormatException)
        {
            // A malformed trusted key is our own bug, not the manifest's. It must not make a
            // valid signature from another key look invalid, so it only disqualifies itself.
            return false;
        }
        catch (CryptographicException)
        {
            return false;
        }
    }
}
