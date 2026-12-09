namespace Ahabal.Core.Portal;

/// <summary>What a page says about a national-identity session.</summary>
public enum PortalSessionState
{
    /// <summary>
    /// Nothing can be concluded. Work stops, and it is never treated as signed in.
    /// </summary>
    Unknown,

    /// <summary>The browser was sent away from נט המשפט, or back to its public site.</summary>
    SignInRequired,

    /// <summary>A verified application root, with the identity selector on the page.</summary>
    SignedIn,
}

/// <param name="State">What the page says.</param>
/// <param name="LandingRoot">
/// The court application the page belongs to — <c>https://host/App/</c> — or null when the page
/// is not on a court host at all. Recorded, so the first live sign-in can say where it landed.
/// </param>
/// <param name="Reason">One sentence a screen can show as it is.</param>
public sealed record PortalSessionReading(PortalSessionState State, string? LandingRoot, string Reason);

/// <summary>
/// Reads a page as a national-identity session: signed in, sign-in required, or unknown.
/// </summary>
/// <remarks>
/// A pure function, because the facts it rests on have not all been seen yet. Where a sign-in
/// through הזדהות לאומית lands is unknown until a live sign-in has been recorded, so "signed in"
/// needs two things this code cannot fake: a landing root in the verified list, and the
/// identity selector — the one control every secured page carries — present on the page.
///
/// Everything else is unknown, and unknown stops the work. A collector that took an unrecognised
/// page as a session would read a login screen, an error page or a different application as a
/// list of cases; a collector that stops says why.
/// </remarks>
public static class PortalSessionClassifier
{
    /// <summary>
    /// The application an address belongs to: scheme, host and the first path segment, or null
    /// when the address is not on a court host.
    /// </summary>
    public static string? LandingRoot(string? address)
    {
        if (!Uri.TryCreate(address, UriKind.Absolute, out var uri) || !PortalRoots.IsCourtHost(uri)) return null;

        var first = uri.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault();

        return first is null ? null : $"https://{uri.Host.ToLowerInvariant()}/{first}/";
    }

    /// <param name="address">Where the browser is now.</param>
    /// <param name="identitySelectorPresent">
    /// Whether the page carries the identity selector. Null when it could not be asked — which
    /// is not the same as absent, and is not taken as present either.
    /// </param>
    /// <param name="verifiedRoots">Roots a live sign-in has been seen to land on.</param>
    public static PortalSessionReading Classify(
        string? address, bool? identitySelectorPresent, IReadOnlyList<string> verifiedRoots)
    {
        if (!Uri.TryCreate(address, UriKind.Absolute, out var uri)
            || uri.Scheme is not ("https" or "http"))
        {
            return new(PortalSessionState.Unknown, null, "הדפדפן אינו נמצא בשום דף.");
        }

        if (!PortalRoots.IsCourtHost(uri))
        {
            return new(PortalSessionState.SignInRequired, null,
                $"הדפדפן הופנה אל {uri.Host}, ולכן נדרשת כניסה לנט המשפט.");
        }

        var root = LandingRoot(address);

        if (root is not null
            && string.Equals(root, LandingRoot(PortalRoots.PublicRoot), StringComparison.OrdinalIgnoreCase))
        {
            return new(PortalSessionState.SignInRequired, root,
                "נט המשפט החזיר את הדפדפן לאתר הציבורי, ולכן הכניסה אינה בתוקף.");
        }

        var verified = root is not null && verifiedRoots.Any(v =>
            string.Equals(LandingRoot(v), root, StringComparison.OrdinalIgnoreCase));

        if (!verified)
        {
            return new(PortalSessionState.Unknown, root,
                "נט המשפט הפנה לכתובת שהתוכנה עוד לא מכירה, ולכן לא נאסף דבר.");
        }

        if (identitySelectorPresent != true)
        {
            return new(PortalSessionState.Unknown, root,
                "הדף שנפתח אינו מציג את בורר הזהויות, ולכן לא ברור שהכניסה הושלמה.");
        }

        return new(PortalSessionState.SignedIn, root, "מחובר לנט המשפט בהזדהות לאומית.");
    }
}
