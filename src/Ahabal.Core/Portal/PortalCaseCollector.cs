using System.Text.Json;

namespace Ahabal.Core.Portal;

/// <summary>
/// A list read off a portal screen, kept in the screen's own shape.
///
/// Pleas and motions are stored as the table the portal drew rather than mapped onto
/// fields chosen here. Their columns have not been catalogued the way the hearings report's
/// were, and a mapping written against columns nobody has read is how a "תאריך הגשה" ends
/// up displayed as "תאריך החלטה" — a mislabelling that looks like data. The headers travel
/// with the rows, so what is shown is what נט המשפט called it.
/// </summary>
public sealed class PortalTable
{
    public required string What { get; init; }
    public List<string> Headers { get; init; } = [];

    /// <summary>Rows keyed by column id, with the Hebrew labels alongside.</summary>
    public List<PortalRow> Rows { get; init; } = [];

    public int? Total { get; init; }
    public string? Problem { get; init; }
    public DateTimeOffset CollectedAt { get; init; } = DateTimeOffset.Now;

    public bool Success => Problem is null || Rows.Count > 0;
}

/// <summary>A sitting, as the portal's own calendar JSON describes it.</summary>
public sealed record PortalSitting
{
    public required string Date { get; init; }
    public string? StartTime { get; init; }
    public string? FinishTime { get; init; }
    public string? SittingType { get; init; }
    public string? Status { get; init; }
    public string? Judges { get; init; }

    /// <summary>The plea or motion this sitting is about, when it is about one.</summary>
    public string? PleaMotionNumber { get; init; }

    /// <summary>Why it was postponed or rejected, when it was.</summary>
    public string? PostponedReason { get; init; }

    public bool HasProtocol { get; init; }

    /// <summary>Parsed from <see cref="Date"/> and <see cref="StartTime"/>, or null.</summary>
    public DateTimeOffset? StartsAt { get; init; }

    public required DateTimeOffset CollectedAt { get; init; }
}

/// <summary>Everything the portal holds about one case.</summary>
public sealed class PortalCaseDetail
{
    public required string CaseNumber { get; init; }
    public List<PortalSitting> Sittings { get; init; } = [];
    public PortalTable? Pleas { get; init; }
    public PortalTable? Motions { get; init; }

    /// <summary>
    /// The case's protocols, when they had to come from here.
    ///
    /// Normally null: ProtocolListSI answers, and it answers better — real PDFs with a
    /// text layer rather than pictures of pages. This is filled only for a case ממשק בתי
    /// תוכנה will not serve at all, where the portal is the only source there is.
    /// </summary>
    public PortalTable? Protocols { get; set; }

    /// <summary>
    /// The case's decisions ("החלטות בתיק"), when they had to come from here.
    /// </summary>
    /// <remarks>
    /// Like <see cref="Protocols"/>: filled only for a case ממשק בתי תוכנה will not serve,
    /// whose decisions otherwise exist nowhere in this application. Some of them also appear
    /// under the motion they decided — the timeline shows those once (see
    /// <see cref="PortalDecisions"/>). Mapped live on 21.10.
    /// </remarks>
    public PortalTable? Decisions { get; set; }

    /// <summary>The case's judgments ("פסקי דין"). Same screen and same conditions as <see cref="Decisions"/>.</summary>
    public PortalTable? Verdicts { get; set; }

    public DateTimeOffset CollectedAt { get; init; } = DateTimeOffset.Now;

    /// <summary>Set when the case could not be opened at all.</summary>
    public string? Problem { get; set; }
}

/// <summary>
/// Collects a single case's hearings, pleas and motions from the portal.
///
/// These are the three things the SOAP API will not give: MeetingSI, PleasListSI and
/// CaseSubmissionSI all answer 2627. They are also the three a lawyer opens a case to see.
///
/// The route is not a guess. It was recorded off the live portal while a person navigated
/// it, and it turns on one fact: <b>the portal holds the open case in the session, not in
/// the URL</b>. Once a case row has been clicked, its plea list and motion list load by
/// plain GET; before that, the same URLs return someone else's case or an error. So
/// everything here starts by opening the case, and every collection is against whatever
/// case was opened last.
/// </summary>
public sealed class PortalCaseCollector(IPortalBrowser browser)
{
    // The browser's, not a constant: a national-identity session reaches the same screens on
    // another host, and the card's host does not open in that session at all.
    private string Root => browser.ApplicationRoot;
    private string Home => Root + "HomePage.aspx";
    private string MyCases => Root + "SearchCase/MyCasesListView.aspx";
    private string Pleas => Root + "FolderPlea/PleaDocumentsList.aspx";
    private string Motions => Root + "FolderMotion/MotionsAndInstructionsDisplay.aspx";
    private string CaseDetails => Root + "FolderCaseDetails/CaseDetails.aspx";

    /// <summary>
    /// The case's protocols, as נט המשפט lists them.
    ///
    /// The URL is the one a live recording captured when a person opened the folder; the
    /// labels below are the folder tree's own names for it and are the part still to be
    /// confirmed. A wrong label is not silent — OpenFolderAsync reports every name the
    /// tree did offer, which is how the plea and motion labels were found.
    /// </summary>
    private string Protocols => Root + "Protocol/ProtocolFileViewer.aspx";

    /// <summary>
    /// "החלטות בתיק" and "פסקי דין" — one page, two folders of the tree.
    /// </summary>
    /// <remarks>
    /// Recorded 21.10: both folders render <c>Decisions/DecisionList.aspx</c>, and which one
    /// is on screen is decided by the tree link that was clicked, not by the address. So
    /// arriving at this address proves nothing, and these two are always opened through the
    /// tree (see <see cref="OpenFolderAsync"/>).
    /// </remarks>
    private string DecisionList => Root + "Decisions/DecisionList.aspx";

    /// <summary>The case list's search button, matched by id — it is an anchor with no name.</summary>
    private const string SearchCases = "buttonsGroup_searchButton";

    private const string MyCasesMenu = "Header1$UpperMenu1$btnMyCases";

    /// <summary>
    /// What the case's folder tree calls each screen, most specific first.
    ///
    /// A closed allow-list, because these are clicked unattended against a live court
    /// system. Every one of them is the name of a screen that only displays.
    /// </summary>
    private static readonly string[] PleaLabels =
        ["תיקיית כתבי טענות", "תיקית כתבי טענות", "כתבי טענות ומוצגים", "כתבי טענות"];

    private static readonly string[] MotionLabels =
        ["בקשות והוראות", "בקשות והחלטות", "תיקיית בקשות", "בקשות"];

    private static readonly string[] ProtocolLabels =
        ["תיקיית פרוטוקולים", "תיקית פרוטוקולים", "פרוטוקולי דיונים", "פרוטוקולים"];

    private static readonly string[] DecisionLabels = ["החלטות בתיק"];

    private static readonly string[] VerdictLabels = ["פסקי דין"];

