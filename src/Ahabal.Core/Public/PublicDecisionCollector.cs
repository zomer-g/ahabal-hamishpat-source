using Ahabal.Core.Portal;

namespace Ahabal.Core.Public;

/// <summary>What one anonymous look at a case produced.</summary>
/// <param name="Decisions">
/// The rows, in the public site's own column names. Never a substitute for a failure: an
/// empty list with <paramref name="Problem"/> set means nothing was read, and an empty list
/// with it null means the search ran and the case has no published decisions.
/// </param>
/// <param name="CaseName">
/// The case's name, which the public results carry. Worth taking: without it a watched case
/// is a number, and there is no identified source to ask for it.
/// </param>
public sealed record PublicCaseResult(
    string CaseNumber,
    string? CaseName,
    string? Court,
    PortalTable? Decisions,
    DateTimeOffset CollectedAt,
    string? Problem);

/// <summary>What one attempt at a published document produced.</summary>
/// <param name="Pages">
/// The document's pages as PNG bytes, in order. Empty with <paramref name="Problem"/> null
/// never happens: a document that returned no pages is reported as a problem, because pages
/// that did not arrive must not become a shorter document.
/// </param>
public sealed record PublicDocumentResult(string? DocumentNumber, IReadOnlyList<byte[]> Pages, string? Problem);

/// <summary>
/// Reads what נט המשפט publishes to everybody, for a case nobody here is party to.
/// </summary>
/// <remarks>
/// The third source, and the only one that needs no identity at all. The other two —
/// ממשק בתי תוכנה and the secured portal — both authenticate with the smart card and both
/// return the cases the card-holder is *in*. This one returns what was published, in any
/// case, to anyone.
///
/// It is the same NGCS application in a public build, which is why almost nothing here is
/// new: the postback targets carry the same names, the results are the same ag-Grid read
/// from <c>.ag-center-cols-container</c> and keyed by <c>col-id</c>, the paging summary is
/// the same panel, and the terms-of-use banner is the same control. The route was confirmed
/// live on 9.9.2026 against a real case; see <c>docs/PUBLIC-SITE-MAP.md</c>.
///
/// Two things about it are genuinely different, and both are constraints rather than
/// conveniences:
///
/// **It runs on a browser that carries no certificate.** So it can never raise a PIN, which
/// is what allows it to run unattended — and the public site says it logs access to case
/// files, so a lawyer watching a case they have no standing in should not have that recorded
/// in their name.
///
/// **What it cannot see, it cannot report.** Decisions appear here 48 hours after signing, by
/// the site's own statement. "No new decision" from this source therefore never means "no
/// decision was given", and every screen built on it has to say so.
/// </remarks>
public sealed class PublicDecisionCollector(IPortalBrowser browser)
{
    /// <summary>Where every route starts. Deep pages do not open by URL — see below.</summary>
    private const string Home = "https://www.court.gov.il/NGCS.Web.Site/HomePage.aspx";

    /// <summary>The public menu item that opens the decision search.</summary>
    private const string DecisionSearch = "Header1$UpperMenu1$btnVerdictLocalization";

    /// <summary>The search button on that page. "נקה" sits beside it and is never pressed.</summary>
    private const string Locate = "ButtonsGroup1$btnLocate";

    /// <summary>
    /// The one control this collector will press on a results row.
    /// </summary>
    /// <remarks>
    /// A list of one, for the same reason the secured side keeps one: this runs unattended
    /// against a live court system, and a row carries other buttons — the summary and the
    /// download beside it. What may be clicked is written down rather than inferred from
    /// whatever the row happens to offer.
    ///
    /// The target is <c>btnDocument</c> and the argument is the row's own triple
    /// (<c>83272162&amp;510786185&amp;1</c>) — the same shape as the secured portal's
    /// <c>_ctl0:btnDocument</c>, which is what made the whole document chain transfer.
    /// </remarks>
    public const string DocumentButton = "btnDocument";

    /// <summary>
    /// How long to wait for the results grid to fill.
    ///
    /// The grid renders before it has rows, so reading the moment the navigation completes
    /// returns a perfectly structured, entirely empty answer — which reads as "this case has
    /// no decisions" rather than "the page had not finished". That is the failure this whole
    /// layer exists to prevent, and it looks like nothing at all.
    /// </summary>
    private static readonly TimeSpan GridTimeout = TimeSpan.FromSeconds(30);

