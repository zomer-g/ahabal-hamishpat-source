using System.Text.Json;

using Ahabal.Core.Portal;

using Xunit;

namespace Ahabal.Core.Tests;

/// <summary>
/// A portal browser that records what was asked of it and answers from a script.
///
/// The point of these tests is what the collector chooses to call. That cannot be checked
/// against the live portal — every run there costs the user a PIN entry, and the one thing
/// worth being certain about is precisely the thing you must not test by trying it.
/// </summary>
internal class RecordingBrowser : IPortalBrowser
{
    public bool IsReady => true;
    public string? Diagnostics => null;

    public List<string> Fetched { get; } = [];
    public List<string> PostedBack { get; } = [];

    public string EndpointsJson { get; set; } = """{"endpoints":[],"scriptFiles":[],"base":""}""";

    /// <summary>The one grid this page has. Every other index answers "no such grid".</summary>
    public string GridJson { get; set; } = """
        {"ok":true,
         "labels":{"c0":"סוג מסמך","c1":"תאריך","c2":"תיאור מסמך","c3":"סטטוס מסמך","c4":"שם המגיש","c5":"האם נסרק"},
         "headers":["סוג מסמך","תאריך","תיאור מסמך","סטטוס מסמך","שם המגיש","האם נסרק"],
         "rowCount":1,
         "paging":{"from":1,"to":1,"total":1},
         "rows":[{"c0":"כתב תשובה","c1":"12/06/2026","c2":"כתב תשובה מטעם המשיבים","c3":"נסרק","c4":"עו\"ד פלוני","c5":"כן",
                  "__postback_c2":{"target":"grid$open","argument":"7"}}]}
        """;
    public string FetchResult { get; set; } = """{"status":200,"contentType":"application/json","body":"{\"d\":[]}","length":8}""";
    public string DescribeJson { get; set; } = """{"title":"מסמכים","agGrids":[],"controls":[]}""";

    public virtual Task<PortalPage> NavigateAsync(string url, CancellationToken cancellationToken = default) =>
        Task.FromResult(new PortalPage(url, 200, false, "דף"));

    public virtual Task<PortalPage> PostBackAsync(string target, string argument = "", CancellationToken cancellationToken = default)
    {
        PostedBack.Add(target);
        return Task.FromResult(new PortalPage("https://secure.court.gov.il/x.aspx", 200, false, "מסמכים"));
    }

    /// <summary>
    /// What <see cref="PortalScripts.FindPostback"/> answers. No link, by default: a page
    /// that offers nothing is the case worth being explicit about.
    /// </summary>
    public string PostbackLinksJson { get; set; } =
        """{"found":false,"label":null,"target":null,"argument":null,"candidates":[]}""";

    /// <summary>
    /// What <see cref="PortalScripts.GridSummary"/> answers. Derived from
    /// <see cref="GridJson"/> unless a test sets it, so the two cannot drift apart.
    /// </summary>
    public string? GridSummaryJson { get; set; }

    private string SummariseGrid()
    {
        if (GridSummaryJson is not null) return GridSummaryJson;

        using var grid = JsonDocument.Parse(GridJson);
        var root = grid.RootElement;

        var headers = root.TryGetProperty("headers", out var h)
            ? h.EnumerateArray().Select(x => x.GetString()).ToArray()
            : [];

        var rows = root.TryGetProperty("rowCount", out var c) ? c.GetInt32() : 0;

        return JsonSerializer.Serialize(new
        {
            url = "https://secure.court.gov.il/x.aspx",
            title = "מסמכים",
            documents = 1,
            empty = rows == 0,
            grids = new[] { new { index = 0, headers, rows } },
        });
    }

    public virtual Task<string> EvaluateAsync(string script, CancellationToken cancellationToken = default)
    {
        if (script.Contains("endpoints:", StringComparison.Ordinal)) return Task.FromResult(EndpointsJson);
        if (script.Contains("grids: grids.map(", StringComparison.Ordinal))
            return Task.FromResult(SummariseGrid());
        if (script.Contains("candidates: candidates.slice(0, 60)", StringComparison.Ordinal))
            return Task.FromResult(PostbackLinksJson);
        if (script.Contains("clicked", StringComparison.Ordinal))
            return Task.FromResult("""{"clicked":false,"reason":"last-page"}""");

        if (script.Contains("gridIndex", StringComparison.Ordinal))
        {
            // Only index 0 exists here. A reader that keeps walking indexes has to be told
            // where the grids stop, exactly as the real script tells it.
            var index = script.TrimEnd().EndsWith(")(0)", StringComparison.Ordinal) ? 0 : 1;
            return Task.FromResult(index == 0
                ? GridJson
                : """{"ok":false,"error":"grid-not-found","gridCount":1}""");
        }

        return Task.FromResult(DescribeJson);
    }

    public virtual Task<string> EvaluateAsyncScript(string script, TimeSpan timeout, CancellationToken cancellationToken = default)
    {
        // The URL is embedded in the generated fetch script; recovering it is how the test
        // sees which endpoints were actually called.
        var start = script.IndexOf("const url = \"", StringComparison.Ordinal);
        if (start >= 0)
        {
            var from = start + "const url = \"".Length;
            var end = script.IndexOf('"', from);
            if (end > from) Fetched.Add(script[from..end]);
        }

        return Task.FromResult(FetchResult);
    }

