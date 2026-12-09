using System.Text.Json;

using Ahabal.Core.Portal;

using Xunit;

namespace Ahabal.Core.Tests;

/// <summary>
/// Opening one case from the list, and refusing to read the wrong one.
///
/// The two rows here are the ones the live portal returned on 22.8.2026, with the postback
/// each carried: the same target on both — SearchResultsDG:btnCase — and an argument that
/// is the row's own id. That shape is the whole point of these tests. A live sync asked for
/// 80001-05-26 and opened 11001-01-26, because the row was being found by its target alone.
/// </summary>
[Collection(PortalLogBound.Name)]
public class PortalCaseCollectorTests
{
    private const string Wanted = "80001-05-26";
    private const string WantedArgument = "83878714";
    private const string Other = "11001-01-26";
    private const string OtherArgument = "83410590";

    /// <summary>
    /// A portal whose case list holds two cases, and whose folder screens show whichever
    /// case was last opened by argument.
    /// </summary>
    private class TwoCasePortal : RecordingBrowser
    {
        public List<(string Target, string Argument)> Clicks { get; } = [];

        /// <summary>Where the click lands. The live portal redirects to CaseDetails.aspx.</summary>
        public string AfterClickUrl { get; set; } =
            "https://secure.court.gov.il/Ngcs.Web.Secured/FolderCaseDetails/CaseDetails.aspx";

        /// <summary>
        /// How many text checks answer "not yet" before the banner has rendered. The live
        /// page draws its case banner after load, so the first look can find nothing.
        /// </summary>
        public int BannerRendersAfter { get; set; }

        /// <summary>What the folder screen shows, when not simply the opened case.</summary>
        public string? ForceShownCase { get; set; }

        private string? _openedArgument;
        private int _textChecks;

        public TwoCasePortal()
        {
            GridJson = """
                {"ok":true,
                 "labels":{"CaseTypeName":"סוג תיק","CaseDisplayIdentifier":"מספר תיק","CaseName":"שם התיק","CourtName":"בית משפט","CaseStatus":"מצב"},
                 "headers":["סוג תיק","מספר תיק","שם התיק","בית משפט","מצב"],
                 "rowCount":2,
                 "paging":{"from":1,"to":2,"total":2},
                 "rows":[
                   {"CaseTypeName":"צ\"מ","CaseDisplayIdentifier":"11001-01-26","CaseName":"פלמוני נ' משטרת ישראל","CourtName":"שלום קריות","CaseStatus":"סגור",
                    "__postback_CaseDisplayIdentifier":{"target":"SearchResultsDG:btnCase","argument":"83410590"}},
                   {"CaseTypeName":"עת\"מ","CaseDisplayIdentifier":"80001-05-26","CaseName":"אלמוני נ' המשרד לבטחון פנים","CourtName":"המחוזי חיפה","CaseStatus":"פתוח",
                    "__postback_CaseDisplayIdentifier":{"target":"SearchResultsDG:btnCase","argument":"83878714"}}
                 ]}
                """;
        }

        public override Task<PortalPage> PostBackAsync(
            string target, string argument = "", CancellationToken cancellationToken = default)
        {
            Clicks.Add((target, argument));
            PostedBack.Add(target);

            if (target == "SearchResultsDG:btnCase")
            {
                _openedArgument = argument;
                return Task.FromResult(new PortalPage(AfterClickUrl, 200, false, "פרטים כלליים"));
            }

            return Task.FromResult(new PortalPage(
                "https://secure.court.gov.il/Ngcs.Web.Secured/SearchCase/MyCasesListView.aspx",
                200, false, "רשימת התיקים שלי"));
        }

        public override Task<int> WaitForRowsAsync(TimeSpan timeout, CancellationToken cancellationToken = default) =>
            Task.FromResult(2);

