using System.Security.Cryptography.X509Certificates;

using Ahabal.Core.Errors;

namespace Ahabal.Core.Security;

/// <param name="Thumbprint">Persisted in settings so the same card is picked next launch.</param>
/// <param name="SupportsClientAuthentication">
/// True when the certificate carries the Client Authentication EKU. A card typically
/// holds two: one for TLS and one signing-only (Secure Email / NonRepudiation). Only the
/// former completes a handshake, and offering the wrong one fails at the TLS layer with
/// an error that never mentions certificates.
/// </param>
/// <param name="IdNumber">
/// The ת.ז. read from the certificate subject. UserId in every request must match it —
/// a mismatch produces a failure the server does not explain, so it is checked up front.
/// </param>
public sealed record CardCertificate(
    X509Certificate2 Certificate,
    string Thumbprint,
    string Subject,
    string Issuer,
    DateTime NotAfter,
    string? IdNumber,
    bool SupportsClientAuthentication)
{
    public bool IsExpired => DateTime.Now > NotAfter;
    public int DaysUntilExpiry => (int)(NotAfter - DateTime.Now).TotalDays;

    /// <summary>
    /// The person the certificate is for, in the form a human would recognise.
    /// </summary>
    /// <remarks>
    /// A distinguished name is not a label. Presented raw, three certificates read as
    /// "CN=Zomer Gai ID_111111118, OU=Gai Zomer, O=25-111111118, C=IL, SERIALNUMBER=…" and
    /// the eye has to diff them character by character — which is exactly what a live user
    /// reported. Two of those three are the same person and differ only in what they are
    /// for; the third is somebody else entirely, and that is the fact that matters most.
    ///
    /// So the name comes from the subject's own name components, in this order: the given
    /// and surname pair (G= and SN=), the organisational unit that repeats it, and the
    /// common name as a last resort.
    /// </remarks>
    public string DisplayName
    {
        get
        {
            var given = SubjectPart("G");
            var surname = SubjectPart("SN");

            if (given is not null && surname is not null) return $"{given} {surname}";

            return SubjectPart("OU") ?? SubjectPart("CN") ?? Subject;
        }
    }

    /// <summary>
    /// What this certificate is for — which is the only thing separating the two a card
    /// usually carries for the same person.
    /// </summary>
    /// <remarks>
    /// Says what the certificate does, not how. "TLS" named the mechanism to a reader who
    /// is choosing between two lines that are otherwise identical, and told them nothing
    /// about which one to pick.
    /// </remarks>
    public string Purpose =>
        SupportsClientAuthentication ? "מתחברת לנט המשפט" : "לחתימה בלבד — אינה מתחברת";

    /// <summary>The tail of the thumbprint, to separate two that are otherwise identical.</summary>
    public string ShortThumbprint =>
        Thumbprint.Length <= 6 ? Thumbprint : Thumbprint[^6..];

    /// <summary>One component of the subject, or null when it is not there.</summary>
    private string? SubjectPart(string key)
    {
        foreach (var part in Subject.Split(','))
        {
            var trimmed = part.Trim();
            if (!trimmed.StartsWith($"{key}=", StringComparison.OrdinalIgnoreCase)) continue;

            var value = trimmed[(key.Length + 1)..].Trim().Trim('"');
            if (value.Length > 0) return value;
        }

        return null;
    }
}

/// <summary>
/// Finds the lawyer's certificate in the Windows certificate store.
///
/// The certificate must come from the store and stay there: exporting and re-importing
/// it severs the CNG handle that points at the physical card, after which signing and
/// the TLS handshake both fail in ways that look like unrelated bugs.
/// </summary>
public static class CertificateResolver
{
    /// <summary>Issuer fragments that identify an Israeli professional identity certificate.</summary>
    private static readonly string[] IssuerHints = ["PersonalID", "Comsign", "ComSign"];