    public async Task<PublicCaseResult> CollectAsync(
        string caseDisplay, CancellationToken cancellationToken = default)
    {
        var now = DateTimeOffset.Now;
        var core = PortalCaseCollector.CoreNumber(caseDisplay);

        PublicCaseResult Failed(string problem)
        {
            PortalLog.Write($"ציבורי: תיק {core} — {problem}");
            return new PublicCaseResult(core, null, null, null, now, problem);
        }

        if (!TrySplit(core, out var number, out var month, out var year))
        {
            return Failed($"מספר התיק {core} אינו בתבנית מספר-חודש-שנה.");
        }

        // Always from the home page. A GET to the search page is answered with a redirect to
        // the *results* page holding whatever was searched for last — HTTP 200, a real page,
        // and a grid full of somebody else's case. Confirmed live, and the same behaviour the
        // secured portal has. The session holds the query; the URL holds nothing.
        var home = await browser.NavigateAsync(Home, cancellationToken).ConfigureAwait(false);

        if (home.Blocked || home.HttpStatus is not (0 or 200))
        {
            return Failed($"דף הבית הציבורי לא נטען (HTTP {home.HttpStatus}).");
        }

        // Detected and reported, never accepted. Accepting terms of use on somebody's behalf
        // is not this program's to do, and a collector that clicked through once would click
        // through every future version without reading it either.
        var terms = await ReadTermsAsync(cancellationToken).ConfigureAwait(false);
        if (terms is not null) return Failed(terms);

        var search = await browser.PostBackAsync(DecisionSearch, cancellationToken: cancellationToken)
            .ConfigureAwait(false);

        if (!search.Url.Contains("LocateDecision", StringComparison.OrdinalIgnoreCase))
        {
            return Failed($"מסך איתור ההחלטות לא נפתח (הגענו ל-{search.Url}).");
        }

        var filled = await FillAsync(number, month, year, cancellationToken).ConfigureAwait(false);
        if (filled is not null) return Failed(filled);

        var results = await browser.PostBackAsync(Locate, cancellationToken: cancellationToken)
            .ConfigureAwait(false);

        if (!results.Url.Contains("LocateDecisionOutput", StringComparison.OrdinalIgnoreCase))
        {
            return Failed($"החיפוש לא הגיע לדף התוצאות (הגענו ל-{results.Url}).");
        }

        // Waited for rather than read. The grid exists before it has rows, and reading it
        // the instant the navigation finishes returns a structured, empty answer that reads
        // as "this case has no decisions". Zero rows *after* the wait is a real answer.
        await browser.WaitForRowsAsync(GridTimeout, cancellationToken).ConfigureAwait(false);

        // Found by its own headers rather than by being the first grid with rows. The page
        // carries more than one, and "the first populated grid" is how a header banner gets
        // read as the data.
        var grid = await new PortalGridReader(browser)
            .ReadByHeaderAsync(["מספר תיק", "סוג החלטה"], cancellationToken)
            .ConfigureAwait(false);

        if (grid is null)
        {
            return Failed("רשת ההחלטות לא נמצאה בדף התוצאות.");
        }

        var table = new PortalTable
        {
            What = "החלטות פומביות",
            Headers = grid.Headers,
            Rows = grid.Rows,
            Total = grid.Total,
            Problem = grid.Problem,
            CollectedAt = now,
        };

        if (grid.Problem is not null && grid.Rows.Count == 0)
        {
            return new PublicCaseResult(core, null, null, table, now, grid.Problem);
        }

        // The case number is in every row, so a result that is about a different case is
        // detectable — and has to be, because the search form keeps its previous query and a
        // fill that silently failed would return the last case searched for, in full.
        var wrong = table.Rows
            .Select(r => Value(r, "CaseDisplayIdentifier", "מספר תיק"))
            .Where(v => v is not null)
            .Select(v => PortalCaseCollector.CoreNumber(v!))
            .Where(v => v != core)
            .Distinct()
            .ToList();

        if (wrong.Count > 0)
        {
            return Failed(
                $"התוצאות שהתקבלו הן של תיק אחר ({string.Join(" · ", wrong)}) ולא של {core}. " +
                "לא נשמר דבר.");
        }

        PortalLog.Write(
            $"ציבורי: תיק {core} — {table.Rows.Count} החלטות" +
            (table.Problem is not null ? $"; {table.Problem}" : string.Empty));

        return new PublicCaseResult(
            core,
            First(table, "CaseName", "שם תיק"),
            First(table, "CourtName", "בית משפט"),
            table,
            now,
            // A partial read is reported alongside the rows rather than instead of them: what
            // arrived is still the best that is held.
            table.Problem);
    }