        public override Task<string> EvaluateAsync(string script, CancellationToken cancellationToken = default)
        {
            if (!script.Contains("const needles", StringComparison.Ordinal))
                return base.EvaluateAsync(script, cancellationToken);

            var shown = ForceShownCase ?? _openedArgument switch
            {
                WantedArgument => Wanted,
                OtherArgument => Other,
                _ => string.Empty,
            };

            var rendered = ++_textChecks > BannerRendersAfter;

            // The needles are embedded as a JSON array literal; read them back the way
            // the page would, to answer from the text it would have shown.
            var start = script.IndexOf("const needles = ", StringComparison.Ordinal) + "const needles = ".Length;
            var end = script.IndexOf(';', start);
            var needles = JsonSerializer.Deserialize<string[]>(script[start..end]) ?? [];

            var found = rendered && needles.Any(n => shown.Replace(" ", "").Contains(n, StringComparison.Ordinal));

            return Task.FromResult(JsonSerializer.Serialize(new
            {
                found,
                matched = found ? needles : [],
                url = AfterClickUrl,
                title = "פרטים כלליים",
                length = shown.Length,
            }));
        }
    }

    private static List<string> Quiet()
    {
        var lines = new List<string>();
        PortalLog.Sink = lines.Add;
        return lines;
    }

    [Fact]
    public async Task Opens_the_row_by_its_own_argument_not_the_first_row_with_that_target()
    {
        Quiet();
        var portal = new TwoCasePortal();

        var detail = await new PortalCaseCollector(portal).CollectAsync(Wanted);

        var open = Assert.Single(portal.Clicks, c => c.Target == "SearchResultsDG:btnCase");
        Assert.Equal(WantedArgument, open.Argument);
        Assert.Null(detail.Problem);
    }

    [Fact]
    public async Task Refuses_to_collect_when_the_screen_shows_another_case()
    {
        Quiet();
        // Whatever was clicked, the folder screen is showing the other case.
        var portal = new TwoCasePortal { ForceShownCase = Other };

        var detail = await new PortalCaseCollector(portal) { ShowsCaseTimeout = TimeSpan.FromSeconds(1) }
            .CollectAsync(Wanted);

        Assert.NotNull(detail.Problem);
        Assert.Contains("נפתח תיק אחר", detail.Problem);
        Assert.Empty(detail.Sittings);
        Assert.Null(detail.Pleas);
        Assert.Null(detail.Motions);
    }

    [Fact]
    public async Task Waits_for_the_banner_to_render_before_judging()
    {
        Quiet();
        // The first two looks find no case number at all — the grid has not drawn yet.
        var portal = new TwoCasePortal { BannerRendersAfter = 2 };

        var detail = await new PortalCaseCollector(portal).CollectAsync(Wanted);

        Assert.Null(detail.Problem);
    }

    [Fact]
    public async Task A_click_that_stays_on_the_list_did_not_open_anything()
    {
        Quiet();
        var portal = new TwoCasePortal
        {
            AfterClickUrl = "https://secure.court.gov.il/Ngcs.Web.Secured/SearchCase/MyCasesListView.aspx",
        };

        var detail = await new PortalCaseCollector(portal).CollectAsync(Wanted);

        Assert.NotNull(detail.Problem);
        Assert.Contains("נשאר ברשימת התיקים", detail.Problem);
    }

    [Fact]
    public async Task Says_so_when_the_case_is_not_in_the_list()
    {
        Quiet();
        var portal = new TwoCasePortal();

        var detail = await new PortalCaseCollector(portal).CollectAsync("12345-05-26");

        Assert.NotNull(detail.Problem);
        Assert.Contains("לא נמצא ברשימת התיקים שלי", detail.Problem);
        Assert.DoesNotContain(portal.Clicks, c => c.Target == "SearchResultsDG:btnCase");
    }

    [Fact]
    public async Task Writes_the_trail_it_took()
    {
        var lines = Quiet();
        var portal = new TwoCasePortal();

        await new PortalCaseCollector(portal).CollectAsync(Wanted);

        // The three facts a blind live round needed and never had: which row matched,
        // what the click did, and whether the check passed.
        Assert.Contains(lines, l => l.Contains("השורה המבוקשת נמצאה"));
        Assert.Contains(lines, l => l.Contains("SearchResultsDG:btnCase / 83878714"));
        Assert.Contains(lines, l => l.Contains("אימות שהדף מציג את התיק — עבר"));
    }

    /// <summary>
    /// A portal that answers a direct GET for a folder screen with the case's details page,
    /// which is what the live one does — 200, a real page, the right case, and the screen's
    /// own list nowhere on it. The folder tree is the way in.
    /// </summary>
    private class RedirectingFolderPortal : TwoCasePortal
    {
        private const string CaseDetails =
            "https://secure.court.gov.il/Ngcs.Web.Secured/FolderCaseDetails/CaseDetails.aspx";

