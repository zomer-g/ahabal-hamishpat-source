using System.Text.Json;

namespace Ahabal.Core.Portal;

/// <summary>A row read from a portal grid, keyed by the grid's own column ids.</summary>
public sealed class PortalRow
{
    /// <summary>
    /// Cell values, keyed by ag-Grid's col-id — the application's own name for the column
    /// (CaseName, StartTime, SittingActivityStatusName).
    ///
    /// Keyed by id rather than by the visible Hebrew header because the header text
    /// carries the grid's sort badge inside it and moves when a user reorders columns.
    /// The id is what נט המשפט itself calls the field.
    /// </summary>
    public Dictionary<string, string> Fields { get; init; } = [];

    /// <summary>The Hebrew label for each column id, for display.</summary>
    public Dictionary<string, string> Labels { get; init; } = [];

    /// <summary>Postback targets found in the row's cells — how to open the item.</summary>
    public Dictionary<string, PortalPostback> Actions { get; init; } = [];

    /// <summary>
    /// The row's attachments (נספחים), from the screen's own data store.
    /// </summary>
    /// <remarks>
    /// Null means they were not read — the store was missing, or no entry in it matched this
    /// row — and an empty list means the screen said there are none. The two are kept apart
    /// because "not read" shown as "none" is a motion that looks as if it was filed bare.
    /// </remarks>
    public List<PortalAttachment>? Attachments { get; set; }

    /// <summary>
    /// The row's own id in its screen's store — EntityID on motions, DecisionID on the decision
    /// screens. Null when the store was not read.
    /// </summary>
    /// <remarks>
    /// A decision given on a motion is listed twice: under the motion, as an entry whose
    /// EntityID is the decision's id, and on "החלטות בתיק" with that same DecisionID. This is
    /// what lets the case show it once.
    /// </remarks>
    public string? StoreId { get; set; }

    /// <summary>
    /// Looks a value up by column id or by visible label, whichever the caller knows.
    /// </summary>
    public string? Get(params string[] candidates)
    {
        foreach (var candidate in candidates)
        {
            if (Fields.TryGetValue(candidate, out var direct) && !string.IsNullOrWhiteSpace(direct))
                return direct.Trim();

            // By label: the header may carry padding and a sort marker, so this is a
            // contains-match on the collapsed text rather than an equality test.
            var byLabel = Labels.FirstOrDefault(l =>
                l.Value.Replace(" ", "").Contains(candidate.Replace(" ", ""), StringComparison.Ordinal));

            if (byLabel.Key is not null &&
                Fields.TryGetValue(byLabel.Key, out var labelled) &&
                !string.IsNullOrWhiteSpace(labelled))
            {
                return labelled.Trim();
            }
        }

        return null;
    }

    /// <summary>
    /// Whether this is the same record as another, used to tell a page that turned from
    /// one that did not.
    /// </summary>
    public bool SameAs(PortalRow other) =>
        Fields.Count == other.Fields.Count &&
        Fields.All(f => other.Fields.TryGetValue(f.Key, out var v) && v == f.Value);
}

public sealed record PortalPostback(string Target, string Argument);

/// <summary>One attachment (נספח) of a row on a folder screen, as the screen's store lists it.</summary>
/// <param name="Number">Its position under the row, from 1.</param>
/// <param name="DocumentId">The attachment's own document id in נט המשפט.</param>
/// <param name="Description">"תאור הנספח". Often empty.</param>
/// <param name="PresentedAt">The date the screen shows, exactly as it gave it.</param>
/// <param name="MediaType">"מסמך", or a recording. Part of the postback that opens it.</param>
/// <param name="Published">
/// Whether the screen offers it for viewing at all. An unpublished attachment has no button,
/// and <paramref name="Open"/> is null.
/// </param>
/// <param name="Open">The postback the screen's own eye button sends, or null.</param>
/// <param name="Label">
/// What it is, when it is not a נספח — "תמליל הדיון" for a protocol's transcript. Null for an
/// ordinary attachment, which is called by its number.
/// </param>
public sealed record PortalAttachment(
    int Number,
    long DocumentId,
    string? Description,
    string? PresentedAt,
    string? MediaType,
    bool Published,
    PortalPostback? Open,
    string? Label = null);

