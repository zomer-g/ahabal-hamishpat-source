using System.Text.Json;

namespace Ahabal.Core.Portal;

/// <summary>
/// A document as the portal's bucket lists it.
///
/// The columns are the live ones: סוג מסמך, תאריך, תיאור מסמך, סטטוס מסמך, שם המגיש,
/// האם נסרק. Note what is not here — no document id. The bucket identifies its rows by
/// the postback that opens them, not by a number, which is why <see cref="Open"/> is the
/// closest thing to an identity a row has.
/// </summary>
public sealed record PortalDocument
{
    public string? Kind { get; init; }
    public string? FiledOn { get; init; }
    public string? Description { get; init; }
    public string? Status { get; init; }
    public string? FiledBy { get; init; }

    /// <summary>The "האם נסרק" column: whether the paper original was scanned in.</summary>
    public string? Scanned { get; init; }

    /// <summary>How to open it — a postback, since almost nothing here has a URL.</summary>
    public PortalPostback? Open { get; init; }

    public required DateTimeOffset CollectedAt { get; init; }
}

/// <summary>What a look at the document bucket found.</summary>
public sealed class PortalDocumentScan
{
    public required bool Success { get; init; }
    public string? Problem { get; init; }

    public List<PortalDocument> Documents { get; init; } = [];

    /// <summary>Column headers as the bucket printed them.</summary>
    public List<string> Headers { get; init; } = [];

    /// <summary>How many rows the bucket says it holds, when it says.</summary>
    public int? Total { get; init; }

    /// <summary>
    /// The page methods the screen's own scripts call.
    ///
    /// Kept as a secondary finding rather than the route. The first live scan found none
    /// here and did not need any: the bucket is a grid on the page the postback opens, and
    /// hunting for a JSON endpoint was solving a problem the portal does not have.
    /// </summary>
    public List<string> Endpoints { get; init; } = [];

    /// <summary>What each probed endpoint answered, for the record.</summary>
    public List<PortalEndpointProbe> Probes { get; init; } = [];

    public string? PageDescription { get; init; }
}

public sealed record PortalEndpointProbe(
    string Url,
    int Status,
    string? ContentType,
    string? Sample,
    bool LooksLikeJson);

/// <summary>
/// Reaches the portal's document bucket.
///
/// The obvious route does not work: DownloadDocuments.aspx answers ConnectionAborted when
/// asked for by URL, the same way every deep page does — the portal navigates by postback
/// against the current page's ViewState, not by address.
///
/// So this goes the way a person does. The hearings list already returns, on every row, a
/// postback for "מסמכים נכנסים". That target is the door, and it was read off the live
/// page rather than guessed.
///
/// What is behind that door turned out to be simpler than expected: the bucket opens as a
/// second grid on the same page, alongside the hearings. No navigation, no JSON endpoint.
/// The page-method discovery here is kept because it costs one script and reports what the
/// screen offers, but it is a secondary finding — the first live scan found none, and none
/// were needed.
/// </summary>
public sealed class PortalDocuments(IPortalBrowser browser)
{
    /// <summary>
    /// Opens a row's documents and reports everything found there.
    /// </summary>
    /// <param name="open">
    /// The postback from a collected row — <see cref="PortalHearing.OpenDocuments"/>.
    /// Required rather than optional: there is no URL to fall back to.
    /// </param>
    public async Task<PortalDocumentScan> ScanAsync(
        PortalPostback open, CancellationToken cancellationToken = default)
    {
        try
        {
            var page = await browser
                .PostBackAsync(open.Target, open.Argument, cancellationToken)
                .ConfigureAwait(false);

            if (page.Blocked)
                return Failed("הבקשה נחסמה על ידי חומת האש של הפורטל.");

            if (page.Title?.Trim() == "שגיאה")
                return Failed("הפורטל החזיר דף שגיאה במקום רשימת המסמכים.");

            // The bucket sits beside the hearings list, so "the first grid with rows" is
            // no longer specific enough — it would read the hearings back. Identified by
            // its own columns instead.
            var grid = await new PortalGridReader(browser)
                .ReadByHeaderAsync(["סוג מסמך", "תיאור מסמך"], cancellationToken)
                .ConfigureAwait(false);

            var endpoints = await FindEndpointsAsync(cancellationToken).ConfigureAwait(false);
            var probes = await ProbeAsync(endpoints, cancellationToken).ConfigureAwait(false);

            if (grid is null)
            {
                return new PortalDocumentScan
                {
                    Success = false,
                    Problem = "רשימת המסמכים לא נמצאה בדף.",
                    Endpoints = endpoints,
                    Probes = probes,
                    PageDescription = await browser.DescribeAsync(cancellationToken).ConfigureAwait(false),
                };
            }

            var collectedAt = DateTimeOffset.Now;

            return new PortalDocumentScan
            {
                Success = true,
                Headers = grid.Headers,
                Total = grid.Total,
                Problem = grid.Problem,
                Documents = [.. grid.Rows.Select(r => ToDocument(r, collectedAt))],
                Endpoints = endpoints,
                Probes = probes,
            };
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            return Failed(ex.Message);
        }
    }