    /// <summary>
    /// Lists candidate certificates, best first. Returns everything plausible rather than
    /// auto-selecting: a lawyer may hold more than one certificate, and silently picking
    /// the wrong one would produce authorisation failures with no visible cause.
    /// </summary>
    public static IReadOnlyList<CardCertificate> FindCandidates(bool includeExpired = false)
    {
        using var store = new X509Store(StoreName.My, StoreLocation.CurrentUser);
        store.Open(OpenFlags.ReadOnly);

        var results = new List<CardCertificate>();

        foreach (var cert in store.Certificates)
        {
            if (!cert.HasPrivateKey) continue;
            if (!includeExpired && DateTime.Now > cert.NotAfter) continue;

            var looksProfessional = IssuerHints.Any(hint =>
                cert.Issuer.Contains(hint, StringComparison.OrdinalIgnoreCase));
            if (!looksProfessional) continue;

            results.Add(new CardCertificate(
                cert,
                cert.Thumbprint,
                cert.Subject,
                cert.Issuer,
                cert.NotAfter,
                ExtractIdNumber(cert),
                SupportsClientAuthentication(cert)));
        }

        // TLS-capable certificates first: they are the only ones that can connect, and a
        // card commonly holds a signing-only sibling with an identical subject.
        return [.. results
            .OrderByDescending(c => c.SupportsClientAuthentication)
            .ThenByDescending(c => c.NotAfter)];
    }

    /// <summary>Resolves a previously chosen certificate by thumbprint.</summary>
    public static CardCertificate ResolveByThumbprint(string thumbprint)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(thumbprint);

        var normalised = thumbprint.Replace(" ", string.Empty).Trim();
        var match = FindCandidates(includeExpired: true)
            .FirstOrDefault(c => string.Equals(c.Thumbprint, normalised, StringComparison.OrdinalIgnoreCase));

        if (match is null)
        {
            throw new CardUnavailableException(
                "התעודה שנבחרה אינה זמינה. ודאו שהכרטיס החכם מחובר לקורא ונסו שוב.");
        }

        if (match.IsExpired)
        {
            throw new CardUnavailableException(
                $"תוקף התעודה פג ב‑{match.NotAfter:dd/MM/yyyy}. יש לחדש אותה מול הגורם המנפיק.");
        }

        if (!match.SupportsClientAuthentication)
        {
            // Otherwise this surfaces as "could not create SSL/TLS secure channel", which
            // sends you looking at the network instead of at the certificate.
            throw new CardUnavailableException(
                "התעודה שנבחרה אינה מיועדת להזדהות מול שרת (חסר ייעוד Client Authentication). " +
                "בכרטיס בדרך כלל יש שתי תעודות — בחרו את זו המשמשת להזדהות.");
        }