    /// <summary>
    /// Opens one published decision and pulls its pages.
    /// </summary>
    /// <remarks>
    /// The same four steps the secured side uses, because it is the same viewer: click the
    /// row's document button, read the 32-hex document id out of the address the click
    /// produced, and ask <c>GetNumberOfImages</c> / <c>GetImages</c> for the pages. Only the
    /// host differs, which is why <see cref="PortalPageMethods"/> takes one.
    ///
    /// **Seen working, and seen refused.** From midday until 19:00 on 12.9.2026 every click
    /// was answered with "מסמך אינו זמין כעת." rather than a viewer; at 20:37 the same route
    /// landed on NGCSViewerPage.aspx and GetImages returned the pages. A refusal is therefore
    /// reported in the site's own words, as an answer that may change, rather than as a viewer
    /// that went missing.
    ///
    /// **It re-runs the search first.** The click has to happen on a results page that is
    /// showing this case, and the session — not the URL — is what holds which case that is.
    /// Fetching a document for case B while the session still holds case A would click row
    /// three of the wrong case and save it under the right one, which is a mislabelling that
    /// reads as data. Expensive, and the alternative is worse.
    ///
    /// **The pages are images.** The public viewer returns rendered page pictures, not the
    /// filed PDF — there is no text layer to search, copy or read aloud. That is a fact about
    /// the source and is carried through to the screen rather than smoothed over.
    /// </remarks>
    public async Task<PublicDocumentResult> FetchDocumentAsync(
        string caseDisplay,
        PortalPostback open,
        IProgress<(int Done, int Total)>? progress = null,
        CancellationToken cancellationToken = default)
    {
        var core = PortalCaseCollector.CoreNumber(caseDisplay);

        PublicDocumentResult Failed(string problem)
        {
            PortalLog.Write($"מסמך ציבורי {open.Argument} (תיק {core}): {problem}");
            return new PublicDocumentResult(null, [], problem);
        }

        // The results page for this case, established from scratch. See the note above.
        var found = await CollectAsync(caseDisplay, cancellationToken).ConfigureAwait(false);

        if (found.Problem is not null && (found.Decisions?.Rows.Count ?? 0) == 0)
        {
            return Failed($"רשימת ההחלטות לא נטענה מחדש: {found.Problem}");
        }

        // The row still has to be there. A decision can be removed from publication, and a
        // click on an argument the current page does not carry lands somewhere unrelated.
        var stillThere = found.Decisions?.Rows.Any(r =>
            r.Actions.Values.Any(a =>
                a.Target == open.Target && a.Argument == open.Argument)) ?? false;

        if (!stillThere)
        {
            return Failed(
                "השורה של המסמך אינה מופיעה עוד ברשימת ההחלטות של התיק. " +
                "ייתכן שהפרסום הוסר או שמבנה הדף השתנה.");
        }

        var page = await browser
            .PostBackAsync(open.Target, open.Argument, cancellationToken)
            .ConfigureAwait(false);

        PortalLog.Write($"מסמך ציבורי {open.Argument}: אחרי הלחיצה — {page.Url} ({page.Title}).");

        var probe = await FindViewerDocumentAsync(page, cancellationToken).ConfigureAwait(false);

        if (probe.DocumentNumber is not string documentNumber)
        {
            return Failed(probe.Refusal is not null
                // The site's answer, in its words. Reported as "no viewer id was found" it read
                // as a fault in this program, and sent the next attempt looking for a viewer
                // the site had already said it would not show.
                // Short, and saying what to do. The longer version explained what the answer was
                // not, and a lawyer reading it under the button still could not tell whether to
                // press it again. The site gives this answer on and off — the same decision was
                // delivered at 12:25 on 13.9 and refused at 21:18 — so "later" is the advice.
                ? $"האתר הציבורי לא מסר את המסמך כרגע (\"{probe.Refusal}\"). " +
                  "זה קורה לסירוגין, גם במסמכים שנמסרו קודם. נסו שוב מאוחר יותר."
                : $"המסמך לא נפתח: אחרי הלחיצה הוצג הדף {PortalAddress.PageName(page.Url, page.Title)}, " +
                  "ולא נמצא בו מזהה מסמך של המציג. אפשר לנסות שוב.");
        }

        var pages = await new PortalPageMethods(browser, PortalPageMethods.PublicRoot)
            .FetchDocumentPagesAsync(documentNumber, progress, cancellationToken)
            .ConfigureAwait(false);

        PortalLog.Write($"מסמך ציבורי {open.Argument}: התקבלו {pages.Count} עמודים.");

        // Pages that did not arrive must not become a shorter document. A decision missing
        // its last page reads as a complete decision that simply ends.
        return pages.Count == 0
            ? new PublicDocumentResult(documentNumber, [], "המציג לא החזיר אף עמוד עבור המסמך הזה.")
            : new PublicDocumentResult(documentNumber, pages, null);
    }