    /// <summary>Maps one bucket row.</summary>
    private static PortalDocument ToDocument(PortalRow row, DateTimeOffset collectedAt) => new()
    {
        Kind = row.Get("DocumentTypeName", "סוג מסמך"),
        FiledOn = row.Get("DocumentDate", "תאריך"),
        Description = row.Get("DocumentDescription", "תיאור מסמך"),
        Status = row.Get("DocumentStatusName", "סטטוס מסמך"),
        FiledBy = row.Get("SubmitterName", "שם המגיש"),
        Scanned = row.Get("IsScanned", "האם נסרק"),
        // Whatever postback the row carries is how it opens. There is no id column to
        // prefer over it.
        Open = row.Actions.Values.FirstOrDefault(),
        CollectedAt = collectedAt,
    };

    /// <summary>Reads the page methods the current screen's own scripts call.</summary>
    public async Task<List<string>> FindEndpointsAsync(CancellationToken cancellationToken)
    {
        var json = await browser.EvaluateAsync(PortalScripts.FindEndpoints, cancellationToken)
            .ConfigureAwait(false);

        using var parsed = JsonDocument.Parse(json);

        return [.. parsed.RootElement.GetProperty("endpoints").EnumerateArray()
            .Select(e => e.GetProperty("url").GetString())
            .OfType<string>()
            .Distinct()];
    }

    /// <summary>
    /// Asks each discovered endpoint what it answers, and nothing more.
    /// </summary>
    /// <remarks>
    /// GET only, with no body, and capped at a handful. This runs unattended against a live
    /// court system: a probe that POSTed to every method a page names would eventually
    /// find one that files something. Endpoints whose names suggest a change are skipped
    /// outright rather than trusted to be harmless when called with no arguments.
    /// </remarks>
    private async Task<List<PortalEndpointProbe>> ProbeAsync(
        List<string> endpoints, CancellationToken cancellationToken)
    {
        var probes = new List<PortalEndpointProbe>();

        foreach (var endpoint in endpoints.Where(IsReadOnlyName).Take(8))
        {
            cancellationToken.ThrowIfCancellationRequested();

            try
            {
                var json = await browser.EvaluateAsyncScript(
                    PortalScripts.Fetch(endpoint, "GET", null),
                    TimeSpan.FromSeconds(30),
                    cancellationToken).ConfigureAwait(false);

                using var parsed = JsonDocument.Parse(json);
                var root = parsed.RootElement;

                var status = root.GetProperty("status").GetInt32();
                var contentType = root.TryGetProperty("contentType", out var ct)
                    ? ct.GetString()
                    : null;
                var body = root.TryGetProperty("body", out var b) ? b.GetString() : null;

                probes.Add(new PortalEndpointProbe(
                    endpoint,
                    status,
                    contentType,
                    body?[..Math.Min(300, body.Length)],
                    LooksLikeJson: contentType?.Contains("json", StringComparison.OrdinalIgnoreCase) == true));
            }
            catch (PortalUnavailableException ex)
            {
                probes.Add(new PortalEndpointProbe(endpoint, 0, null, ex.Message, false));
            }
        }

        return probes;
    }

    /// <summary>
    /// Whether a page method's name is safe to call blind.
    ///
    /// An allow-list of verbs, not a block-list of dangerous ones. A block-list has to
    /// anticipate every name that changes something; this way an unfamiliar name is simply
    /// not called, which is the right default when the cost of being wrong is a filing.
    /// </summary>
    private static bool IsReadOnlyName(string endpoint)
    {
        var method = endpoint[(endpoint.LastIndexOf('/') + 1)..];

        return method.StartsWith("Get", StringComparison.Ordinal)
            || method.StartsWith("Load", StringComparison.Ordinal)
            || method.StartsWith("Read", StringComparison.Ordinal)
            || method.StartsWith("List", StringComparison.Ordinal)
            || method.StartsWith("Search", StringComparison.Ordinal)
            || method.StartsWith("Fetch", StringComparison.Ordinal);
    }

    /// <summary>
    /// Saves a document the portal serves at a URL.
    /// </summary>
    /// <remarks>
    /// Through the engine's own download, not through script. Bytes pulled out with fetch()
    /// cross the script bridge as base64, and a 16MB PDF becomes a 22MB string held twice —
    /// the same trap the SOAP document path was rewritten to avoid.
    /// </remarks>
    public Task<PortalDownload> SaveAsync(
        string url, string destinationPath, CancellationToken cancellationToken = default) =>
        browser.DownloadAsync(url, destinationPath, cancellationToken);

    private static PortalDocumentScan Failed(string problem) =>
        new() { Success = false, Problem = problem };
}