/// <summary>What a collection attempt produced.</summary>
public sealed class PortalResult
{
    public required string What { get; init; }
    public required bool Success { get; init; }

    /// <summary>Set when the page could not be read. The UI shows this rather than an empty list.</summary>
    public string? Problem { get; init; }

    /// <summary>
    /// What the page actually looked like when a read failed.
    ///
    /// Without it a failure says only "no rows appeared", which is true of a page that
    /// is still loading, a page whose markup changed, and a page that is waiting for
    /// search criteria to be submitted — three different problems with three different
    /// fixes. Captured only on failure; there is nothing to diagnose on success.
    /// </summary>
    public string? PageDescription { get; init; }

    public List<string> Headers { get; init; } = [];

    /// <summary>
    /// How many rows the grid says exist in total, from its paging summary.
    ///
    /// Null when the page does not report one — in which case the rows collected may be
    /// only the first page, and <see cref="Problem"/> says so.
    /// </summary>
    public int? Total { get; init; }
    public List<PortalRow> Rows { get; init; } = [];
    public DateTimeOffset CollectedAt { get; init; } = DateTimeOffset.Now;

    /// <summary>
    /// True when the grid reported no records, as opposed to failing to load. The
    /// difference matters: one is "you have no hearings", the other is "we could not tell".
    /// </summary>
    public bool GenuinelyEmpty { get; init; }
}

/// <summary>
/// Collects from the נט המשפט portal what the SOAP API cannot give.
///
/// Three of these have no API operation at all — the case list with its case *names*,
/// hearings across every case, and a judge's day. The others the API refuses outright.
///
/// The navigation is fixed by how the portal works, not by preference. Deep pages do not
/// open by URL: asking for CalendarSittingDay.aspx directly returns a page titled
/// "שגיאה" even with a valid session. Every screen is reached by clicking the upper menu
/// on the home page, so that is where each collection starts.
///
/// See docs/PORTAL-MAP.md for the scan this is built on.
/// </summary>
public sealed class PortalCollector(IPortalBrowser browser)
{
    /// <summary>
    /// Where every collection starts.
    ///
    /// HomePage.aspx, not PersonalAreaPage.aspx. The personal area looked like the right
    /// door — it is where a lawyer's own material lives — but live runs had it answer
    /// ConnectionAborted again and again, while the home page loads reliably and carries
    /// the entire upper menu: התיקים שלי, הדיונים שלי, דיונים לשופט ליום דיונים, and the
    /// rest. Those menu targets were read off this page, so this is also the page whose
    /// ViewState they belong to.
    /// </summary>
    ///
    /// On the browser's own application root, which is not the card's for a national-identity
    /// session.
    private string PortalHome => browser.ApplicationRoot + "HomePage.aspx";

    /// <summary>
    /// The menu targets, read off the live page rather than guessed.
    /// </summary>
    public static class Targets
    {
        public const string MyCases = "Header1$UpperMenu1$btnMyCases";
        public const string MyHearings = "Header1$UpperMenu1$btnMyDiscussion";
        public const string JudgeHearings = "Header1$UpperMenu1$btnJudgeDiscussion";
        public const string CourtDiary = "Header1$UpperMenu1$btnCourtDiary";
        public const string FindDecisions = "Header1$UpperMenu1$btnVerdictLocalization";

        /// <summary>
        /// The hearings report's own submit button, read off the live screen.
        ///
        /// Named explicitly rather than discovered, because it is known: the report screen
        /// carries exactly one action, "הצגת דו״ח", and clicking a button we can name is
        /// safer than clicking one we matched by text.
        /// </summary>
        public const string ShowReport = "_ctl0$BaseViewControl1$makeReportUIButton";