        return match;
    }

    /// <summary>Whether the certificate can be used for a TLS client handshake.</summary>
    internal static bool SupportsClientAuthentication(X509Certificate2 cert)
    {
        const string clientAuthOid = "1.3.6.1.5.5.7.3.2";

        foreach (var extension in cert.Extensions)
        {
            if (extension is not X509EnhancedKeyUsageExtension eku) continue;
            foreach (var usage in eku.EnhancedKeyUsages)
            {
                if (usage.Value == clientAuthOid) return true;
            }
        }

        // No EKU extension at all means unrestricted, which is usable.
        return !cert.Extensions.OfType<X509EnhancedKeyUsageExtension>().Any();
    }

    /// <summary>
    /// Pulls the ת.ז. out of the subject. Israeli professional certificates put it in
    /// SERIALNUMBER, sometimes prefixed with a country code, e.g. "IL-012345678".
    /// </summary>
    /// <remarks>
    /// SERIALNUMBER first, as it always was. When it yields nothing, the rest of the subject
    /// is searched — and only a number that passes the ת.ז. check digit is taken there, and
    /// only when it is the one such number. Reported 4.11 from a lawyer whose certificate did
    /// not carry the number where this looked: the field stayed empty, the first PIN prompt
    /// was skipped for want of it, and nothing on screen let them type it in. The card this
    /// was written against repeats the number in CN ("ID_111111118") and O ("25-111111118"),
    /// which is the shape this fallback reads.
    /// </remarks>
    internal static string? ExtractIdNumber(X509Certificate2 cert) => ExtractIdNumber(cert.Subject);

    internal static string? ExtractIdNumber(string subject) =>
        FromSerialNumber(subject) ?? FromAnywhereInSubject(subject);

    /// <summary>
    /// Whether a number is a valid ת.ז.: up to nine digits — a typed one may drop its leading
    /// zeroes — whose check digit agrees.
    /// </summary>
    /// <summary>
    /// An ID number as it may appear in a log: the last three digits, the rest hidden.
    /// </summary>
    /// <remarks>
    /// Enough to tell two cards apart while reading a log, and not enough to be the number.
    /// Logs are the files people attach to bug reports. docs/SECURITY-AUDIT.md, S14.
    /// </remarks>
    public static string MaskIdNumber(string? id)
    {
        if (string.IsNullOrWhiteSpace(id)) return "—";
        var trimmed = id.Trim();
        return trimmed.Length <= 3
            ? new string('•', trimmed.Length)
            : new string('•', trimmed.Length - 3) + trimmed[^3..];
    }

    public static bool IsValidIsraeliId(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return false;

        var digits = value.Trim();
        if (digits.Length is < 5 or > 9 || !digits.All(char.IsAsciiDigit)) return false;

        digits = digits.PadLeft(9, '0');
        var sum = 0;

        for (var i = 0; i < 9; i++)
        {
            var product = (digits[i] - '0') * (i % 2 + 1);
            sum += product > 9 ? product - 9 : product;
        }

        // All zeroes passes the arithmetic and is nobody.
        return sum % 10 == 0 && digits != "000000000";
    }

    /// <summary>
    /// The subject's layout with its content masked — each field's name, a digit as <c>#</c>,
    /// a letter as <c>x</c> — for a diagnostic recording.
    /// </summary>
    /// <remarks>
    /// The subject carries the lawyer's name and ID number, which a recording must not. Its
    /// layout is what tells one issuer's certificate from another's — which field holds the
    /// number, with what prefix — and that is what the next unfamiliar card will need read.
    /// </remarks>
    public static string SubjectShape(string subject) =>
        string.Join(", ", subject.Split(',', StringSplitOptions.TrimEntries).Select(part =>
        {
            var separator = part.IndexOf('=');
            if (separator <= 0) return Mask(part);

            var value = Mask(part[(separator + 1)..]);
            return $"{part[..separator]}={(value.Length > 40 ? value[..40] + "…" : value)}";
        }));

    private static string Mask(string value) =>
        new([.. value.Select(c => char.IsDigit(c) ? '#' : char.IsLetter(c) ? 'x' : c)]);

    private static string? FromAnywhereInSubject(string subject)
    {
        var found = System.Text.RegularExpressions.Regex
            .Matches(subject, @"(?<!\d)\d{8,9}(?!\d)")
            .Select(m => m.Value.PadLeft(9, '0'))
            .Where(IsValidIsraeliId)
            .Distinct()
            .ToList();

        // Two different valid numbers is two people, or a number that only looks like one.
        // Guessing between them would send a request in someone else's name.
        return found.Count == 1 ? found[0] : null;
    }

    private static string? FromSerialNumber(string subject)
    {
        foreach (var part in subject.Split(',', StringSplitOptions.TrimEntries))
        {
            var separator = part.IndexOf('=');
            if (separator <= 0) continue;

            var key = part[..separator].Trim();
            if (!key.Equals("SERIALNUMBER", StringComparison.OrdinalIgnoreCase) &&
                !key.Equals("OID.2.5.4.5", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            // Real certificates carry "01 111111118" — a two-digit certificate-type
            // prefix, a space, then the ת.ז. Stripping all non-digits yields 11 digits
            // and matches nothing, so each whitespace-separated token is tried instead.
            foreach (var token in part[(separator + 1)..].Split(' ', StringSplitOptions.RemoveEmptyEntries))
            {
                var digits = new string([.. token.Where(char.IsDigit)]);
                if (digits.Length is >= 8 and <= 9) return digits.PadLeft(9, '0');

                // A prefix run into the number with no space ("25-111111118" is eleven digits
                // once the dash goes): the last nine, when they are a valid ת.ז.
                if (digits.Length > 9 && IsValidIsraeliId(digits[^9..])) return digits[^9..];
            }
        }

        return null;
    }

    /// <summary>
    /// True when the id in the certificate matches the id the request will carry.
    /// Compared on digits only, since one side may be zero-padded and the other not.
    /// </summary>
    public static bool IdMatches(string? certificateId, string? configuredId)
    {
        if (string.IsNullOrWhiteSpace(certificateId) || string.IsNullOrWhiteSpace(configuredId)) return true;

        static string Normalise(string value) =>
            new string([.. value.Where(char.IsDigit)]).TrimStart('0');

        return Normalise(certificateId) == Normalise(configuredId);
    }
}