        /// <summary>Folder screens the tree will actually open. Others stay redirected.</summary>
        public HashSet<string> TreeOpens { get; init; } = ["PleaDocumentsList", "MotionsAndInstructions"];

        public List<string> Navigated { get; } = [];

        protected string Current { get; set; } = CaseDetails;

        /// <summary>
        /// Set by a test that wants a specific answer from the folder tree. Left null, the
        /// tree answers with a link for whichever screen was actually asked for — which is
        /// what makes the pleas and motions paths distinguishable.
        /// </summary>
        public string? PostbackLinksOverride { get; set; }

        public RedirectingFolderPortal()
        {
            // Six rows of case header, and nothing else — exactly what the live run read
            // off the redirect and reported as "no data table found".
            GridSummaryJson = """
                {"url":"x","title":"פרטים כלליים","documents":1,"empty":false,
                 "grids":[{"index":0,"rows":6,"headers":["שם","חסיון","מצב תיק","סיבת סגירה"]}]}
                """;
        }

        public override Task<PortalPage> NavigateAsync(string url, CancellationToken cancellationToken = default)
        {
            Navigated.Add(url);
            // Every folder URL comes back as the case's details page.
            Current = CaseDetails;
            return Task.FromResult(new PortalPage(Current, 200, false, "פרטים כלליים"));
        }

        public override Task<PortalPage> PostBackAsync(
            string target, string argument = "", CancellationToken cancellationToken = default)
        {
            if (target == "_ctl0:FolderTree")
            {
                Clicks.Add((target, argument));

                var screen = TreeOpens.FirstOrDefault(t => argument.StartsWith(t, StringComparison.Ordinal));
                if (screen is null) return Task.FromResult(new PortalPage(Current, 200, false, "פרטים כלליים"));

                Current = $"https://secure.court.gov.il/Ngcs.Web.Secured/Folder/{screen}.aspx";

                // The list draws once the screen is really open.
                GridSummaryJson = """
                    {"url":"x","title":"תיקית כתבי טענות","documents":1,"empty":false,
                     "grids":[{"index":0,"rows":6,"headers":["שם","חסיון","מצב תיק","סיבת סגירה"]},
                              {"index":1,"rows":1,"headers":["סוג מסמך","תאריך","תיאור מסמך","סטטוס מסמך","שם המגיש","האם נסרק"]}]}
                    """;

                return Task.FromResult(new PortalPage(Current, 200, false, "תיקית כתבי טענות"));
            }

            return base.PostBackAsync(target, argument, cancellationToken);
        }

        /// <summary>The plea list itself, in the shape the document bucket returns.</summary>
        private const string PleaGrid = """
            {"ok":true,
             "labels":{"c0":"סוג מסמך","c1":"תאריך","c2":"תיאור מסמך","c3":"סטטוס מסמך","c4":"שם המגיש","c5":"האם נסרק"},
             "headers":["סוג מסמך","תאריך","תיאור מסמך","סטטוס מסמך","שם המגיש","האם נסרק"],
             "rowCount":1,"paging":{"from":1,"to":1,"total":1},
             "rows":[{"c0":"כתב תשובה","c1":"12/06/2026","c2":"כתב תשובה מטעם המשיבים","c3":"נסרק","c4":"עו\"ד פלוני","c5":"כן"}]}
            """;

        /// <summary>The banner every folder screen carries first.</summary>
        private const string Banner = """
            {"ok":true,"labels":{"c0":"שם","c1":"חסיון","c2":"מצב תיק","c3":"סיבת סגירה"},
             "headers":["שם","חסיון","מצב תיק","סיבת סגירה"],"rowCount":6,"paging":null,
             "rows":[{"c0":"אלמוני","c1":"לא","c2":"פתוח","c3":"—"}]}
            """;

