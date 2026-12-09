namespace Ahabal.Core.Portal;

/// <summary>
/// Where נט המשפט lives, in one place.
/// </summary>
/// <remarks>
/// These addresses were written out in six files. That was harmless while one way in existed;
/// it stops being harmless the moment a second one does, because a sign-in through national
/// identity may land on a different application path than the card does — and a collector
/// still pointing at the card's would read a login page as a list of cases.
///
/// <see cref="VerifiedNationalIdRoots"/> holds only what a live sign-in has been seen to land on,
/// and it was empty until one had. The first, on 13.9, landed on a different host from the card's
/// — <c>securesso.court.gov.il</c> — and the card's host would not open in that session at all.
/// So the second way in did turn out to need its own address, which is the reason this file exists.
/// </remarks>
public static class PortalRoots
{
    /// <summary>The secured host, with no path. Every address below lives under it or under www.</summary>
    public const string SecuredHost = "https://secure.court.gov.il";

    /// <summary>The secured application the smart card reaches.</summary>
    public const string CardRoot = SecuredHost + "/Ngcs.Web.Secured/";

    /// <summary>The secured application's home page, where every card route starts.</summary>
    public const string CardHome = CardRoot + "HomePage.aspx";

    /// <summary>The public site, which carries no identity at all.</summary>
    public const string PublicRoot = "https://www.court.gov.il/NGCS.Web.Site/";

    /// <summary>The public home page — also where a national-identity sign-in begins.</summary>
    public const string PublicHome = PublicRoot + "HomePage.aspx";

    /// <summary>The host a national-identity sign-in returns to. Not the card's.</summary>
    public const string NationalIdHost = "https://securesso.court.gov.il";

    /// <summary>
    /// The secured application as a national-identity session reaches it: the same application
    /// path as the card's, on the SSO host.
    /// </summary>
    public const string NationalIdRoot = NationalIdHost + "/Ngcs.Web.Secured/";

    /// <summary>Where the sign-in settled: the lawyer's home page, identity selector and all.</summary>
    public const string NationalIdHome = NationalIdRoot + "LawyerHomePage.aspx";

    /// <summary>
    /// Application roots a national-identity sign-in has been seen to land on.
    /// </summary>
    /// <remarks>
    /// Written from a recorded live sign-in and from nothing else (docs/PORTAL-MAP.md, "כניסה
    /// בהזדהות לאומית"). A landing root that is not in this list is reported as unknown, and no
    /// collector runs against it.
    ///
    /// <see cref="CardRoot"/> is not here, and must not be added for symmetry: opened in the same
    /// signed-in session it failed before any page arrived.
    /// </remarks>
    public static IReadOnlyList<string> VerifiedNationalIdRoots { get; } = [NationalIdRoot];

    /// <summary>
    /// Whether an address belongs to נט המשפט: https, and court.gov.il or one of its subdomains.
    /// </summary>
    /// <remarks>
    /// Compared as a host, never as a substring. "court.gov.il.example.com" contains the name and
    /// is somebody else's server, and a browser holding a session must never be told it is home.
    /// </remarks>
    public static bool IsCourtHost(Uri? address)
    {
        if (address is null || !address.IsAbsoluteUri) return false;
        if (!string.Equals(address.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase)) return false;

        var host = address.Host;

        return string.Equals(host, "court.gov.il", StringComparison.OrdinalIgnoreCase)
               || host.EndsWith(".court.gov.il", StringComparison.OrdinalIgnoreCase);
    }

    /// <inheritdoc cref="IsCourtHost(Uri?)"/>
    public static bool IsCourtHost(string? address) =>
        Uri.TryCreate(address, UriKind.Absolute, out var parsed) && IsCourtHost(parsed);
}