    /// <summary>The page both decision folders share. See <see cref="DecisionList"/>.</summary>
    private const string SharedDecisionPage = "DecisionList";

    public async Task<PortalCaseDetail> CollectAsync(
        string caseNumber, CancellationToken cancellationToken = default)
    {
        try
        {
            var opened = await OpenCaseAsync(caseNumber, cancellationToken).ConfigureAwait(false);

            if (opened is not null)
            {
                PortalLog.Write($"תיק {caseNumber}: לא נפתח — {opened}");
                return new PortalCaseDetail { CaseNumber = caseNumber, Problem = opened };
            }

            // Sittings first, and by page method: it is the one of the three that answers
            // as data rather than as a rendered grid, and it does not disturb the page the
            // other two are read from.
            var sittings = await CollectSittingsAsync(cancellationToken).ConfigureAwait(false);
            PortalLog.Write($"תיק {caseNumber}: דיונים — {sittings.Count} רשומות.");

            var pleas = await CollectTableAsync(
                "כתבי טענות", Pleas, "PleaDocumentsList", PleaLabels, cancellationToken, Folder.Pleas)
                .ConfigureAwait(false);

            var motions = await CollectTableAsync(
                "בקשות והחלטות", Motions, "MotionsAndInstructions", MotionLabels, cancellationToken, Folder.Motions)
                .ConfigureAwait(false);

            return new PortalCaseDetail
            {
                CaseNumber = caseNumber,
                Sittings = sittings,
                Pleas = pleas,
                Motions = motions,
            };
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            PortalLog.Write($"תיק {caseNumber}: חריגה באיסוף — {ex.GetType().Name}: {ex.Message}");
            return new PortalCaseDetail { CaseNumber = caseNumber, Problem = ex.Message };
        }
    }

    /// <summary>Which of the case's folder screens a row came from.</summary>
    public enum Folder
    {
        Pleas,
        Motions,
        Protocols,
        Decisions,
        Verdicts,
    }

    /// <summary>What a document fetch produced.</summary>
    /// <param name="DocumentNumber">The viewer's own id, or null when it was never reached.</param>
    /// <param name="Pages">The page images, in order. Empty when <paramref name="Problem"/> is set.</param>
    public sealed record DocumentResult(string? DocumentNumber, List<byte[]> Pages, string? Problem);

    /// <summary>
    /// Fetches one document out of a case's folder screen.
    /// </summary>
    /// <remarks>
    /// The whole route has to be walked for each document, and that is not waste: the
    /// portal holds the open case and the open screen in the session, so a document button
    /// only means anything while its own list is on screen. What is skipped is the fetching
    /// — a document already in the archive is never asked for again, because court
    /// documents do not change once filed.
    ///
    /// The document arrives as page images, not as a file. See
    /// <see cref="PortalPageMethods.FetchDocumentPagesAsync"/> for what that costs the
    /// reader, and <see cref="Documents.PngPdfWriter"/> for what is done with them.
    /// </remarks>
    /// <param name="open">The row's own document postback, as the grid gave it.</param>
    public async Task<DocumentResult> FetchDocumentAsync(
        string caseNumber,
        Folder folder,
        PortalPostback open,
        IProgress<(int Done, int Total)>? progress = null,
        CancellationToken cancellationToken = default)
    {
        DocumentResult? only = null;

        var problem = await FetchDocumentsAsync(
            caseNumber, folder,
            [new DocumentRequest(open.Argument, open, null)],
            (_, result, _) =>
            {
                only = result;
                return Task.CompletedTask;
            },
            progress,
            cancellationToken).ConfigureAwait(false);

        return problem is not null ? new DocumentResult(null, [], problem) : only!;
    }

    /// <summary>One document to fetch, as its row described it.</summary>
    /// <param name="Key">The row's document postback argument — the portal's identity for it.</param>
    public sealed record DocumentRequest(string Key, PortalPostback Open, string? Title);