        public override Task<string> EvaluateAsync(string script, CancellationToken cancellationToken = default)
        {
            // The folder tree, answering for the screen that was actually asked for. The
            // real one is a list of links and the collector matches them by name, so a fake
            // that answered the same link to every question could not tell pleas from
            // motions — and the motions path would silently open the pleas screen.
            if (script.Contains("candidates: candidates.slice(0, 60)", StringComparison.Ordinal))
            {
                if (PostbackLinksOverride is not null) return Task.FromResult(PostbackLinksOverride);

                var start = script.IndexOf("const allowed = ", StringComparison.Ordinal) + "const allowed = ".Length;
                var end = script.IndexOf(';', start);
                var allowed = JsonSerializer.Deserialize<string[]>(script[start..end]) ?? [];

                var wantsMotions = allowed.Any(a => a.Contains("בקשות", StringComparison.Ordinal));

                return Task.FromResult(JsonSerializer.Serialize(new
                {
                    found = true,
                    label = allowed[0],
                    target = "_ctl0:FolderTree",
                    argument = wantsMotions ? "MotionsAndInstructions" : "PleaDocumentsList",
                    candidates = new[] { $"{allowed[0]} → _ctl0:FolderTree" },
                }));
            }

            // On a folder screen, grid 1 is the list and grid 0 is the case banner — which
            // must never be read as the list. Anywhere else, the base fake's case list
            // stands, because that is what OpenCaseAsync is reading.
            if (script.Contains("gridIndex", StringComparison.Ordinal) && Current.Contains("/Folder/"))
            {
                return Task.FromResult(
                    script.TrimEnd().EndsWith(")(1)", StringComparison.Ordinal) ? PleaGrid : Banner);
            }

            return base.EvaluateAsync(script, cancellationToken);
        }
    }

    [Fact]
    public async Task Opens_a_folder_screen_by_its_tree_link_when_the_url_is_redirected_away()
    {
        Quiet();
        var portal = new RedirectingFolderPortal();

        var detail = await new PortalCaseCollector(portal).CollectAsync(Wanted);

        // The URL was tried, came back as the case's details page, and the folder tree link
        // was clicked instead.
        Assert.Contains(portal.Navigated, u => u.Contains("PleaDocumentsList"));
        Assert.Contains(portal.Clicks, c => c.Target == "_ctl0:FolderTree");

        Assert.NotNull(detail.Pleas);
        Assert.Null(detail.Pleas.Problem);
        Assert.Single(detail.Pleas.Rows);
        Assert.Contains("תיאור מסמך", detail.Pleas.Headers);
    }

    [Fact]
    public async Task Never_reads_the_case_banner_as_the_screens_own_list()
    {
        Quiet();
        // The tree link goes nowhere, so the browser stays on the case's details page —
        // whose only populated grid is the banner.
        var portal = new RedirectingFolderPortal { TreeOpens = [] };

        var detail = await new PortalCaseCollector(portal) { GridTimeout = TimeSpan.FromSeconds(1) }
            .CollectAsync(Wanted);

        Assert.NotNull(detail.Pleas);
        Assert.Empty(detail.Pleas.Rows);

        // A problem, not an empty list, and it says where the click actually landed.
        Assert.NotNull(detail.Pleas.Problem);
        Assert.Contains("לא נפתח", detail.Pleas.Problem);
    }

    [Fact]
    public async Task Names_what_the_folder_tree_did_offer_when_the_link_is_missing()
    {
        var lines = Quiet();
        var portal = new RedirectingFolderPortal
        {
            PostbackLinksOverride = """
                {"found":false,"label":null,"target":null,"argument":null,
                 "candidates":["יציאה → _ctl0:Header:webbtnLogout","התיקים שלי → _ctl0:Header:btnMyCases"]}
                """,
        };

        var detail = await new PortalCaseCollector(portal).CollectAsync(Wanted);

        Assert.NotNull(detail.Pleas?.Problem);
        Assert.Contains("לא נמצא קישור בשם", detail.Pleas.Problem);

        // The next attempt has to be able to start from what the page actually showed.
        Assert.Contains(lines, l => l.Contains("התיקים שלי → _ctl0:Header:btnMyCases"));
    }

    /// <summary>
    /// The same portal, able to open a document from a row.
    ///
    /// The postback and the viewer URL are the ones a live recording captured: clicking
    /// _ctl0:btnDocument on a plea row lands on NGCSViewerPage.aspx with a 32-character
    /// DocumentNumber, which is the only place that id ever appears.
    /// </summary>
    private class DocumentPortal : RedirectingFolderPortal
    {
        public const string ViewerId = "31b2bf2ce5ad4f11b845913458eff1d3";

