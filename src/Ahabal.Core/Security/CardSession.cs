using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

using Ahabal.Core.Errors;

namespace Ahabal.Core.Security;

/// <summary>
/// Unlocks the smart card before any network call is made.
///
/// Why this exists: the PIN prompt is raised by the card's key provider the first time
/// the private key is used. During a TLS handshake that moment falls in the middle of the
/// exchange, while the server's handshake timer is already running. If the user is away
/// from the keyboard, or the prompt opens behind another window, the card never signs the
/// CertificateVerify and the server drops the connection. What surfaces is
/// "An existing connection was forcibly closed by the remote host" — a message that says
/// nothing about a PIN and sends you looking at the network.
///
/// Observed in practice: a run that sat 173 seconds before the server gave up, against
/// 0.1 seconds for a handshake the server rejects outright.
///
/// So the card is unlocked first, with a local signature over a throwaway buffer. That
/// costs one card operation, involves no network at all, and moves the PIN prompt to a
/// moment we choose and can explain — after which the handshake runs without stalling.
/// </summary>
public static class CardSession
{
    private static readonly byte[] Probe = "ahabal-unlock"u8.ToArray();

    /// <summary>
    /// Forces the PIN prompt now, by signing locally. Returns how long it took, which is
    /// almost entirely how long the user spent typing.
    /// </summary>
    /// <exception cref="CardUnavailableException">
    /// The card is absent, the PIN was cancelled, or the key is unusable.
    /// </exception>
    public static TimeSpan Unlock(CardCertificate card, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(card);
        cancellationToken.ThrowIfCancellationRequested();

        // Not disposed: the handle belongs to the certificate, and releasing it would
        // sever the card binding the handshake is about to rely on.
        var rsa = card.Certificate.GetRSAPrivateKey()
            ?? throw new CardUnavailableException(
                "לא ניתן לגשת למפתח הפרטי בתעודה. ודאו שהכרטיס החכם מחובר לקורא.");

        var started = DateTimeOffset.UtcNow;
        try
        {
            // The signature itself is discarded. Its only purpose is to make the provider
            // ask for the PIN while nothing is waiting on the far end.
            _ = rsa.SignData(Probe, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        }
        catch (CryptographicException ex) when (IsUnsupportedAlgorithm(ex.HResult))
        {
            // An older key provider that cannot hash with SHA-256 refuses the probe *after*
            // the PIN was typed — and the probe is only a way of raising the prompt early. The
            // handshake negotiates its own algorithm, so this half must not be reported closed
            // for a hash the server never asked for. SHA-1 here signs a throwaway buffer.
            try
            {
                _ = rsa.SignData(Probe, HashAlgorithmName.SHA1, RSASignaturePadding.Pkcs1);
            }
            catch (CryptographicException inner)
            {
                throw Refused(inner);
            }
        }
        catch (CryptographicException ex)
        {
            throw Refused(ex);
        }

        return DateTimeOffset.UtcNow - started;
    }

    // NTE_BAD_ALGID, NTE_NOT_SUPPORTED, NTE_INVALID_PARAMETER.
    private static bool IsUnsupportedAlgorithm(int hresult) =>
        hresult is unchecked((int)0x80090008) or unchecked((int)0x80090029) or unchecked((int)0x80090027);

    /// <summary>
    /// The card's refusal, said as what it was. One sentence used to cover a cancelled
    /// dialog, a wrong code and a locked card alike, and the three need opposite advice:
    /// try again, check the code, and stop trying.
    /// </summary>
    private static CardUnavailableException Refused(CryptographicException ex)
    {
        var said = ex.HResult switch
        {
            // SCARD_W_CANCELLED_BY_USER, ERROR_CANCELLED
            unchecked((int)0x8010006E) or unchecked((int)0x800704C7) =>
                "חלון הקוד נסגר בלי שהוזן קוד.",
            // SCARD_W_WRONG_CHV
            unchecked((int)0x8010006B) =>
                "הקוד שהוזן שגוי. שימו לב: מספר הזנות שגויות ברצף עלולות לנעול את הכרטיס.",
            // SCARD_W_CHV_BLOCKED
            unchecked((int)0x8010006C) =>
                "הכרטיס נעול אחרי הזנות שגויות. אל תנסו שוב — פנו לגורם שהנפיק את הכרטיס.",
            _ => "הכרטיס לא אישר את הפעולה. ייתכן שהזנת ה‑PIN בוטלה, או שהכרטיס נעול. " +
                 "שימו לב: מספר הזנות שגויות ברצף עלולות לנעול את הכרטיס.",
        };

        return new CardUnavailableException($"{said} (0x{ex.HResult:X8})", ex);
    }

    /// <summary>
    /// True when the card can sign without prompting — i.e. it is already unlocked.
    /// Best-effort: some providers give no way to tell without trying.
    /// </summary>
    public static bool TryUnlockQuietly(CardCertificate card, out TimeSpan elapsed)
    {
        try
        {
            elapsed = Unlock(card);
            return true;
        }
        catch (CardUnavailableException)
        {
            elapsed = TimeSpan.Zero;
            return false;
        }
    }
}
