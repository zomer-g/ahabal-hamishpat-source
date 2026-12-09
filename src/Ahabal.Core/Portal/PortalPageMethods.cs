using System.Text.Json;

namespace Ahabal.Core.Portal;

/// <summary>
/// Calls נט המשפט's JSON page methods.
///
/// NGCS is ASP.NET WebForms, and underneath its grids it exposes ordinary page methods —
/// Page.aspx/MethodName, taking JSON and answering {"d": …}. Every screen in this
/// application was previously read by scraping the rendered grid; these return the same
/// data as data.
///
/// The method names here were not guessed. They were recorded off the live portal while a
/// person clicked through it, which is the only way to know a method exists and what it
/// takes — the markup names none of them.
///
/// Every call is issued from inside the browser page. That is not incidental: the session
/// cookie and Chromium's own TLS fingerprint both live there, and the same request from an
/// HttpClient carrying the same certificate is reset by the WAF.
/// </summary>
public sealed class PortalPageMethods(IPortalBrowser browser, string? root = null)
{
    /// <summary>The secured portal, which is where every one of these was recorded.</summary>
    public const string SecuredRoot = "https://secure.court.gov.il/Ngcs.Web.Secured/";

    /// <summary>
    /// The public site, which is the same NGCS application without the identity.
    /// </summary>
    /// <remarks>
    /// The viewer methods — and only those — apply to it as well: a published decision is
    /// served by the same <c>NGCSViewerPage.aspx</c> from the same page methods, because it is
    /// the same application. The rest of the methods below belong to screens that exist only
    /// behind the card, and asking the public site for them would be asking for a page that
    /// is not there.
    /// </remarks>
    public const string PublicRoot = "https://www.court.gov.il/NGCS.Web.Site/";

    // A page method is issued from inside the page, and the page's session belongs to the
    // browser's application root — which for a national-identity session is not SecuredRoot.
    private readonly string _root = root ?? browser.ApplicationRoot;

    public static class Methods
    {
        /// <summary>How many page images a document has.</summary>
        public const string NumberOfImages = "Viewer/NGCSViewerPage.aspx/GetNumberOfImages";

        /// <summary>A range of a document's page images.</summary>
        public const string Images = "Viewer/NGCSViewerPage.aspx/GetImages";

        /// <summary>Every sitting in the open case, past and future.</summary>
        public const string AllSittings = "Calendar/CalendarSittingCase.aspx/InitPresentAllSittingsGrid";

        /// <summary>The open case's current sittings.</summary>
        public const string CurrentSittings = "Calendar/CalendarSittingCase.aspx/InitPresentUpToDateSittingsGrid";

        /// <summary>Open submission tasks for the signed-in lawyer.</summary>
        public const string SubmissionTasks = "LawyerHomePage.aspx/InitSubmissionTasksGrid";

        /// <summary>Documents filed recently across the lawyer's cases.</summary>
        public const string RecentDocuments = "LawyerHomePage.aspx/InitLastDocumentsGrid";

        /// <summary>Decisions given recently across the lawyer's cases.</summary>
        public const string RecentDecisions = "LawyerHomePage.aspx/InitLastDecisionsGrid";
    }

    /// <summary>
    /// Calls a page method and returns the value inside "d".
    /// </summary>
    /// <remarks>
    /// The envelope is doubly encoded and inconsistently so: a grid answers
    /// {"d":"[{…}]"} — a JSON *string* holding JSON — while GetNumberOfImages answers
    /// {"d":8} and Init_DraftsAndRequest answers an object. Parsing the outer layer and
    /// stopping would hand the caller a quoted string where it expects an array.
    /// </remarks>
    /// <summary>
    /// How much of a page method's answer to bring back.
    ///
    /// Generous, because these answers are the payload rather than a sample of it: one
    /// batch of four document pages is close to a megabyte of base64. The cap exists only
    /// so a runaway response cannot be pulled into memory without limit, and a body that
    /// reaches it is reported as truncated rather than parsed.
    /// </summary>
    private const int MaxAnswer = 32 * 1024 * 1024;