        /// <summary>Where the document button lands. Not the viewer, when a test says so.</summary>
        public string? ViewerUrl { get; set; } =
            $"https://secure.court.gov.il/Ngcs.Web.Secured/Viewer/NGCSViewerPage.aspx?DocumentNumber={ViewerId}";

        public int PageCount { get; set; } = 6;
        public List<(int From, int To)> RequestedRanges { get; } = [];

        public override Task<PortalPage> PostBackAsync(
            string target, string argument = "", CancellationToken cancellationToken = default)
        {
            if (target != "_ctl0:btnDocument")
                return base.PostBackAsync(target, argument, cancellationToken);

            Clicks.Add((target, argument));

            return Task.FromResult(ViewerUrl is null
                // The click did something, but not the thing asked for.
                ? new PortalPage(
                    "https://secure.court.gov.il/Ngcs.Web.Secured/FolderPlea/PleaDocumentsList.aspx",
                    200, false, "תיקית כתבי טענות")
                : new PortalPage(ViewerUrl, 200, false, "מציג מסמכים"));
        }

        public override Task<string> EvaluateAsync(string script, CancellationToken cancellationToken = default)
        {
            if (script.Contains("DocumentNumber=([0-9a-fA-F]{32})", StringComparison.Ordinal))
            {
                return Task.FromResult(JsonSerializer.Serialize(new
                {
                    documentNumber = (string?)null,
                    urls = new[] { "https://secure.court.gov.il/Ngcs.Web.Secured/FolderPlea/PleaDocumentsList.aspx" },
                    title = "תיקית כתבי טענות",
                }));
            }

            return base.EvaluateAsync(script, cancellationToken);
        }

        public override Task<string> EvaluateAsyncScript(
            string script, TimeSpan timeout, CancellationToken cancellationToken = default)
        {
            string body;

            if (script.Contains("GetNumberOfImages", StringComparison.Ordinal))
            {
                body = $"{{\"d\":{PageCount}}}";
            }
            else
            {
                var from = Number(script, "fromIndex");
                var to = Number(script, "toIndex");
                RequestedRanges.Add((from, to));

                var images = Enumerable.Range(from, to - from + 1)
                    .Select(_ => "<img src='data:image/.png;base64,iVBORw0KGgo='>");

                body = JsonSerializer.Serialize(new { d = images });
            }

            return Task.FromResult(JsonSerializer.Serialize(new
            {
                status = 200,
                contentType = "application/json",
                body,
                length = body.Length,
            }));
        }

        private static int Number(string script, string name)
        {
            var at = script.IndexOf(name, StringComparison.Ordinal);
            var colon = script.IndexOf(':', at);
            return int.Parse(new string([.. script[(colon + 1)..].TakeWhile(char.IsDigit)]));
        }
    }

    [Fact]
    public async Task Opens_the_case_and_the_folder_before_asking_for_a_document()
    {
        Quiet();
        var portal = new DocumentPortal();

        var result = await new PortalCaseCollector(portal).FetchDocumentAsync(
            Wanted, PortalCaseCollector.Folder.Pleas,
            new PortalPostback("_ctl0:btnDocument", "83878714&515489919"));

        Assert.Null(result.Problem);
        Assert.Equal(DocumentPortal.ViewerId, result.DocumentNumber);
        Assert.Equal(6, result.Pages.Count);

        // The portal holds the open case and the open screen in the session, so the whole
        // route has to be walked before the row's button means anything.
        Assert.Contains(portal.Clicks, c => c.Target == "SearchResultsDG:btnCase");
        Assert.Contains(portal.Clicks, c => c.Target == "_ctl0:FolderTree");
        Assert.Contains(portal.Clicks, c => c is { Target: "_ctl0:btnDocument", Argument: "83878714&515489919" });
    }

    [Fact]
    public async Task Asks_for_the_pages_in_the_batches_the_viewer_itself_uses()
    {
        Quiet();
        var portal = new DocumentPortal { PageCount = 6 };

        await new PortalCaseCollector(portal).FetchDocumentAsync(
            Wanted, PortalCaseCollector.Folder.Motions,
            new PortalPostback("_ctl0:btnDocument", "115053885"));

        // Six pages in fours. The last batch is clamped, not asked for indexes the
        // document does not have.
        Assert.Equal([(0, 3), (4, 5)], portal.RequestedRanges);
    }