    /// <summary>
    /// Fetches several documents from one folder screen of one case.
    /// </summary>
    /// <remarks>
    /// The case is opened once and the folder re-entered between documents, which is what
    /// makes a sweep affordable. Opening a case is the expensive half of the route — home,
    /// the menu, the search, the row, and a check that the right case came up — while
    /// returning to the folder afterwards is a plain GET, because by then the portal is
    /// holding the case in the session. Fetching twenty documents one call at a time would
    /// walk that whole route twenty times.
    ///
    /// Each document is handed to <paramref name="onFetched"/> as it arrives rather than
    /// collected and returned at the end. A sweep of twenty documents interrupted at the
    /// nineteenth must keep the eighteen it already has.
    /// </remarks>
    /// <returns>
    /// Null when the run completed. Otherwise why nothing could be fetched at all — a case
    /// that would not open, or a folder that would not. Failures of a single document are
    /// reported through <paramref name="onFetched"/> instead, because the rest can go on.
    /// </returns>
    public async Task<string?> FetchDocumentsAsync(
        string caseNumber,
        Folder folder,
        IReadOnlyList<DocumentRequest> wanted,
        Func<DocumentRequest, DocumentResult, CancellationToken, Task> onFetched,
        IProgress<(int Done, int Total)>? progress = null,
        CancellationToken cancellationToken = default)
    {
        if (wanted.Count == 0) return null;

        var (url, expectedPath, labels, what) = FolderScreen(folder);

        PortalLog.Write($"מסמכים: תיק {caseNumber}, {what} — {wanted.Count} מסמכים.");

        string? opened;
        try
        {
            opened = await OpenCaseAsync(caseNumber, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            return ex.Message;
        }

        if (opened is not null) return opened;

        for (var index = 0; index < wanted.Count; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var request = wanted[index];

            DocumentResult result;
            try
            {
                // Re-entered for every document: opening one navigates to the viewer, and
                // the row's button only exists while its own list is on screen.
                var folderProblem = await OpenFolderAsync(
                    what, url, expectedPath, labels, cancellationToken).ConfigureAwait(false);

                // A folder that will not open is not this document's failure, it is every
                // remaining one's — so it ends the run rather than being recorded twenty
                // times against twenty documents.
                if (folderProblem is not null) return folderProblem;

                await WaitForDataGridAsync(what, cancellationToken).ConfigureAwait(false);

                result = await FetchOneAsync(request, progress, cancellationToken)
                    .ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                PortalLog.Write($"מסמך {request.Key}: חריגה — {ex.GetType().Name}: {ex.Message}");
                result = new DocumentResult(null, [], ex.Message);
            }

            await onFetched(request, result, cancellationToken).ConfigureAwait(false);
        }

        return null;
    }

    /// <summary>Where a folder screen lives, what it is called, and how to reach it.</summary>
    private (string Url, string ExpectedPath, string[] Labels, string What) FolderScreen(
        Folder folder) => folder switch
        {
            Folder.Pleas => (Pleas, "PleaDocumentsList", PleaLabels, "כתבי טענות"),
            Folder.Motions => (Motions, "MotionsAndInstructions", MotionLabels, "בקשות והחלטות"),
            Folder.Protocols => (Protocols, "ProtocolFileViewer", ProtocolLabels, "פרוטוקולים"),
            Folder.Decisions => (DecisionList, SharedDecisionPage, DecisionLabels, "החלטות בתיק"),
            Folder.Verdicts => (DecisionList, SharedDecisionPage, VerdictLabels, "פסקי דין"),
            _ => throw new ArgumentOutOfRangeException(nameof(folder)),
        };

    /// <summary>
    /// Collects one folder screen of a case that is already open.
    /// </summary>
    /// <remarks>
    /// Used for protocols, which — unlike pleas and motions — the API can also supply, and
    /// supplies better: real PDFs with a text layer rather than pictures of pages. So this
    /// runs only when the API would not serve the case at all, and the case is already
    /// open by then.
    /// </remarks>
    public async Task<PortalTable> CollectFolderAsync(
        Folder folder, CancellationToken cancellationToken = default)
    {
        var (url, expectedPath, labels, what) = FolderScreen(folder);

        try
        {
            return await CollectTableAsync(what, url, expectedPath, labels, cancellationToken, folder)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            PortalLog.Write($"{what}: חריגה — {ex.GetType().Name}: {ex.Message}");
            return new PortalTable { What = what, Problem = ex.Message };
        }
    }

    /// <summary>Clicks one row's document button and pulls the pages behind it.</summary>
    private async Task<DocumentResult> FetchOneAsync(
        DocumentRequest request,
        IProgress<(int Done, int Total)>? progress,
        CancellationToken cancellationToken)
    {
        var page = await browser
            .PostBackAsync(request.Open.Target, request.Open.Argument, cancellationToken)
            .ConfigureAwait(false);

        PortalLog.Write($"מסמך {request.Key}: אחרי הלחיצה — {page.Url} ({page.Title}).");

        var documentNumber = await FindViewerDocumentAsync(page, cancellationToken).ConfigureAwait(false);

        if (documentNumber is null)
        {
            return new DocumentResult(null, [],
                $"המסמך לא נפתח: אחרי הלחיצה הוצג הדף {PortalAddress.PageName(page.Url, page.Title)}, " +
                "ולא נמצא בו מזהה מסמך של המציג. אפשר לנסות שוב.");
        }

        PortalLog.Write($"מסמך {request.Key}: מזהה המציג {documentNumber}. מושך עמודים.");

        var pages = await new PortalPageMethods(browser)
            .FetchDocumentPagesAsync(documentNumber, progress, cancellationToken)
            .ConfigureAwait(false);

        PortalLog.Write($"מסמך {request.Key}: התקבלו {pages.Count} עמודים.");

        // Pages that did not arrive must not become a shorter document. A plea missing
        // its last page reads as a complete plea that simply ends.
        return pages.Count == 0
            ? new DocumentResult(documentNumber, [], "המציג לא החזיר אף עמוד עבור המסמך הזה.")
            : new DocumentResult(documentNumber, pages, null);
    }

    /// <summary>The viewer's document id, from the current page or from any frame of it.</summary>
    private async Task<string?> FindViewerDocumentAsync(PortalPage page, CancellationToken cancellationToken)
    {
        var direct = System.Text.RegularExpressions.Regex.Match(
            page.Url, "DocumentNumber=([0-9a-fA-F]{32})");

        if (direct.Success) return direct.Groups[1].Value;

        // The viewer can take a moment to become the current document, and it can land in
        // a frame rather than replacing the page.
        for (var attempt = 0; attempt < 20; attempt++)
        {
            try
            {
                var json = await browser.EvaluateAsync(
                    PortalScripts.FindViewerDocument, cancellationToken).ConfigureAwait(false);

                using var parsed = JsonDocument.Parse(json);
                var found = parsed.RootElement.GetProperty("documentNumber");

                if (found.ValueKind == JsonValueKind.String) return found.GetString();

                if (attempt == 19)
                {
                    PortalLog.Write(
                        "מסמך: לא נמצא מזהה מציג. כתובות שנבדקו — " +
                        string.Join(" · ", parsed.RootElement.GetProperty("urls")
                            .EnumerateArray().Select(u => u.GetString())));
                }
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch
            {
                // A page mid-navigation cannot answer; try again until the deadline.
            }

            await Task.Delay(TimeSpan.FromMilliseconds(500), cancellationToken).ConfigureAwait(false);
        }

        return null;
    }

    /// <summary>
    /// Opens a case, so that everything collected afterwards is about that case.
    /// </summary>
    /// <returns>Null when the case is open; otherwise why it is not.</returns>
    public async Task<string?> OpenCaseAsync(string caseNumber, CancellationToken cancellationToken)
    {
        var home = await browser.NavigateAsync(Home, cancellationToken).ConfigureAwait(false);
        if (home.HttpStatus != 200) return "דף הבית של הפורטל לא נטען.";

        // Whose case this is, before the list is asked for. A case belongs to one identity
        // and is absent from every other identity's list — so opening it under the wrong
        // one does not fail loudly, it reports a case that does not exist.
        //
        // Asserted here rather than once per session because the portal says so itself:
        // entering a case can change the active identity.
        if (Identity is not null)
        {
            var switched = await new PortalIdentities(browser)
                .SelectAsync(Identity, cancellationToken).ConfigureAwait(false);

            if (switched is not null) return switched;
        }

        await browser.PostBackAsync(MyCasesMenu, cancellationToken: cancellationToken)
            .ConfigureAwait(false);

        // The list renders empty until a search runs — reaching the screen is not the same
        // as holding the data.
        // From the month the case was opened in, not from 2000: the whole list is hundreds of
        // rows, and reading every page of it to find one row made each case slower to open.
        if (CasesFrom is { } fallback)
        {
            var from = PortalCaseListRange.SearchFromFor(caseNumber) ?? fallback;

            await PortalCaseListRange
                .ApplyAsync(browser, from, DateOnly.FromDateTime(DateTime.Today), cancellationToken)
                .ConfigureAwait(false);
        }

        await browser.PostBackAsync(SearchCases, cancellationToken: cancellationToken)
            .ConfigureAwait(false);

        await browser.WaitForRowsAsync(TimeSpan.FromSeconds(45), cancellationToken)
            .ConfigureAwait(false);

        var grid = await new PortalGridReader(browser)
            .ReadByHeaderAsync(["מספר תיק"], cancellationToken)
            .ConfigureAwait(false);

        if (grid is null) return "רשימת התיקים לא נקראה.";

        var wanted = CoreNumber(caseNumber);

        var row = grid.Rows.FirstOrDefault(r =>
            CoreNumber(r.Get("CaseDisplayIdentifier", "מספר תיק") ?? string.Empty) == wanted);

        PortalLog.Write(
            $"תיק {caseNumber}: רשימת התיקים שלי — {grid.Rows.Count} שורות" +
            (grid.Total is int t ? $" מתוך {t}" : string.Empty) +
            $"; השורה המבוקשת {(row is null ? "לא נמצאה" : "נמצאה")}.");

        if (row is null)
            // Names the identity, because "not in my cases" is only ever true of one
            // identity at a time — and the likeliest reason a case is missing is that it
            // belongs to another one.
            return $"התיק {caseNumber} לא נמצא ברשימת התיקים שלי בנט המשפט" +
                   (Identity is not null
                       ? $" תחת הזהות שנבחרה. ייתכן שהוא שייך לזהות אחרת."
                       : ". אם יש לכם כמה זהויות בנט המשפט, ייתכן שהוא שייך לאחת מהן.");

        // The postback on the case-number cell, not whichever the row happens to list
        // first. A row carries several — the case number, the documents link — and taking
        // any of them opened a different case entirely: the screens that followed were
        // filled with another case's sittings, correctly labelled and completely wrong.
        var open = FindOpenAction(row);
        if (open is null) return $"לא נמצאה דרך לפתוח את התיק {caseNumber} מתוך הרשימה.";

        PortalLog.Write($"תיק {caseNumber}: פותח דרך {open.Target} / {open.Argument}.");

        var page = await browser.PostBackAsync(open.Target, open.Argument, cancellationToken)
            .ConfigureAwait(false);

        PortalLog.Write(
            $"תיק {caseNumber}: אחרי הלחיצה — {page.Url} ({page.Title}), HTTP {page.HttpStatus}. " +
            (browser.Diagnostics ?? string.Empty));

        if (page.Title?.Trim() == "שגיאה")
            return $"הפורטל החזיר דף שגיאה בפתיחת התיק {caseNumber}.";

        // A click that did not leave the list did not open anything. The list page itself
        // prints every case number, so the text check below would pass on it — for the
        // wrong reason, and the folder screens read afterwards would then belong to
        // whichever case the session last held.
        if (page.Url.Contains("MyCasesListView", StringComparison.OrdinalIgnoreCase))
        {
            // Before concluding anything: the portal may be waiting for an answer rather
            // than refusing. A case that lists this card-holder in more than one capacity
            // opens a modal asking which, and the row's click does nothing more until it is
            // answered — which is indistinguishable from a refusal from out here.
            var standing = await AnswerStandingAsync(caseNumber, cancellationToken)
                .ConfigureAwait(false);

            if (standing.Problem is not null) return standing.Problem;

            if (standing.Page is null)
            {
                // No dialog. Ask the page what it has to say before describing our own half
                // of the exchange: נט המשפט answered this click, and the old message
                // reported only that the browser had not moved, which is true and is not
                // the reason.
                return await WhyNotOpenedAsync(caseNumber, open, cancellationToken)
                    .ConfigureAwait(false);
            }

            page = standing.Page;

            PortalLog.Write(
                $"תיק {caseNumber}: אחרי בחירת המעמד — {page.Url} ({page.Title}), " +
                $"HTTP {page.HttpStatus}.");

            if (page.Title?.Trim() == "שגיאה")
                return $"הפורטל החזיר דף שגיאה אחרי בחירת המעמד בתיק {caseNumber}.";

            if (page.Url.Contains("MyCasesListView", StringComparison.OrdinalIgnoreCase))
            {
                return $"נבחר המעמד בתיק {caseNumber} ואף על פי כן הדפדפן נשאר ברשימת " +
                       "התיקים, כלומר התיק לא נפתח.";
            }
        }

        // Verified, not assumed. Everything collected after this is attributed to this
        // case, so opening the wrong one does not fail — it produces another case's file
        // under this case's name, which is worse than collecting nothing.
        var showing = await ShowsCaseAsync(wanted, cancellationToken).ConfigureAwait(false);

        PortalLog.Write($"תיק {caseNumber}: אימות שהדף מציג את התיק — {(showing ? "עבר" : "נכשל")}.");

        return showing
            ? null
            : $"נפתח תיק אחר במקום {caseNumber}. לא נאסף מידע, כדי לא לשייך אותו לתיק הלא נכון.";
    }

    /// <summary>Picks the row action that opens the case.</summary>
    private static PortalPostback? FindOpenAction(PortalRow row)
    {
        foreach (var candidate in new[] { "CaseDisplayIdentifier", "מספר תיק", "CaseName", "שם התיק" })
        {
            if (row.Actions.TryGetValue(candidate, out var direct)) return direct;

            var byLabel = row.Labels.FirstOrDefault(l =>
                l.Value.Replace(" ", "").Contains(candidate.Replace(" ", ""), StringComparison.Ordinal));

            if (byLabel.Key is not null && row.Actions.TryGetValue(byLabel.Key, out var found))
                return found;
        }

        return null;
    }

    /// <summary>
    /// The נט המשפט identity this case belongs to, or null to use whichever is in force.
    ///
    /// A case is only in the list of the identity it belongs to. Asked for by number under
    /// the wrong one, it is simply absent — which reads as a case that does not exist
    /// rather than one being looked for as the wrong person.
    /// </summary>
    public string? Identity { get; init; }

    /// <summary>
    /// Whether, and from when, the case list is searched when opening a case. Null leaves the form's
    /// own range — one year back — in which an older case is simply not listed. Otherwise the search
    /// starts from the case's own opening month when its number gives one, and from this date when
    /// it does not.
    /// </summary>
    public DateOnly? CasesFrom { get; init; } = PortalCaseListRange.DefaultFrom;

    /// <summary>How long to give the folder screen to draw its case banner.</summary>
    internal TimeSpan ShowsCaseTimeout { get; init; } = TimeSpan.FromSeconds(20);

    /// <summary>
    /// Whether the page now open is showing the case we asked for.
    /// </summary>
    /// <remarks>
    /// Asked repeatedly, not once. The case number on a folder screen sits in the banner
    /// grid, which the portal renders after the page has loaded — the recorded
    /// CaseDetails.aspx does not contain the number in its HTML at all. A single check the
    /// instant navigation completed was therefore answered by a page that had not yet
    /// drawn the thing being checked, and read "another case" where there was none yet.
    ///
    /// Read from the whole page rather than a 600-character sample, which the upper menu
    /// alone can fill.
    /// </remarks>
    /// <summary>What answering the standing dialog came to.</summary>
    /// <param name="Problem">
    /// Set when there is a dialog and it could not be answered honestly. This is the one to
    /// show: it names what the portal asked and why nothing was chosen.
    /// </param>
    /// <param name="Page">
    /// The page the confirmation produced. Null together with <paramref name="Problem"/>
    /// means there was no dialog at all, and the click failed for some other reason.
    /// </param>
    private readonly record struct StandingAnswer(string? Problem, PortalPage? Page);

    /// <summary>
    /// Answers "בחר את מעמדך בתיק", when נט המשפט asks it.
    /// </summary>
    /// <remarks>
    /// A case that lists the same card-holder in more than one capacity — an association and
    /// the private person behind it — will not open until the portal is told which. The row's
    /// click raises a modal and does nothing else, so three cases in a live practice read as
    /// permanently refused while the portal was simply waiting for an answer. The diagnostic
    /// in <see cref="WhyNotOpenedAsync"/> is what found it: the click had reached a visible,
    /// correctly matched control, and the page was showing a question.
    ///
    /// The option is matched against the identity this case is being collected under, and
    /// nothing is chosen unless one matches. That is the dialog's own instruction: it warns
    /// that the choice "עשויה להשפיע/לשנות את זהותך באתר", so a wrong pick does not fail —
    /// it opens the case as somebody else and files everything collected afterwards under
    /// the wrong capacity, which is the same class of error as opening the wrong case.
    /// </remarks>
    private async Task<StandingAnswer> AnswerStandingAsync(
        string caseNumber, CancellationToken cancellationToken)
    {
        JsonDocument? parsed;

        try
        {
            var json = await browser
                .EvaluateAsync(PortalScripts.ReadStandingDialog, cancellationToken)
                .ConfigureAwait(false);

            parsed = JsonDocument.Parse(json);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            // Reading the page failed, which says nothing about whether a dialog is up.
            // Fall through to the diagnostic rather than invent an answer.
            PortalLog.Write($"תיק {caseNumber}: בדיקת חלון בחירת המעמד נכשלה — {ex.Message}");
            return new StandingAnswer(null, null);
        }

        using var dialog = parsed;
        var root = dialog.RootElement;

        // Every field asked for rather than assumed. This runs on whatever page the click
        // left behind, and a page that answers something other than this script's shape
        // means there is no dialog — not that the collection should end in an exception.
        if (root.ValueKind != JsonValueKind.Object
            || !root.TryGetProperty("found", out var isUp)
            || isUp.ValueKind != JsonValueKind.True
            || !root.TryGetProperty("choices", out var offered)
            || offered.ValueKind != JsonValueKind.Array)
        {
            return new StandingAnswer(null, null);
        }

        var choices = offered.EnumerateArray()
            .Select(c => new StandingChoice(
                c.TryGetProperty("kind", out var kind) ? kind.GetString() ?? "radio" : "radio",
                c.TryGetProperty("index", out var index) ? index.GetInt32() : -1,
                c.TryGetProperty("value", out var value) ? value.GetString() ?? string.Empty : string.Empty,
                c.TryGetProperty("label", out var label) ? label.GetString() ?? string.Empty : string.Empty,
                c.TryGetProperty("posts", out var posts) && posts.ValueKind == JsonValueKind.True))
            .Where(c => c.Label.Length > 0 && c.Index >= 0)
            .ToList();

        List<JsonElement> offeredButtons =
            root.TryGetProperty("buttons", out var fromPage)
            && fromPage.ValueKind == JsonValueKind.Array
                ? [.. fromPage.EnumerateArray()]
                : [];

        var buttons = offeredButtons
            .Select(b => new StandingButton(
                b.TryGetProperty("label", out var label) ? label.GetString() ?? string.Empty : string.Empty,
                b.TryGetProperty("target", out var target) ? target.GetString() : null,
                b.TryGetProperty("argument", out var arg) ? arg.GetString() ?? string.Empty : string.Empty))
            .Where(b => b.Label.Length > 0)
            .ToList();

        // How far above the options the buttons were found, and what else the page offers
        // when they were not found at all. The first live run reported an empty button list
        // and nothing to explain it, which is a round of the user's time for a line of log.
        var climbed = root.TryGetProperty("climbed", out var levels) ? levels.GetInt32() : 0;

        var elsewhere = root.TryGetProperty("elsewhere", out var others)
                        && others.ValueKind == JsonValueKind.Array
            ? others.EnumerateArray().Select(o => o.GetString() ?? string.Empty).ToList()
            : [];

        PortalLog.Write(
            $"תיק {caseNumber}: נט המשפט מבקש לבחור מעמד — אפשרויות: " +
            string.Join(" · ", choices.Select(c => $"[{c.Index}] {c.Label}{(c.Posts ? " (שולח בעצמו)" : string.Empty)}")) +
            $"; כפתורים ({(climbed < 0 ? "לא נמצאו" : $"{climbed} רמות מעל")}): " +
            string.Join(" · ", buttons.Select(b => $"{b.Label} → {b.Target ?? "—"}")) +
            (elsewhere.Count > 0 ? $"; מה שכן יש בדף: {string.Join(" · ", elsewhere)}" : string.Empty));

        var asked = $"נט המשפט מבקש לבחור מעמד בתיק {caseNumber}";

        if (choices.Count == 0)
            return new StandingAnswer($"{asked}, והאפשרויות לא נקראו מהדף.", null);

        // Who this case is being collected as. Without it there is nothing to match the
        // options against, and matching against nothing is guessing.
        var wanted = await ActingIdentityLabelAsync(cancellationToken).ConfigureAwait(false);

        // An exact name first, and containment only as a fallback — because one option's
        // name can sit inside another's. The association is written out as the association
        // followed by the id number of the person behind it, so the private person's own
        // option is a substring of it: matched loosely and taken greedily, a case belonging
        // to the person would be opened as the association.
        var candidates = choices.Where(c => Bare(c.Label) == Bare(wanted ?? string.Empty)).ToList();
        if (candidates.Count == 0 && wanted is not null)
            candidates = choices.Where(c => Same(c.Label, wanted)).ToList();

        var match = wanted is not null && candidates.Count == 1 ? candidates[0] : null;

        if (match is null)
        {
            // Deliberately not a guess, and deliberately not silent: the options are named
            // so the person reading this can tell which identity the case wants.
            PortalLog.Write(
                $"תיק {caseNumber}: {candidates.Count} אפשרויות תואמות את הזהות " +
                $"'{wanted ?? "—"}'. לא נבחר דבר.");

            return new StandingAnswer(
                $"{asked}. האפשרויות שהוצעו: {string.Join(" · ", choices.Select(c => c.Label))}. " +
                (wanted is null
                    ? "לא ניתן היה לקרוא באיזו זהות התיק נאסף, ולכן לא נבחרה אף אפשרות."
                    : candidates.Count > 1
                        ? $"יותר מאחת מהן מתאימה לזהות שהתיק נאסף בה ('{wanted}'), ולכן לא " +
                          "נבחרה אף אפשרות — בחירה שגויה משנה את הזהות באתר."
                        : $"אף אחת מהן אינה הזהות שהתיק נאסף בה ('{wanted}'), ולכן לא נבחרה אף " +
                          "אפשרות — בחירה שגויה משנה את הזהות באתר. בחרו לתיק את הזהות הנכונה " +
                          "במסך התיקים."),
                null);
        }

        // A closed list of words, for the same reason the search button is found from one:
        // this runs unattended against a live court system, and "press the primary-looking
        // button" is how an automation ends up pressing הגשה. ביטול is on this dialog.
        var confirm = buttons.FirstOrDefault(b => b.Label is "אישור" or "אשר" or "המשך");

        if (confirm?.Target is null)
        {
            return new StandingAnswer(
                $"{asked}, ולא נמצא בחלון כפתור אישור שניתן ללחוץ עליו. " +
                (buttons.Count > 0
                    ? $"הכפתורים שבחלון: {string.Join(" · ", buttons.Select(b => b.Label))}."
                    : "לא נמצאו כפתורים בחלון כלל."),
                null);
        }

        PortalLog.Write($"תיק {caseNumber}: בוחר מעמד '{match.Label}' ומאשר ב-'{confirm.Label}'.");

        var chosen = await browser
            .EvaluateAsync(PortalScripts.ChooseStanding(match.Kind, match.Index), cancellationToken)
            .ConfigureAwait(false);

        using (var result = JsonDocument.Parse(chosen))
        {
            if (!result.RootElement.GetProperty("ok").GetBoolean())
            {
                var why = result.RootElement.TryGetProperty("why", out var w) ? w.GetString() : null;
                PortalLog.Write($"תיק {caseNumber}: סימון המעמד נכשל — {why}");

                return new StandingAnswer(
                    $"{asked}, ולא ניתן היה לסמן את האפשרות '{match.Label}' בדף.", null);
            }
        }

        try
        {
            // The confirm is a postback like everything else here, so it is fired the way
            // everything else here is fired — and waited for. Clicking it from script would
            // leave nothing to wait on, and the next read would run against a page that is
            // being replaced.
            var page = await browser
                .PostBackAsync(confirm.Target, confirm.Argument, cancellationToken)
                .ConfigureAwait(false);

            PortalLog.Write($"תיק {caseNumber}: מעמד '{match.Label}' נבחר ואושר.");
            return new StandingAnswer(null, page);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (PortalUnavailableException ex)
        {
            PortalLog.Write($"תיק {caseNumber}: אישור המעמד לא הגיב — {ex.Message}");

            return new StandingAnswer(
                $"{asked}. המעמד '{match.Label}' נבחר, ונט המשפט לא השיב לאישור. אפשר לנסות שוב.",
                null);
        }
    }

    /// <summary>One capacity the standing dialog offers.</summary>
    private sealed record StandingChoice(
        string Kind, int Index, string Value, string Label, bool Posts);

    /// <summary>One button in the standing dialog, with the address it posts to.</summary>
    private sealed record StandingButton(string Label, string? Target, string Argument);

    /// <summary>
    /// The identity this collection is running as, by the portal's own name for it.
    /// </summary>
    private async Task<string?> ActingIdentityLabelAsync(CancellationToken cancellationToken)
    {
        var list = await new PortalIdentities(browser).ReadAsync(cancellationToken)
            .ConfigureAwait(false);

        if (list.Problem is not null)
        {
            PortalLog.Write($"בחירת מעמד: לא ניתן לקרוא את הזהות הפעילה — {list.Problem}");
            return null;
        }

        // Identity is what the case is tracked under and was asserted at the top of
        // OpenCaseAsync; Selected is what the page says it is now. They agree unless the
        // switch silently did not take, and in that case the page is the truth.
        var value = Identity ?? list.Selected;
        return list.Identities.FirstOrDefault(i => i.Value == value)?.Label;
    }

    /// <summary>
    /// Whether an offered capacity is the identity we are acting as.
    /// </summary>
    /// <remarks>
    /// Containment rather than equality, and punctuation removed from both sides: the
    /// dialog spells an option out more fully than the header's picker does — the same
    /// association, followed by the id number behind it — and quotes, brackets and hyphens
    /// move between the two renderings.
    /// </remarks>
    private static bool Same(string offered, string identity)
    {
        var a = Bare(offered);
        var b = Bare(identity);
        return b.Length > 0 && a.Contains(b, StringComparison.Ordinal);
    }

    private static string Bare(string value) =>
        System.Text.RegularExpressions.Regex.Replace(value, @"[\s""'\u05f4\u05f3()\[\]\-]", string.Empty);

    /// <summary>
    /// Why the click left the browser on the case list, in נט המשפט's words where it has any.
    /// </summary>
    /// <remarks>
    /// Three cases were reaching this and reporting the same sentence, which named our own
    /// action and nothing about the court's answer. It is not one situation:
    ///
    /// <list type="bullet">
    /// <item>The page is showing a message. That is the answer, and it belongs on screen
    /// verbatim — it is the court's wording, not ours to summarise.</item>
    /// <item>The row's control was there and clicked and the server simply re-rendered the
    /// list. That is a refusal without words, and saying so plainly is the honest report.</item>
    /// <item>The control was not visible, or several carry the same postback. Then the
    /// click may never have reached the page, which is our fault and not the court's, and
    /// the counts say which.</item>
    /// </list>
    ///
    /// Whatever comes back is logged in full. Everything about this failure has had to be
    /// inferred from an absence until now.
    /// </remarks>
    private async Task<string> WhyNotOpenedAsync(
        string caseNumber, PortalPostback open, CancellationToken cancellationToken)
    {
        var stayed =
            $"הלחיצה על שורת התיק {caseNumber} לא פתחה אותו — הדפדפן נשאר ברשימת התיקים.";

        try
        {
            var json = await browser
                .EvaluateAsync(PortalScripts.WhyNotOpened(open.Target, open.Argument), cancellationToken)
                .ConfigureAwait(false);

            using var parsed = JsonDocument.Parse(json);
            var root = parsed.RootElement;

            var messages = root.GetProperty("messages").EnumerateArray()
                .Select(m => m.GetString())
                .Where(m => !string.IsNullOrWhiteSpace(m))
                .Select(m => m!.Trim())
                .ToList();

            var anchors = root.GetProperty("anchors").GetInt32();
            var anyVisible = root.TryGetProperty("anyVisible", out var v) && v.ValueKind == JsonValueKind.True;

            PortalLog.Write(
                $"תיק {caseNumber}: לא נפתח — בקרים תואמים: {anchors}, גלוי: {anyVisible}; " +
                $"הודעות בדף: {(messages.Count == 0 ? "אין" : string.Join(" | ", messages))}");

            if (messages.Count > 0)
            {
                // The portal's own words. Not paraphrased: this is the only place a reason
                // exists, and a summary of a message nobody has catalogued would be a guess
                // presented as a finding.
                return $"נט המשפט לא פתח את התיק {caseNumber} והשיב: " +
                       $"\"{string.Join(" · ", messages)}\"";
            }

            if (anchors > 0 && !anyVisible)
            {
                // Our side, not theirs. Worth separating: this one is fixable here.
                return $"{stayed} הבקר שנלחץ אינו גלוי בדף, ולכן ייתכן שהלחיצה לא הגיעה אליו.";
            }

            return $"{stayed} נט המשפט החזיר את הרשימה בלי הודעה — כלומר סירב לפתוח את התיק " +
                   "בלי לומר מדוע. אם התיק חסוי או מוגבל, זו ההתנהגות הצפויה.";
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            PortalLog.Write($"תיק {caseNumber}: בדיקת הסיבה נכשלה — {ex.Message}");
            return stayed;
        }
    }

    private async Task<bool> ShowsCaseAsync(string wanted, CancellationToken cancellationToken)
    {
        // The bare number as the portal might print it: with the two-digit year it was
        // asked for, and with the four-digit one some screens use.
        var needles = new List<string> { wanted };
        var fourDigit = System.Text.RegularExpressions.Regex.Replace(wanted, @"-(\d{2})$", "-20$1");
        if (fourDigit != wanted) needles.Add(fourDigit);

        var deadline = DateTimeOffset.UtcNow + ShowsCaseTimeout;

        while (true)
        {
            try
            {
                var json = await browser.EvaluateAsync(
                    PortalScripts.ContainsText(needles), cancellationToken).ConfigureAwait(false);

                using var page = JsonDocument.Parse(json);
                if (page.RootElement.GetProperty("found").GetBoolean()) return true;
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch
            {
                // A check that cannot run must not pass. Attributing another case's file to
                // this one is the failure being guarded against. Tried again until the
                // deadline, because a page mid-render can also fail to answer.
            }

            if (DateTimeOffset.UtcNow >= deadline) return false;
            await Task.Delay(TimeSpan.FromMilliseconds(500), cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Reads the open case's sittings from the calendar's page method.
    /// </summary>
    /// <remarks>
    /// "All" rather than "up to date": the up-to-date list drops sittings that have already
    /// happened, and a case file that shows only what is ahead is missing half its history.
    /// </remarks>
    public async Task<List<PortalSitting>> CollectSittingsAsync(CancellationToken cancellationToken)
    {
        var collectedAt = DateTimeOffset.Now;

        var json = await new PortalPageMethods(browser)
            .CallAsync(PortalPageMethods.Methods.AllSittings, cancellationToken: cancellationToken)
            .ConfigureAwait(false);

        if (json.ValueKind != JsonValueKind.Array) return [];

        return [.. json.EnumerateArray().Select(s => ToSitting(s, collectedAt))];
    }

    private static PortalSitting ToSitting(JsonElement element, DateTimeOffset collectedAt)
    {
        string? Text(string name) =>
            element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
                ? value.GetString()?.Trim() is { Length: > 0 } text ? text : null
                : null;

        var date = Text("MeetingDate") ?? string.Empty;
        var start = Text("StartTime");

        return new PortalSitting
        {
            Date = date,
            StartTime = start,
            FinishTime = Text("FinishTime"),
            SittingType = Text("SittingTypeName"),
            Status = Text("SittingActivityStatusName"),
            Judges = Text("UserList"),
            PleaMotionNumber = Text("PleaMotionNumber"),
            PostponedReason = Text("PostponedRejectionReasonName"),
            // The portal writes an empty string for "no protocol" rather than a flag.
            HasProtocol = !string.IsNullOrWhiteSpace(Text("IsProtocolExist")),
            StartsAt = PortalMapper.ParseWhen(date, start),
            CollectedAt = collectedAt,
        };
    }

    /// <summary>Opens a screen of the open case and reads its grid as-is.</summary>
    private async Task<PortalTable> CollectTableAsync(
        string what, string url, string expectedPath, string[] folderLabels,
        CancellationToken cancellationToken, Folder? folder = null)
    {
        var opened = await OpenFolderAsync(what, url, expectedPath, folderLabels, cancellationToken)
            .ConfigureAwait(false);

        if (opened is not null) return new PortalTable { What = what, Problem = opened };

        GridContent? grid;
        try
        {
            grid = await WaitForDataGridAsync(what, cancellationToken).ConfigureAwait(false);
        }
        catch (PortalUnavailableException ex)
        {
            // Never an empty list. Telling a lawyer a case has no pleas because a page
            // would not load is the failure that does not look like one.
            PortalLog.Write($"{what}: הרשת לא התמלאה — {ex.Message}");
            return new PortalTable { What = what, Problem = ex.Message };
        }

        if (grid is null)
        {
            PortalLog.Write($"{what}: הדף דיווח שאין רשומות.");
            return new PortalTable { What = what };
        }

        PortalLog.Write(
            $"{what}: נקראו {grid.Rows.Count} שורות" +
            (grid.Total is int total ? $" מתוך {total}" : string.Empty) +
            $"; עמודות: {string.Join(" | ", grid.Headers)}" +
            (grid.Problem is not null ? $"; בעיה: {grid.Problem}" : string.Empty));

        if (folder is { } screen && PortalAttachments.StoreFor(screen) is { } store)
            await ReadAttachmentsAsync(what, screen, store, grid.Rows, cancellationToken).ConfigureAwait(false);

        return new PortalTable
        {
            What = what,
            Headers = grid.Headers,
            Rows = grid.Rows,
            Total = grid.Total,
            Problem = grid.Problem,
        };
    }

    /// <summary>
    /// Hangs each row's attachments on it, from the screen's hidden data store.
    /// </summary>
    /// <remarks>
    /// A store that cannot be read leaves every row's attachments null — "not read" — and says
    /// so in the log. It never becomes an empty list: that would be every motion in the case
    /// shown as filed without its נספחים.
    /// </remarks>
    private async Task ReadAttachmentsAsync(
        string what, Folder folder, string store, IReadOnlyList<PortalRow> rows,
        CancellationToken cancellationToken)
    {
        string? value = null;
        try
        {
            var json = await browser.EvaluateAsync(PortalScripts.ReadArrayStore(store), cancellationToken)
                .ConfigureAwait(false);

            using var parsed = JsonDocument.Parse(json);
            if (parsed.RootElement.GetProperty("found").GetBoolean())
                value = parsed.RootElement.GetProperty("value").GetString();
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            PortalLog.Write($"{what}: נספחים — המאגר {store} לא נקרא: {ex.Message}");
            return;
        }

        var found = PortalAttachments.Attach(folder, rows, value);
        var matched = rows.Count(r => r.Attachments is not null);

        PortalLog.Write(found is null
            ? $"{what}: נספחים — המאגר {store} לא נמצא בדף או שאינו קריא. הנספחים לא נקראו."
            : $"{what}: נספחים — {found} נספחים ב-{matched} מתוך {rows.Count} שורות.");

        foreach (var line in PortalAttachments.DescribeUnopened(folder, rows, value))
            PortalLog.Write($"{what}: {line}");
    }

    /// <summary>
    /// Opens one of the open case's folder screens.
    /// </summary>
    /// <remarks>
    /// The URL is tried first and is usually not enough. נט המשפט answers a direct GET for
    /// a folder screen with a redirect back to the case's details page — 200, a real page,
    /// the right case — and the screen's own list is simply not on it. A live run read that
    /// page and reported "no data table found" for both pleas and motions; nothing about it
    /// looked like a redirect.
    ///
    /// So the fallback is the route a person takes: the case's folder tree, whose links are
    /// __doPostBack anchors with no stable id, matched by the name they show.
    /// </remarks>
    /// <returns>Null when the screen is open; otherwise why it is not.</returns>
    private async Task<string?> OpenFolderAsync(
        string what, string url, string expectedPath, string[] labels,
        CancellationToken cancellationToken)
    {
        var page = await browser.NavigateAsync(url, cancellationToken).ConfigureAwait(false);

        PortalLog.Write($"{what}: GET → {page.Url} ({page.Title}), HTTP {page.HttpStatus}.");

        if (page.HttpStatus != 200 && page.HttpStatus != 0)
            return $"המסך '{what}' לא נטען ({page.ErrorStatus ?? page.HttpStatus.ToString()}).";

        // Arriving is enough for every screen with an address of its own. The decision page
        // is two folders at one address, so landing on it says nothing about which one is
        // showing; the tree decides that.
        if (Arrived(page, expectedPath) && expectedPath != SharedDecisionPage) return null;

        // Redirected away. Find the folder tree's own link and click that instead.
        var json = await browser.EvaluateAsync(
            PortalScripts.FindPostback(labels), cancellationToken).ConfigureAwait(false);

        using var found = JsonDocument.Parse(json);
        var root = found.RootElement;

        var offered = root.TryGetProperty("candidates", out var list)
            ? string.Join(" · ", list.EnumerateArray().Select(c => c.GetString()))
            : string.Empty;

        if (!root.GetProperty("found").GetBoolean())
        {
            PortalLog.Write($"{what}: לא נמצא קישור בתפריט התיקייה. מה שכן הוצע: {offered}");

            return $"המסך '{what}' לא נפתח: הפורטל החזיר את דף פרטי התיק, ובתפריט התיקייה " +
                   $"לא נמצא קישור בשם {string.Join(" / ", labels)}. ייתכן שמבנה הדף השתנה.";
        }

        var target = root.GetProperty("target").GetString() ?? string.Empty;
        var argument = root.GetProperty("argument").GetString() ?? string.Empty;
        var label = root.GetProperty("label").GetString();

        PortalLog.Write($"{what}: נפתח דרך הקישור '{label}' → {target} / {argument}.");

        page = await browser.PostBackAsync(target, argument, cancellationToken).ConfigureAwait(false);

        PortalLog.Write($"{what}: אחרי הלחיצה — {page.Url} ({page.Title}), HTTP {page.HttpStatus}.");

        if (Arrived(page, expectedPath)) return null;

        return $"המסך '{what}' לא נפתח: הלחיצה על '{label}' הובילה ל-{page.Url} ({page.Title}).";
    }

    /// <summary>Whether the browser is on the screen that was asked for, and not an error.</summary>
    private static bool Arrived(PortalPage page, string expectedPath) =>
        !page.Blocked
        && page.Title?.Trim() != "שגיאה"
        && page.Url.Contains(expectedPath, StringComparison.OrdinalIgnoreCase);

    /// <summary>How long to give a folder screen's grid to fill.</summary>
    internal TimeSpan GridTimeout { get; init; } = TimeSpan.FromSeconds(45);

    /// <summary>
    /// Waits for the screen's own list, and reads it.
    /// </summary>
    /// <remarks>
    /// Not <see cref="IPortalBrowser.WaitForRowsAsync"/>, which totals every grid on the
    /// page. Every folder screen carries the case banner first, and the banner is a
    /// populated grid — so the total is non-zero from the moment the page loads, the wait
    /// returns immediately, and the read that follows happens against a list that has not
    /// drawn yet. This waits for a grid that is not the banner.
    /// </remarks>
    /// <returns>The grid, or null when the page genuinely reported no records.</returns>
    private async Task<GridContent?> WaitForDataGridAsync(string what, CancellationToken cancellationToken)
    {
        var deadline = DateTimeOffset.UtcNow + GridTimeout;
        var lastSummary = "—";

        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var json = await browser.EvaluateAsync(PortalScripts.GridSummary, cancellationToken)
                .ConfigureAwait(false);

            using var parsed = JsonDocument.Parse(json);
            var root = parsed.RootElement;

            var grids = root.GetProperty("grids").EnumerateArray()
                .Select(g => (
                    Index: g.GetProperty("index").GetInt32(),
                    Rows: g.GetProperty("rows").GetInt32(),
                    Headers: g.GetProperty("headers").EnumerateArray()
                        .Select(h => h.GetString() ?? string.Empty).ToArray()))
                .ToList();

            lastSummary = string.Join(" · ", grids.Select(g =>
                $"[{g.Index}] {g.Rows} שורות: {string.Join(" | ", g.Headers)}"));

            var data = grids.FirstOrDefault(g =>
                g.Rows > 0 && !PortalGridReader.IsCaseBanner(g.Headers));

            if (data.Headers is not null)
            {
                // Found rows, but they arrive in batches. Let the count settle before
                // reading, or the list is read half-drawn and reported as complete.
                await Task.Delay(TimeSpan.FromMilliseconds(600), cancellationToken)
                    .ConfigureAwait(false);

                PortalLog.Write($"{what}: רשתות בדף — {lastSummary}");

                return await new PortalGridReader(browser)
                    .ReadAtAsync(data.Index, cancellationToken)
                    .ConfigureAwait(false);
            }

            // "No records" is a real answer and must not be waited out to a timeout. Only
            // trusted once the banner is the sole populated grid — before that the page is
            // still drawing, and its "no records" placeholder is still on screen.
            if (root.GetProperty("empty").GetBoolean())
            {
                PortalLog.Write($"{what}: אין רשומות. רשתות בדף — {lastSummary}");
                return null;
            }

            if (DateTimeOffset.UtcNow >= deadline)
            {
                throw new PortalUnavailableException(
                    $"רשימת '{what}' לא הופיעה בזמן שהוקצב. מה שהיה בדף: {lastSummary}");
            }

            await Task.Delay(TimeSpan.FromMilliseconds(500), cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Reduces a case number to what identifies it.
    ///
    /// The portal prints the case type into the same cell — "80001-05-26 עת״מ" — and the
    /// application keys cases by number alone, so comparing them as written never matches.
    /// </summary>
    public static string CoreNumber(string value) =>
        System.Text.RegularExpressions.Regex.Match(value, @"\d{1,6}-\d{2}-\d{2,4}") is { Success: true } m
            ? System.Text.RegularExpressions.Regex.Replace(m.Value, @"-(\d{2})(\d{2})$", "-$2")
            : value.Trim();
}