    public virtual Task<int> WaitForRowsAsync(TimeSpan timeout, CancellationToken cancellationToken = default) =>
        Task.FromResult(0);

    public virtual Task<string> DescribeAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult(DescribeJson);

    public virtual Task<PortalDownload> DownloadAsync(string url, string destinationPath, CancellationToken cancellationToken = default) =>
        Task.FromResult(new PortalDownload(true, destinationPath, 1024, null));
}

public class PortalDocumentsTests
{
    private static string Endpoints(params string[] urls) =>
        JsonSerializer.Serialize(new
        {
            endpoints = urls.Select(u => new { url = u, seenIn = new[] { "inline" } }),
            scriptFiles = Array.Empty<string>(),
            @base = "https://secure.court.gov.il/Ngcs.Web.Secured/",
        });

    [Fact]
    public async Task Opens_the_documents_screen_by_the_postback_the_row_gave_us()
    {
        // There is no URL to fall back to: asking for a deep page by address returns
        // "שגיאה" even with a valid session.
        var browser = new RecordingBrowser();
        var scan = await new PortalDocuments(browser)
            .ScanAsync(new PortalPostback("grid$documents", "42"));

        Assert.True(scan.Success);
        Assert.Equal("grid$documents", Assert.Single(browser.PostedBack));
    }

    [Fact]
    public async Task Probes_only_page_methods_whose_names_read()
    {
        var browser = new RecordingBrowser
        {
            EndpointsJson = Endpoints(
                "Viewer/NGCSViewerPage.aspx/GetAllImages",
                "Documents.aspx/GetDocumentList",
                "Submission.aspx/SubmitDocument",
                "Case.aspx/DeleteAttachment",
                "Payment.aspx/PayVoucher"),
        };

        await new PortalDocuments(browser).ScanAsync(new PortalPostback("t", ""));

        Assert.Contains("Viewer/NGCSViewerPage.aspx/GetAllImages", browser.Fetched);
        Assert.Contains("Documents.aspx/GetDocumentList", browser.Fetched);

        // The whole reason this is an allow-list of reading verbs rather than a block-list
        // of dangerous ones: unattended against a live court system, an unfamiliar name
        // must not be called at all.
        Assert.DoesNotContain("Submission.aspx/SubmitDocument", browser.Fetched);
        Assert.DoesNotContain("Case.aspx/DeleteAttachment", browser.Fetched);
        Assert.DoesNotContain("Payment.aspx/PayVoucher", browser.Fetched);
    }

    [Fact]
    public async Task An_unfamiliar_verb_is_left_alone()
    {
        var browser = new RecordingBrowser
        {
            EndpointsJson = Endpoints("Case.aspx/ProcessEverything"),
        };

        await new PortalDocuments(browser).ScanAsync(new PortalPostback("t", ""));

        Assert.Empty(browser.Fetched);
    }

    [Fact]
    public async Task Reports_what_each_endpoint_answered()
    {
        var browser = new RecordingBrowser
        {
            EndpointsJson = Endpoints("Documents.aspx/GetDocumentList"),
            FetchResult = """{"status":403,"contentType":"text/html","body":"<html>Request Rejected</html>","length":30}""",
        };

        var scan = await new PortalDocuments(browser).ScanAsync(new PortalPostback("t", ""));

        var probe = Assert.Single(scan.Probes);
        Assert.Equal(403, probe.Status);
        Assert.False(probe.LooksLikeJson);
        Assert.Contains("Request Rejected", probe.Sample);
    }

    [Fact]
    public async Task Reads_the_bucket_grid_that_the_postback_opened()
    {
        // The bucket is a grid on the page, not a JSON endpoint — the first live scan
        // found no page methods there and needed none.
        var scan = await new PortalDocuments(new RecordingBrowser())
            .ScanAsync(new PortalPostback("grid$documents", "42"));

        Assert.True(scan.Success);
        Assert.Equal(1, scan.Total);

        var document = Assert.Single(scan.Documents);
        Assert.Equal("כתב תשובה", document.Kind);
        Assert.Equal("12/06/2026", document.FiledOn);
        Assert.Equal("כתב תשובה מטעם המשיבים", document.Description);
        Assert.Equal("כן", document.Scanned);

        // The row has no id column; the postback is the only identity it has.
        Assert.Equal("grid$open", document.Open!.Target);
    }

    [Fact]
    public async Task A_bucket_that_is_not_on_the_page_is_a_failure_and_not_an_empty_list()
    {
        var browser = new RecordingBrowser
        {
            GridJson = """{"ok":false,"error":"grid-not-found","gridCount":0}""",
        };

        var scan = await new PortalDocuments(browser).ScanAsync(new PortalPostback("t", ""));

        Assert.False(scan.Success);
        Assert.Empty(scan.Documents);
    }

    [Fact]
    public async Task An_error_page_is_a_failure_and_not_an_empty_document_list()
    {
        var browser = new ErrorPageBrowser();
        var scan = await new PortalDocuments(browser).ScanAsync(new PortalPostback("t", ""));

        Assert.False(scan.Success);
        Assert.Empty(scan.Documents);
        Assert.Contains("שגיאה", scan.Problem);
    }

    private sealed class ErrorPageBrowser : RecordingBrowser
    {
        public override Task<PortalPage> PostBackAsync(string target, string argument = "", CancellationToken cancellationToken = default) =>
            Task.FromResult(new PortalPage("https://secure.court.gov.il/x.aspx", 200, false, "שגיאה"));
    }
}