    [Fact]
    public async Task A_click_that_never_reached_the_viewer_is_a_problem_and_not_a_blank_document()
    {
        Quiet();
        // The button did something and the page answered 200 — it simply is not the viewer.
        var portal = new DocumentPortal { ViewerUrl = null };

        var result = await new PortalCaseCollector(portal).FetchDocumentAsync(
            Wanted, PortalCaseCollector.Folder.Pleas,
            new PortalPostback("_ctl0:btnDocument", "83878714&515489919"));

        Assert.NotNull(result.Problem);
        Assert.Contains("לא נמצא בו מזהה מסמך", result.Problem);
        Assert.Empty(result.Pages);

        // Named by the page, never by its address: a whole URL is one unbroken word, and in a
        // narrow document column it pushed the table wider than the screen.
        Assert.DoesNotContain("https://", result.Problem);
    }

    [Fact]
    public async Task A_viewer_that_returns_no_pages_is_a_problem_and_not_an_empty_document()
    {
        Quiet();
        var portal = new DocumentPortal { PageCount = 0 };

        var result = await new PortalCaseCollector(portal).FetchDocumentAsync(
            Wanted, PortalCaseCollector.Folder.Pleas,
            new PortalPostback("_ctl0:btnDocument", "83878714&515489919"));

        // A zero-page PDF opens, and looks like a document that happens to be blank.
        Assert.NotNull(result.Problem);
        Assert.Contains("לא החזיר אף עמוד", result.Problem);
    }

    [Fact]
    public async Task A_case_that_cannot_be_opened_never_reaches_the_document_button()
    {
        Quiet();
        var portal = new DocumentPortal { ForceShownCase = Other };

        var result = await new PortalCaseCollector(portal) { ShowsCaseTimeout = TimeSpan.FromSeconds(1) }
            .FetchDocumentAsync(
                Wanted, PortalCaseCollector.Folder.Pleas,
                new PortalPostback("_ctl0:btnDocument", "83878714&515489919"));

        Assert.NotNull(result.Problem);
        Assert.Contains("נפתח תיק אחר", result.Problem);

        // Attributing another case's document to this one is the failure being guarded
        // against, and it is worse than fetching nothing.
        Assert.DoesNotContain(portal.Clicks, c => c.Target == "_ctl0:btnDocument");
    }

    // ---- fetching several documents in one visit ------------------------------------

    /// <summary>Arguments this portal refuses to open, so a single failure can be staged.</summary>
    private sealed class PartlyFailingPortal : DocumentPortal
    {
        public HashSet<string> Broken { get; } = [];

        public override Task<PortalPage> PostBackAsync(
            string target, string argument = "", CancellationToken cancellationToken = default)
        {
            if (target == "_ctl0:btnDocument" && Broken.Contains(argument))
            {
                Clicks.Add((target, argument));
                return Task.FromResult(new PortalPage(
                    "https://secure.court.gov.il/Ngcs.Web.Secured/FolderPlea/PleaDocumentsList.aspx",
                    200, false, "תיקית כתבי טענות"));
            }

            return base.PostBackAsync(target, argument, cancellationToken);
        }
    }

    private static PortalCaseCollector.DocumentRequest Request(string key) =>
        new(key, new PortalPostback("_ctl0:btnDocument", key), $"מסמך {key}");

    [Fact]
    public async Task Opens_the_case_once_however_many_documents_are_wanted()
    {
        Quiet();
        var portal = new DocumentPortal { PageCount = 1 };
        var got = new List<string>();

        var problem = await new PortalCaseCollector(portal).FetchDocumentsAsync(
            Wanted, PortalCaseCollector.Folder.Pleas,
            [Request("111"), Request("222"), Request("333")],
            (request, result, _) =>
            {
                Assert.Null(result.Problem);
                got.Add(request.Key);
                return Task.CompletedTask;
            });

        Assert.Null(problem);
        Assert.Equal(["111", "222", "333"], got);

        // Opening a case is the expensive half — home, menu, search, row, and a check that
        // the right case came up. Paying it per document is what makes a sweep unaffordable.
        Assert.Single(portal.Clicks, c => c.Target == "SearchResultsDG:btnCase");

        // The folder, on the other hand, is re-entered every time: opening a document
        // navigates to the viewer, and the next row's button only exists on its own list.
        Assert.Equal(3, portal.Clicks.Count(c => c.Target == "_ctl0:FolderTree"));
    }

