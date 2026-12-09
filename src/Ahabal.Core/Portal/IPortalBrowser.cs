namespace Ahabal.Core.Portal;

/// <summary>What a navigation produced.</summary>
/// <param name="Url">Where we ended up, which is not always where we asked to go.</param>
/// <param name="HttpStatus">0 when the navigation failed before a response.</param>
/// <param name="Blocked">
/// True when the response is the WAF's block page rather than the application. The F5 in
/// front of this portal answers a rejected request with a normal-looking page, so a naive
/// reader treats a refusal as content.
/// </param>
/// <param name="ErrorStatus">
/// The engine's own reason when a navigation fails. HttpStatus is 0 for anything that
/// never got a response, which covers a TLS failure, a refused client certificate and a
/// plain timeout alike — indistinguishable without this.
/// </param>
public sealed record PortalPage(
    string Url,
    int HttpStatus,
    bool Blocked,
    string? Title,
    string? ErrorStatus = null);

/// <summary>
/// A real browser engine pointed at the נט המשפט portal.
///
/// Everything the SOAP API refuses — pleas, hearings, the document bucket — is served by
/// the web portal, and the browser extension already reads it from there. A plain
/// HttpClient cannot: it was tested with the same smart-card certificate on the same host
/// and the F5 WAF reset every page request while letting a download endpoint through. It
/// fingerprints non-browser clients, and impersonating a browser against F5 is an arms
/// race lost on every update.
///
/// So the portal is driven through WebView2 — a real Chromium engine with a real TLS
/// fingerprint — which this application already embeds for its own UI. The interface
/// lives in Core so the sync can depend on it; the implementation lives in the shell,
/// because WebView2 needs a window and a UI thread.
///
/// See docs/PORTAL-ROUTE.md for the evidence behind all of that.
/// </summary>
public interface IPortalBrowser
{
    /// <summary>True once the engine is ready and the card certificate is wired in.</summary>
    bool IsReady { get; }

    /// <summary>
    /// The application this engine's session belongs to, ending in a slash. Every address a
    /// collector builds starts here.
    /// </summary>
    /// <remarks>
    /// The card's by default. A national-identity session lives on a different host —
    /// <see cref="PortalRoots.NationalIdRoot"/> — and the card's host failed in that session
    /// before any page arrived, so a collector that went on writing the card's address would
    /// collect nothing and say the pages did not load.
    /// </remarks>
    string ApplicationRoot => PortalRoots.CardRoot;

    /// <summary>
    /// True once נט המשפט has asked for the sign-in again and nobody has signed in since.
    /// </summary>
    /// <remarks>
    /// Never true for the card, whose session is renewed by the card itself. Read by the sync
    /// after the portal half, because the collectors turn every exception into a problem on a
    /// table — and an ended session is not a problem with the case, and must not be recorded
    /// against it as one.
    /// </remarks>
    bool SignInRequired => false;

    /// <summary>
    /// What the engine can say about its own state — chiefly whether the server ever
    /// asked for a client certificate and whether ours was among those it would accept.
    ///
    /// A cancelled certificate request fails the handshake with no HTTP status at all,
    /// which is indistinguishable from a network fault unless the reason is carried out
    /// alongside it. Null when there is nothing to report.
    /// </summary>
    string? Diagnostics { get; }

    Task<PortalPage> NavigateAsync(string url, CancellationToken cancellationToken = default);

    /// <summary>
    /// Runs script in the page and returns its JSON result.
    ///
    /// This is how data comes out. The portal is ASP.NET WebForms rendering ag-Grid, with
    /// no JSON endpoint to call — the extension reads the same grids the same way.
    /// </summary>
    Task<string> EvaluateAsync(string script, CancellationToken cancellationToken = default);