    public async Task<JsonElement> CallAsync(
        string method,
        object? arguments = null,
        CancellationToken cancellationToken = default)
    {
        var body = JsonSerializer.Serialize(arguments ?? new { });

        var raw = await browser.EvaluateAsyncScript(
            PortalScripts.Fetch(_root + method, "POST", body, MaxAnswer),
            TimeSpan.FromMinutes(2),
            cancellationToken).ConfigureAwait(false);

        using var outer = JsonDocument.Parse(raw);
        var root = outer.RootElement;

        var status = root.GetProperty("status").GetInt32();
        if (status != 200)
        {
            throw new PortalUnavailableException(
                $"{method} החזיר {status}. " +
                (root.TryGetProperty("body", out var b) ? b.GetString()?[..Math.Min(200, b.GetString()!.Length)] : null));
        }

        // A cut-off body is a transport problem, and it has to say so. Left to the parser
        // it surfaced as "expected end of string, but instead reached end of data" — a
        // message about malformed JSON, for an answer the portal had sent in full.
        if (root.TryGetProperty("truncated", out var truncated) && truncated.GetBoolean())
        {
            var length = root.TryGetProperty("length", out var l) ? l.GetInt32() : 0;

            throw new PortalUnavailableException(
                $"{method} החזיר תשובה גדולה מדי לקריאה אחת ({length:N0} תווים).");
        }

        var text = root.GetProperty("body").GetString()
            ?? throw new PortalUnavailableException($"{method} החזיר תשובה ריקה.");

        using var envelope = JsonDocument.Parse(text);
        var d = envelope.RootElement.GetProperty("d");

        // Unwrap the inner encoding when there is one. Cloned because the JsonDocument
        // owning these elements is disposed on the way out.
        if (d.ValueKind == JsonValueKind.String)
        {
            var inner = d.GetString() ?? "null";

            // A plain string that is not itself JSON — GetNGCSPath returns "/Ngcs.Web.Secured".
            if (!inner.StartsWith('[') && !inner.StartsWith('{')) return d.Clone();

            using var parsed = JsonDocument.Parse(inner);
            return parsed.RootElement.Clone();
        }

        return d.Clone();
    }

    /// <summary>
    /// Fetches a document's pages.
    /// </summary>
    /// <remarks>
    /// The portal does not serve documents as files. It renders them to page images and
    /// hands them over as base64 PNGs inside HTML img tags, a few at a time — which is why
    /// this returns pictures of a document rather than the document.
    ///
    /// That matters and is not a detail to smooth over: pages fetched this way carry no
    /// text layer, so they cannot be searched, copied from, or read by a screen reader.
    /// Where DocumentSI.GetDocument works it returns the real PDF and remains the better
    /// source. This is for what the API will not give.
    /// </remarks>
    /// <param name="documentNumber">The viewer's own id — a 32-character hex string.</param>
    public async Task<List<byte[]>> FetchDocumentPagesAsync(
        string documentNumber,
        IProgress<(int Done, int Total)>? progress = null,
        CancellationToken cancellationToken = default)
    {
        var count = (await CallAsync(
            Methods.NumberOfImages,
            new { documentNumber },
            cancellationToken).ConfigureAwait(false)).GetInt32();

        var pages = new List<byte[]>(count);

        // Four at a time, which is the batch size the viewer itself uses. Asking for all of
        // them at once is a request nobody has ever made of this endpoint, and a document
        // of any size would be a single enormous base64 response.
        const int batch = 4;

        for (var from = 0; from < count; from += batch)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var to = Math.Min(from + batch - 1, count - 1);

            var images = await CallAsync(
                Methods.Images,
                new { documentNumber, fromIndex = from, toIndex = to },
                cancellationToken).ConfigureAwait(false);

            foreach (var image in images.EnumerateArray())
            {
                var decoded = DecodeImage(image.GetString());
                if (decoded is not null) pages.Add(decoded);
            }

            progress?.Report((pages.Count, count));
        }

        return pages;
    }

    /// <summary>
    /// Pulls the bytes out of one of the viewer's image tags.
    /// </summary>
    /// <remarks>
    /// The response is markup, not data: an img element whose src is a data URI. The
    /// portal writes that URI's type as "image/.png" — with a stray dot — so anything
    /// matching on the media type exactly finds nothing. The base64 marker is what to
    /// anchor on.
    /// </remarks>
    public static byte[]? DecodeImage(string? html)
    {
        if (string.IsNullOrWhiteSpace(html)) return null;

        var marker = html.IndexOf("base64,", StringComparison.Ordinal);
        if (marker < 0) return null;

        var start = marker + "base64,".Length;
        var end = html.IndexOfAny(['\'', '"'], start);
        if (end < 0) end = html.Length;

        try
        {
            return Convert.FromBase64String(html[start..end]);
        }
        catch (FormatException)
        {
            return null;
        }
    }
}