    [Fact]
    public async Task One_document_that_fails_does_not_take_the_rest_with_it()
    {
        Quiet();
        var portal = new PartlyFailingPortal { PageCount = 1 };
        portal.Broken.Add("222");

        var outcomes = new List<(string Key, bool Ok)>();

        var problem = await new PortalCaseCollector(portal).FetchDocumentsAsync(
            Wanted, PortalCaseCollector.Folder.Pleas,
            [Request("111"), Request("222"), Request("333")],
            (request, result, _) =>
            {
                outcomes.Add((request.Key, result.Problem is null));
                return Task.CompletedTask;
            });

        Assert.Null(problem);
        Assert.Equal([("111", true), ("222", false), ("333", true)], outcomes);
    }

    [Fact]
    public async Task Hands_over_each_document_as_it_arrives()
    {
        Quiet();
        var portal = new DocumentPortal { PageCount = 1 };
        var seen = new List<int>();

        // A sweep of twenty interrupted at the nineteenth has to keep the eighteen it
        // already had, which is only true if each one is saved on arrival.
        await new PortalCaseCollector(portal).FetchDocumentsAsync(
            Wanted, PortalCaseCollector.Folder.Motions,
            [Request("1"), Request("2"), Request("3")],
            (_, _, _) =>
            {
                seen.Add(portal.Clicks.Count(c => c.Target == "_ctl0:btnDocument"));
                return Task.CompletedTask;
            });

        Assert.Equal([1, 2, 3], seen);
    }

    [Fact]
    public async Task A_folder_that_will_not_open_ends_the_run_rather_than_failing_each_document()
    {
        Quiet();
        var portal = new PartlyFailingPortal
        {
            PostbackLinksOverride = """
                {"found":false,"label":null,"target":null,"argument":null,"candidates":[]}
                """,
        };

        var handled = 0;

        var problem = await new PortalCaseCollector(portal).FetchDocumentsAsync(
            Wanted, PortalCaseCollector.Folder.Pleas,
            [Request("111"), Request("222")],
            (_, _, _) =>
            {
                handled++;
                return Task.CompletedTask;
            });

        // Recording the same screen failure against every document would bury the one fact
        // that matters — the screen did not open — under a list of documents that are fine.
        Assert.NotNull(problem);
        Assert.Equal(0, handled);
    }

    [Fact]
    public async Task A_case_that_will_not_open_never_reaches_a_folder()
    {
        Quiet();
        var portal = new DocumentPortal { ForceShownCase = Other };

        var problem = await new PortalCaseCollector(portal) { ShowsCaseTimeout = TimeSpan.FromSeconds(1) }
            .FetchDocumentsAsync(
                Wanted, PortalCaseCollector.Folder.Pleas, [Request("111")],
                (_, _, _) => Task.CompletedTask);

        Assert.NotNull(problem);
        Assert.Contains("נפתח תיק אחר", problem);
        Assert.DoesNotContain(portal.Clicks, c => c.Target == "_ctl0:FolderTree");
    }

    [Fact]
    public async Task Nothing_wanted_is_not_a_visit()
    {
        Quiet();
        var portal = new DocumentPortal();

        var problem = await new PortalCaseCollector(portal).FetchDocumentsAsync(
            Wanted, PortalCaseCollector.Folder.Pleas, [],
            (_, _, _) => Task.CompletedTask);

        // A sweep walks every case, and most of them will have nothing missing. Opening
        // each one anyway would spend the portal's rate limit on nothing.
        Assert.Null(problem);
        Assert.Empty(portal.Clicks);
    }

    [Fact]
    public void ContainsText_embeds_the_needles_without_spaces()
    {
        var script = PortalScripts.ContainsText(["80001-05-26 עת\"מ", "80001-05-2026"]);

        var start = script.IndexOf("const needles = ", StringComparison.Ordinal) + "const needles = ".Length;
        var end = script.IndexOf(';', start);
        var needles = JsonSerializer.Deserialize<string[]>(script[start..end]) ?? [];

        Assert.Equal(["80001-05-26עת\"מ", "80001-05-2026"], needles);
        Assert.Contains("replace(/\\s+/g, '')", script);
    }
}