    /// <summary>
    /// Fires an ASP.NET WebForms postback and waits for the page it produces.
    ///
    /// This is how the portal navigates. Almost nothing there has a URL of its own —
    /// opening a case, a hearings tab or a document is __doPostBack against the current
    /// page's ViewState, so a target and an argument are the only address that exists.
    ///
    /// Deliberately not EvaluateAsync followed by a guessed delay: a postback replaces the
    /// document, and script that assumes the old one is still there reads a page that no
    /// longer exists. This waits for the navigation to actually complete.
    /// </summary>
    Task<PortalPage> PostBackAsync(string target, string argument = "", CancellationToken cancellationToken = default);

    /// <summary>
    /// Waits until the page's grids have actually filled.
    ///
    /// The portal renders its grids empty and populates them afterwards. Reading the
    /// instant a navigation completes returns a perfectly structured, entirely empty
    /// result — which reads as a lawyer with no cases rather than a page that had not
    /// finished loading. That is the worst failure available here, because nothing about
    /// it looks like a failure.
    /// </summary>
    /// <returns>
    /// The number of rows found. Zero means the page genuinely reported no records —
    /// distinguishable from "still loading", which times out instead.
    /// </returns>
    Task<int> WaitForRowsAsync(TimeSpan timeout, CancellationToken cancellationToken = default);

    /// <summary>
    /// Runs script that returns a promise, and waits for it to settle.
    /// </summary>
    /// <remarks>
    /// <see cref="EvaluateAsync"/> cannot do this. WebView2 serialises the script's return
    /// value immediately, so a promise comes back as an empty object and the caller reads
    /// a successful request as an empty answer — which is the same silent, structured
    /// emptiness this whole collector is built to avoid.
    ///
    /// This matters because the portal's own JSON lives behind promises: NGCS exposes
    /// ASP.NET page methods (Page.aspx/MethodName returning {"d": …}), and the way to
    /// reach them is an XHR issued from inside the page, where the session cookies and the
    /// browser's own fingerprint are already in place.
    /// </remarks>
    Task<string> EvaluateAsyncScript(
        string script, TimeSpan timeout, CancellationToken cancellationToken = default);

    /// <summary>
    /// Downloads a URL to a file, using the engine's own download machinery.
    /// </summary>
    /// <remarks>
    /// Not through script. Pulling bytes out with fetch() means base64 across the script
    /// bridge, and a 16MB PDF becomes a 22MB string held twice in memory — the same
    /// mistake the SOAP document path had to be rewritten to avoid. Chromium writes to
    /// disk itself, carrying the session that is already established.
    /// </remarks>
    Task<PortalDownload> DownloadAsync(
        string url, string destinationPath, CancellationToken cancellationToken = default);

    /// <summary>
    /// Describes the current page's structure without interpreting it.
    ///
    /// Extraction logic written against a page nobody has looked at is guesswork. This
    /// reports what is actually there — grids, their headers, row counts, the postback
    /// targets — so the parsing that follows is written against observed shape.
    /// </summary>
    Task<string> DescribeAsync(CancellationToken cancellationToken = default);
}

/// <summary>What a download produced.</summary>
/// <param name="Path">Where the file landed, which the engine may have renamed.</param>
/// <param name="Bytes">Size on disk. Zero with Success true never happens; a truncated
/// download reports Success false rather than an empty file that looks like a document.</param>
public sealed record PortalDownload(bool Success, string? Path, long Bytes, string? Problem);

/// <summary>Raised when the portal cannot be driven — no engine, or the WAF refused.</summary>
public class PortalUnavailableException(string message, Exception? inner = null)
    : Exception(message, inner);

/// <summary>
/// Raised when a national-identity session has ended and נט המשפט wants the lawyer to sign in
/// again.
/// </summary>
/// <remarks>
/// A kind of <see cref="PortalUnavailableException"/> on purpose: every catch written before this
/// mode existed already stops the work and says why, which is the right thing to do with it. Code
/// that knows better catches this first — it pauses rather than marking a case as failed, because
/// an expired sign-in says nothing about the case.
/// </remarks>
public sealed class PortalSignInRequiredException(string message, Exception? inner = null)
    : PortalUnavailableException(message, inner);