        /// <summary>
        /// The case list's search button — matched by element id, which is how it is
        /// addressable: it is an anchor with no name whose postback is wired through the
        /// page's own WaitPlease() helper rather than a plain __doPostBack href.
        ///
        /// Named here rather than found by label on purpose. Its label is "אישור", and
        /// "click the button that says אישור" is not something to turn loose on a live
        /// court system unattended — on another screen that word confirms a deletion or a
        /// filing. The label allow-list stays for screens whose button says something
        /// unambiguous; this one is pinned by identity.
        /// </summary>
        public const string SearchCases = "buttonsGroup_searchButton";
    }

    /// <summary>
    /// The identity to act as, or null to leave whichever one the portal defaults to.
    ///
    /// Set before collecting, because the portal shows a different set of cases under each
    /// identity a card carries — so "my cases" is not one list, it is one list per identity.
    /// </summary>
    public string? Identity { get; init; }

    /// <summary>
    /// The earliest opening date "התיקים שלי" is searched from — 01/01/2000 unless set. Null leaves
    /// the form's own range, which is one year back from today.
    /// </summary>
    /// <remarks>
    /// On by default since the live run of 13.9 showed the site takes the range: 2, 11 and 197
    /// cases where the form's own year listed 2, 2 and 6. See <see cref="PortalCaseListRange"/>.
    /// </remarks>
    public DateOnly? CasesFrom { get; init; } = PortalCaseListRange.DefaultFrom;

    /// <summary>The lawyer's own cases — including the case name the API never returns.</summary>
    public Task<PortalResult> CollectMyCasesAsync(CancellationToken cancellationToken = default) =>
        CollectAsync("התיקים שלי", Targets.MyCases, Targets.SearchCases, cancellationToken);

    /// <summary>Hearings across every case. No API operation exists for this.</summary>
    public Task<PortalResult> CollectMyHearingsAsync(CancellationToken cancellationToken = default) =>
        CollectAsync("הדיונים שלי", Targets.MyHearings, Targets.ShowReport, cancellationToken);

    /// <summary>A judge's sitting day. No API operation exists for this either.</summary>
    public Task<PortalResult> CollectJudgeHearingsAsync(CancellationToken cancellationToken = default) =>
        CollectAsync("דיונים לשופט", Targets.JudgeHearings, Targets.ShowReport, cancellationToken);

