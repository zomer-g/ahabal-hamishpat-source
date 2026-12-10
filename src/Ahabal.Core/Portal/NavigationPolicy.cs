namespace Ahabal.Core.Portal;

/// <summary>
/// Where each browser engine may go, and who the card may be shown to. An allow-list, never a
/// list of things to block (docs/STATUS.md §7).
/// </summary>
/// <remarks>
/// <para>
/// Kept here rather than in the shell so it can be tested without a WebView2. The shell's
/// handlers do nothing but ask these questions and cancel when the answer is no.
/// </para>
/// <para>
/// Why it exists: before this, only the national-identity engine had a navigation guard. The
/// card engine would follow a redirect, a link or a popup to any address at all, and answered
/// any server that asked for a client certificate with the card, as long as the server named a
/// CA that had issued it. A page on נט המשפט with one hostile link or script was then enough
/// to have the card authenticate, silently if the PIN was cached, to somebody else's server,
/// which learns the lawyer's name and ID number from the certificate. docs/SECURITY-AUDIT.md,
/// S5 and S6.
/// </para>
/// </remarks>
public static class NavigationPolicy
{
    /// <summary>
    /// Whether a host name — as WebView2 reports it in a certificate request, with no scheme —
    /// is נט המשפט's.
    /// </summary>
    public static bool IsCourtHostName(string? host)
    {
        if (string.IsNullOrEmpty(host)) return false;
        host = host.TrimEnd('.');

        return string.Equals(host, "court.gov.il", StringComparison.OrdinalIgnoreCase)
               || host.EndsWith(".court.gov.il", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Whether the card may answer a certificate request from <paramref name="host"/>.</summary>
    public static bool MayPresentCard(string? host) => IsCourtHostName(host);

    /// <summary>
    /// Whether a court engine (card or public) may load <paramref name="uri"/> as its page:
    /// נט המשפט over https, or a blank page.
    /// </summary>
    public static bool EngineMayNavigate(string? uri)
    {
        if (string.IsNullOrEmpty(uri)) return false;
        if (uri.StartsWith("about:", StringComparison.OrdinalIgnoreCase)) return true;
        return PortalRoots.IsCourtHost(uri);
    }

    /// <summary>
    /// Whether a popup an engine was asked to open may be loaded into it. An empty address is a
    /// window opened before it was given one; its navigation is checked when it happens.
    /// </summary>
    public static bool EngineMayOpen(string? uri) => string.IsNullOrEmpty(uri) || EngineMayNavigate(uri);

    /// <summary>
    /// Whether a download that started in a hidden engine may be written into the archive: it
    /// comes from נט המשפט over https. The host is not compared with the one asked for, because
    /// the court's own document links have been seen to answer from a sibling host.
    /// </summary>
    public static bool IsExpectedDownload(string? started) => PortalRoots.IsCourtHost(started);

    /// <summary>
    /// Whether the application's own window may load <paramref name="uri"/> as its page: only
    /// its own origin. The window shows this application, and nothing else is ever put in it.
    /// </summary>
    public static bool ApplicationMayNavigate(string? uri, string baseUrl) =>
        IsSameOrigin(uri, baseUrl) || string.Equals(uri, "about:blank", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Whether a frame inside the application's window may load <paramref name="uri"/>: its own
    /// origin, a blob or blank page, and the browser's PDF viewer. Never a remote site.
    /// </summary>
    public static bool ApplicationFrameMayNavigate(string? uri, string baseUrl)
    {
        if (string.IsNullOrEmpty(uri)) return false;
        if (IsSameOrigin(uri, baseUrl)) return true;

        return uri.StartsWith("about:", StringComparison.OrdinalIgnoreCase)
               || uri.StartsWith("blob:", StringComparison.OrdinalIgnoreCase)
               || uri.StartsWith("chrome-extension:", StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsSameOrigin(string? uri, string baseUrl) =>
        Uri.TryCreate(uri, UriKind.Absolute, out var target)
        && Uri.TryCreate(baseUrl, UriKind.Absolute, out var own)
        && string.Equals(target.Scheme, own.Scheme, StringComparison.OrdinalIgnoreCase)
        && string.Equals(target.Host, own.Host, StringComparison.OrdinalIgnoreCase)
        && target.Port == own.Port;
}