    /// <summary>
    /// What the page showed after a document click: the viewer's id, or the site's own words.
    /// </summary>
    /// <param name="Refusal">
    /// The text of any dialog the site raised in the viewer's place, without its button. Null
    /// when none was showing — including an answer from before the probe reported dialogs.
    /// </param>
    internal sealed record ViewerProbe(string? DocumentNumber, IReadOnlyList<string> Urls, string? Refusal);

    /// <summary>
    /// The viewer's document id, out of the address the click produced — or why there is none.
    /// </summary>
    /// <remarks>
    /// The id exists nowhere else — not in the row, not in the page's markup, and not
    /// derivable from the case. Clicking and reading the resulting address is the only way to
    /// learn it, which is why this waits: the viewer can take a moment to become the current
    /// document, and it can land in a frame rather than replacing the page.
    ///
    /// **A dialog is an answer, and waiting past it is not patience.** Asked for a published
    /// decision on 12.9.2026, the site posted back to the results page it was already on and
    /// raised <c>MessageLS_DocumentNotAvailable</c> — "מסמך אינו זמין כעת." From here that is the
    /// same address and the same title as before the click, beside frames that belong to the
    /// accessibility widget and reCAPTCHA. The wait used to run its full ten seconds over that
    /// and then report a missing viewer id. It now takes two more looks, in case a viewer is
    /// arriving behind the dialog, and stops.
    /// </remarks>
    private async Task<ViewerProbe> FindViewerDocumentAsync(PortalPage page, CancellationToken cancellationToken)
    {
        var direct = System.Text.RegularExpressions.Regex.Match(
            page.Url, "DocumentNumber=([0-9a-fA-F]{32})");

        if (direct.Success) return new ViewerProbe(direct.Groups[1].Value, [page.Url], null);

        var last = new ViewerProbe(null, [page.Url], null);
        int? refusedAt = null;

        for (var attempt = 0; attempt < 20; attempt++)
        {
            try
            {
                var json = await browser
                    .EvaluateAsync(PortalScripts.FindViewerDocument, cancellationToken)
                    .ConfigureAwait(false);

                last = ReadViewerProbe(json);

                if (last.DocumentNumber is not null) return last;

                if (last.Refusal is not null)
                {
                    refusedAt ??= attempt;
                    if (attempt - refusedAt >= 2) break;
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

        PortalLog.Write(last.Refusal is not null
            ? $"מסמך ציבורי: האתר הרים הודעה במקום המציג — {last.Refusal}"
            : "מסמך ציבורי: לא נמצא מזהה מציג. כתובות שנבדקו — " + string.Join(" · ", last.Urls));

        return last;
    }

    /// <summary>Reads what <see cref="PortalScripts.FindViewerDocument"/> answered.</summary>
    internal static ViewerProbe ReadViewerProbe(string json)
    {
        using var parsed = System.Text.Json.JsonDocument.Parse(json);
        var root = parsed.RootElement;

        string? documentNumber =
            root.TryGetProperty("documentNumber", out var id)
            && id.ValueKind == System.Text.Json.JsonValueKind.String
                ? id.GetString()
                : null;

        List<string> urls =
            root.TryGetProperty("urls", out var list)
            && list.ValueKind == System.Text.Json.JsonValueKind.Array
                ? [.. list.EnumerateArray().Select(u => u.GetString() ?? "?")]
                : [];

        List<string> said =
            root.TryGetProperty("messages", out var messages)
            && messages.ValueKind == System.Text.Json.JsonValueKind.Array
                ? [.. messages.EnumerateArray()
                    .Select(m => m.TryGetProperty("text", out var text) ? text.GetString()?.Trim() : null)
                    .OfType<string>()
                    .Where(t => t.Length > 0)
                    .Distinct(StringComparer.Ordinal)]
                : [];

        return new ViewerProbe(documentNumber, urls, said.Count == 0 ? null : string.Join(" · ", said));
    }

    /// <summary>
    /// Puts the case number into the search form on the page.
    /// </summary>
    /// <remarks>
    /// The page carries two case locators — one in the header and one in its own body — and
    /// only the second works. The header's "series" is a <c>select</c> whose postback answered
    /// "שדה סדרה חובה" no matter what it was set to; the page's own is a pair of radios. The
    /// month and year go in one box as <c>MM-YY</c>: <c>maxlength=5</c>, and <c>0226</c> is
    /// rejected with "חובה להזין ערך בפורמט שנה-חודש".
    ///
    /// Written as script because none of it is a navigation — it is filling in a form that a
    /// postback then submits.
    /// </remarks>
    private async Task<string?> FillAsync(
        int number, int month, int year, CancellationToken cancellationToken)
    {
        var script = $$"""
        (() => {
          const id = (s) => document.getElementById(s);
          const radio = id('CaseLocatorUC1_BamaCaseIdentifierOptionBoxVT');
          const series = id('CaseLocatorUC1_NumeratorGroupTypeVT_Value_eq_1');
          const monthYear = id('CaseLocatorUC1_BamaMonthYearTextBoxVT');
          const num = id('CaseLocatorUC1_BamaCaseNumberTextBoxVT');

          if (!radio || !series || !monthYear || !num) return 'missing';

          radio.click();
          series.click();
          monthYear.value = '{{month:00}}-{{year % 100:00}}';
          num.value = '{{number}}';

          return (radio.checked && series.checked && num.value === '{{number}}') ? 'ok' : 'unset';
        })()
        """;

        var answer = await browser.EvaluateAsync(script, cancellationToken).ConfigureAwait(false);

        return answer.Trim('"') switch
        {
            "ok" => null,
            "missing" => "טופס החיפוש באתר הציבורי לא נמצא בדף. ייתכן שמבנה הדף השתנה.",
            _ => "לא ניתן היה למלא את טופס החיפוש באתר הציבורי.",
        };
    }

    /// <summary>
    /// The terms-of-use banner, when it is up.
    /// </summary>
    /// <remarks>
    /// It sits over the home page and blocks the menu underneath, so every screen behind it
    /// looks like a screen that failed to load. Reported by name so the reason is the reason,
    /// and never accepted — see the note at the call site.
    /// </remarks>
    private async Task<string?> ReadTermsAsync(CancellationToken cancellationToken)
    {
        try
        {
            // Through DescribeAsync, like PortalCollector.ConsentGateAsync, rather than a
            // script of its own. Two reasons, and the second one cost this method a live run:
            // it is the path that is already tested against real pages, and EvaluateAsync
            // deserialises its result as a string — so a script answering `true` throws, and
            // the first version of this threw before the collection had started.
            var json = await browser.DescribeAsync(cancellationToken).ConfigureAwait(false);
            using var page = System.Text.Json.JsonDocument.Parse(json);

            if (!page.RootElement.TryGetProperty("consentGate", out var gate)) return null;
            if (gate.GetArrayLength() == 0) return null;

            return "אתר נט המשפט הציבורי מציג הודעת תנאי שימוש שחוסמת את התפריט " +
                   $"({gate[0].GetString()}). יש לאשר אותה באתר עצמו — " +
                   "התוכנה אינה מאשרת תנאים בשמכם.";
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // This is a check on the way to the real work, and it must never become the
            // failure. A banner that is up will stop the navigation a moment later, with a
            // reason about the navigation; a check that crashed says nothing about anything.
            PortalLog.Write($"ציבורי: בדיקת תנאי השימוש לא רצה — {ex.Message}");
            return null;
        }
    }

    /// <summary>
    /// One cell of one row, by the site's own column id, falling back to the Hebrew label.
    ///
    /// The id is what NGCS itself calls the field and is the stable half; the label carries
    /// the grid's sort marker inside it and moves when columns are reordered. Both are tried
    /// because a column that gets renamed on one side is still readable from the other.
    /// </summary>
    private static string? Value(PortalRow row, string column, string label) =>
        row.Get(column, label);

    /// <summary>The first non-empty value of a column across the rows.</summary>
    private static string? First(PortalTable table, string column, string label) =>
        table.Rows.Select(r => Value(r, column, label)).FirstOrDefault(v => v is not null);

    /// <summary>Splits NNNNN-MM-YY, which is the only shape the public form accepts.</summary>
    internal static bool TrySplit(string core, out int number, out int month, out int year)
    {
        number = month = year = 0;

        var parts = core.Split('-');
        if (parts.Length != 3) return false;

        return int.TryParse(parts[0], out number)
            && int.TryParse(parts[1], out month)
            && int.TryParse(parts[2], out year)
            && month is >= 1 and <= 12;
    }
}