    /// <param name="searchTarget">
    /// The screen's own submit button, where it is known. Null means look for one.
    /// </param>
    private async Task<PortalResult> CollectAsync(
        string what, string target, string? searchTarget, CancellationToken cancellationToken)
    {
        try
        {
            var home = await OpenHomeAsync(cancellationToken).ConfigureAwait(false);

            if (home.HttpStatus != 200 || home.Blocked)
            {
                if (home.Blocked) return Failed(what, "הבקשה נחסמה על ידי חומת האש של הפורטל.");

                // Carry the engine's own account of the failure. A navigation that dies
                // before a response reports the same empty status whether TLS failed, the
                // certificate was refused, or the host simply never answered.
                var reason = $"דף הבית של הפורטל לא נטען ({home.ErrorStatus ?? home.HttpStatus.ToString()})";
                if (browser.Diagnostics is { } diagnostics) reason += $". {diagnostics}";

                return Failed(what, reason + ".");
            }

            // A consent gate blocks the menu underneath it, and every screen behind it
            // then reads as one that failed to load. Say so plainly instead.
            if (await ConsentGateAsync(cancellationToken).ConfigureAwait(false) is { } gate)
            {
                return Failed(what,
                    $"הפורטל מציג הודעת תנאי שימוש ({gate}) שחוסמת את התפריט. " +
                    "יש לאשר אותה בדפדפן — התוכנה לא מאשרת תנאי שימוש בשמך.");
            }

            // Whose cases these are. Asserted on the home page, before the menu is touched:
            // opening a case can itself change the active identity, so the switch belongs
            // at the start of a collection rather than once per session.
            if (Identity is not null)
            {
                var problem = await new PortalIdentities(browser)
                    .SelectAsync(Identity, cancellationToken).ConfigureAwait(false);

                // Collecting under the wrong identity would file one person's cases under
                // another's name, which is worse than collecting nothing.
                if (problem is not null) return Failed(what, problem);
            }

            var page = await browser.PostBackAsync(target, cancellationToken: cancellationToken)
                .ConfigureAwait(false);

            if (page.Blocked) return Failed(what, "הבקשה נחסמה על ידי חומת האש של הפורטל.");

            // The portal answers 200 with a page titled "שגיאה" when it will not serve
            // something, so the status alone proves nothing.
            if (page.Title?.Trim() == "שגיאה")
            {
                return Failed(what, "הפורטל החזיר דף שגיאה. ייתכן שהמסך אינו זמין לחשבון זה.");
            }

            // Reaching the screen is not the same as having the data. These screens render
            // their grid as empty scaffolding and fill it only once a search is submitted —
            // which is why the first live runs found a perfectly formed, wholly empty grid
            // and could not tell that apart from a lawyer with no cases.
            // The case list searches a range of opening dates, and the form's own is the last year.
            if (target == Targets.MyCases && CasesFrom is { } from)
            {
                await PortalCaseListRange
                    .ApplyAsync(browser, from, DateOnly.FromDateTime(DateTime.Today), cancellationToken)
                    .ConfigureAwait(false);
            }

            page = await RunSearchAsync(page, searchTarget, cancellationToken).ConfigureAwait(false);

            int rows;
            try
            {
                rows = await browser.WaitForRowsAsync(TimeSpan.FromSeconds(45), cancellationToken)
                    .ConfigureAwait(false);
            }
            catch (PortalUnavailableException)
            {
                // Say where the click actually landed. A screen that never filled and a
                // click that never left the home page look identical from a row count,
                // and only one of them is about the grid.
                var landed = page.Url == home.Url
                    ? $"הלחיצה לא יצאה מדף הבית ({page.Title})."
                    : $"הגענו ל-{page.Url} ({page.Title}), אך לא הופיעו שורות בזמן שהוקצב.";

                if (browser.Diagnostics is { } how) landed += $" {how}";

                return await FailedWithPageAsync(what, landed, cancellationToken).ConfigureAwait(false);
            }

            if (rows == 0)
            {
                return new PortalResult { What = what, Success = true, GenuinelyEmpty = true };
            }

            return await ReadFirstPopulatedGridAsync(what, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            return Failed(what, ex.Message);
        }
    }

    /// <summary>
    /// Reports a consent gate standing over the page, if there is one.
    /// </summary>
    /// <returns>The gate's identifier, or null when the page is clear.</returns>
    private async Task<string?> ConsentGateAsync(CancellationToken cancellationToken)
    {
        try
        {
            var json = await browser.DescribeAsync(cancellationToken).ConfigureAwait(false);
            using var page = JsonDocument.Parse(json);

            if (!page.RootElement.TryGetProperty("consentGate", out var gate)) return null;
            if (gate.GetArrayLength() == 0) return null;

            return gate[0].GetString();
        }
        catch
        {
            // This is a check on the way to the real work; it must not become the failure.
            return null;
        }
    }

    /// <summary>
    /// Submits the screen's search, so its grid has something to show.
    /// </summary>
    /// <returns>
    /// The page after the search, or the page unchanged when there was no search to run —
    /// a screen that loads its own data needs no help, and pressing something arbitrary on
    /// it would be worse than doing nothing.
    /// </returns>
    private async Task<PortalPage> RunSearchAsync(
        PortalPage page, string? searchTarget, CancellationToken cancellationToken)
    {
        if (searchTarget is null)
        {
            var json = await browser.EvaluateAsync(PortalScripts.FindSearchButton, cancellationToken)
                .ConfigureAwait(false);

            using var found = JsonDocument.Parse(json);
            if (!found.RootElement.GetProperty("found").GetBoolean()) return page;

            searchTarget = found.RootElement.GetProperty("name").GetString();
            if (string.IsNullOrWhiteSpace(searchTarget)) return page;
        }

        try
        {
            return await browser.PostBackAsync(searchTarget, cancellationToken: cancellationToken)
                .ConfigureAwait(false);
        }
        catch (PortalUnavailableException)
        {
            // A search that does not navigate is not necessarily a failed one: these
            // screens can fill their grid in place. Keep the page we have and let the row
            // wait decide.
            return page;
        }
    }

    /// <summary>
    /// Opens the portal home page, retrying once.
    ///
    /// Everything starts here, because a postback runs against the current page's
    /// ViewState and is meaningless from anywhere else — which is why asking for a deep
    /// page by URL returns "שגיאה" even with a valid session.
    ///
    /// The retries are not defensiveness for its own sake. This navigation is the one that
    /// carries the TLS handshake with the smart card, and a card mid-operation can fail a
    /// handshake that succeeds moments later. Live runs showed it concentrated on the
    /// first navigation after the engine starts — the collection that happened to run
    /// first kept failing while the two behind it succeeded. Without retries that
    /// transient costs the whole collection, and a fresh PIN entry to try again.
    /// </summary>
    private async Task<PortalPage> OpenHomeAsync(CancellationToken cancellationToken)
    {
        PortalPage page = null!;

        for (var attempt = 1; attempt <= 3; attempt++)
        {
            page = await browser.NavigateAsync(PortalHome, cancellationToken).ConfigureAwait(false);

            // A block is deliberate and will be repeated; only a failure is worth retrying.
            if (page.HttpStatus == 200 || page.Blocked) return page;

            if (attempt < 3)
            {
                await Task.Delay(TimeSpan.FromSeconds(3 * attempt), cancellationToken)
                    .ConfigureAwait(false);
            }
        }

        return page;
    }

    /// <summary>
    /// Reads the screen's grid, following its pages to the end.
    /// </summary>
    private async Task<PortalResult> ReadFirstPopulatedGridAsync(
        string what, CancellationToken cancellationToken)
    {
        var grid = await new PortalGridReader(browser)
            .ReadFirstPopulatedAsync(cancellationToken)
            .ConfigureAwait(false);

        if (grid is null)
        {
            return await FailedWithPageAsync(
                what, "לא נמצאה טבלה עם נתונים בדף.", cancellationToken).ConfigureAwait(false);
        }

        return new PortalResult
        {
            What = what,
            Success = true,
            Headers = grid.Headers,
            Rows = grid.Rows,
            Total = grid.Total,
            Problem = grid.Problem,
        };
    }

    /// <summary>
    /// A failure, never an empty list.
    ///
    /// Returning zero rows when a page could not be read would tell a lawyer they have no
    /// hearings. The screen must be able to say "we could not read this" instead, and keep
    /// showing whatever was last collected.
    /// </summary>
    private static PortalResult Failed(string what, string problem) =>
        new() { What = what, Success = false, Problem = problem };

    /// <summary>A failure that carries the page with it, so the next attempt is informed.</summary>
    private async Task<PortalResult> FailedWithPageAsync(
        string what, string problem, CancellationToken cancellationToken)
    {
        string? description = null;
        try
        {
            description = await browser.DescribeAsync(cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            // The description is a diagnostic aid; losing it must not replace the real
            // problem with a secondary one.
        }

        return new PortalResult
        {
            What = what,
            Success = false,
            Problem = problem,
            PageDescription = description,
        };
    }
}
