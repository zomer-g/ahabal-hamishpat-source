using System.Text.Json;

namespace Ahabal.Core.Portal;

/// <summary>The rows of one grid, and how complete they are.</summary>
public sealed class GridContent
{
    public required int Index { get; init; }
    public Dictionary<string, string> Labels { get; init; } = [];
    public List<PortalRow> Rows { get; init; } = [];

    /// <summary>
    /// How many rows the grid says exist, from its paging summary. Null when the page
    /// does not report one — in which case these may be only the first page.
    /// </summary>
    public int? Total { get; init; }

    /// <summary>
    /// The last item this page shows, from the same summary — "6 עד 10 מתוך 50" says 10.
    /// </summary>
    /// <remarks>
    /// Counted in the grid's own units, which are not always rows. The motions grid counts a
    /// motion and the decisions and responses under it as one item, so 50 items there were
    /// 81 rows. Only this and <see cref="Total"/> can be compared with each other.
    /// </remarks>
    public int? To { get; init; }

    /// <summary>The first item this page shows, from the same summary — "6 עד 10 מתוך 50" says 6.</summary>
    internal int? From { get; init; }

    /// <summary>Set when the rows are known to be incomplete, and why.</summary>
    public string? Problem { get; init; }

    /// <summary>
    /// Each row's place in the grid's model (ag-Grid's <c>row-index</c>), parallel to
    /// <see cref="Rows"/>; null where the page did not say.
    /// </summary>
    internal List<int?> RowIndexes { get; init; } = [];

    /// <summary>Whether this page holds rows below the part the DOM has drawn.</summary>
    internal bool ScrollsFurther { get; init; }

    public List<string> Headers => [.. Labels.Values.Where(l => !string.IsNullOrWhiteSpace(l))];
}

/// <summary>
/// Reads ag-Grids out of a portal page, following their pages to the end.
///
/// Shared rather than duplicated: the case list, the hearings report and the document
/// bucket are the same grid component with different columns, and the three things that
/// are easy to get wrong about it — duplicated containers, paging, telling "no records"
/// from "not loaded yet" — have to be got right in one place.
/// </summary>
public sealed class PortalGridReader(IPortalBrowser browser)
{
    /// <summary>How many grid indexes to look through before giving up.</summary>
    private const int MaxGrids = 40;

    /// <summary>A guard on paging, independent of what the page claims its total is.</summary>
    private const int MaxPages = 50;

    /// <summary>
    /// Finds the first grid whose headers match, and reads all of it.
    /// </summary>
    /// <param name="wanted">
    /// Header text that identifies the grid. A page can carry several — the hearings
    /// report shows its own list and the selected row's documents side by side — so
    /// "the first grid with rows" is not specific enough once more than one has any.
    /// </param>
    public async Task<GridContent?> ReadByHeaderAsync(
        string[] wanted, CancellationToken cancellationToken = default)
    {
        for (var index = 0; index < MaxGrids; index++)
        {
            var page = await ReadPageAsync(index, cancellationToken).ConfigureAwait(false);
            if (page is null) break;

            if (page.Rows.Count == 0) continue;

            var headers = string.Join(" ", page.Labels.Values);
            if (!wanted.All(w => headers.Contains(w, StringComparison.Ordinal))) continue;

            return await ReadAllPagesAsync(index, page, cancellationToken).ConfigureAwait(false);
        }

        return null;
    }

    /// <summary>
    /// The columns of the case banner that sits at the top of every folder screen.
    ///
    /// It is a populated grid like any other, and it is always first, so "the first grid
    /// with rows" reads it instead of the screen's own list. A live run showed the cost:
    /// the motions tab displayed שם / חסיון / מצב תיק / סיבת סגירה — the case header,
    /// rendered as though it were the case's motions.
    /// </summary>
    internal static readonly string[] CaseBanner = ["מצב תיק", "סיבת סגירה"];

    /// <summary>Whether a grid's headers are the case banner rather than a screen's list.</summary>
    internal static bool IsCaseBanner(IEnumerable<string> headers)
    {
        var joined = string.Join(" ", headers);
        return CaseBanner.All(h => joined.Contains(h, StringComparison.Ordinal));
    }

    /// <summary>Reads one known grid whole, following its pages.</summary>
    public async Task<GridContent?> ReadAtAsync(int index, CancellationToken cancellationToken)
    {
        var first = await ReadPageAsync(index, cancellationToken).ConfigureAwait(false);
        if (first is null) return null;

        return await ReadAllPagesAsync(index, first, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Reads the first grid that holds the screen's own data.
    ///
    /// The home page alone carries several grids, most of them empty scaffolding for
    /// panels that are not open, so grid zero would usually read nothing — and on a folder
    /// screen the first populated one is the case banner rather than the list.
    /// </summary>
    public async Task<GridContent?> ReadFirstPopulatedAsync(CancellationToken cancellationToken = default)
    {
        for (var index = 0; index < MaxGrids; index++)
        {
            var page = await ReadPageAsync(index, cancellationToken).ConfigureAwait(false);
            if (page is null) break;
            if (page.Rows.Count == 0) continue;

            if (IsCaseBanner(page.Labels.Values)) continue;

            return await ReadAllPagesAsync(index, page, cancellationToken).ConfigureAwait(false);
        }

        return null;
    }

    /// <summary>One page of one grid, or null when there is no grid at that index.</summary>
    public async Task<GridContent?> ReadPageAsync(int index, CancellationToken cancellationToken)
    {
        var json = await browser.EvaluateAsync(PortalScripts.ReadGridAt(index), cancellationToken)
            .ConfigureAwait(false);

        using var parsed = JsonDocument.Parse(json);
        var root = parsed.RootElement;

        if (!root.GetProperty("ok").GetBoolean()) return null;

        var labels = new Dictionary<string, string>();
        if (root.TryGetProperty("labels", out var labelObject))
        {
            foreach (var label in labelObject.EnumerateObject())
                labels[label.Name] = label.Value.GetString() ?? string.Empty;
        }

        var rows = new List<PortalRow>();
        var indexes = new List<int?>();
        foreach (var rowElement in root.GetProperty("rows").EnumerateArray())
        {
            var row = new PortalRow { Labels = labels };

            indexes.Add(
                rowElement.TryGetProperty("__row_index", out var at) && at.ValueKind == JsonValueKind.Number
                    ? at.GetInt32()
                    : null);

            foreach (var property in rowElement.EnumerateObject())
            {
                if (property.Name.StartsWith("__postback_", StringComparison.Ordinal))
                {
                    var key = property.Name["__postback_".Length..];
                    row.Actions[key] = new PortalPostback(
                        property.Value.GetProperty("target").GetString() ?? string.Empty,
                        property.Value.GetProperty("argument").GetString() ?? string.Empty);
                }
                else if (property.Value.ValueKind == JsonValueKind.String)
                {
                    row.Fields[property.Name] = property.Value.GetString() ?? string.Empty;
                }
            }

            rows.Add(row);
        }

        int? total = null;
        int? to = null;
        int? from = null;
        if (root.TryGetProperty("paging", out var paging) && paging.ValueKind == JsonValueKind.Object)
        {
            total = paging.GetProperty("total").GetInt32();
            if (paging.TryGetProperty("to", out var last) && last.ValueKind == JsonValueKind.Number)
                to = last.GetInt32();
            if (paging.TryGetProperty("from", out var start) && start.ValueKind == JsonValueKind.Number)
                from = start.GetInt32();
        }

        // A couple of pixels of slack: borders make a grid that fits report itself a hair taller.
        var further = root.TryGetProperty("scroll", out var scroll)
            && scroll.ValueKind == JsonValueKind.Object
            && scroll.GetProperty("height").GetDouble()
                > scroll.GetProperty("top").GetDouble() + scroll.GetProperty("client").GetDouble() + 2;

        return new GridContent
        {
            Index = index,
            Labels = labels,
            Rows = rows,
            Total = total,
            To = to,
            From = from,
            RowIndexes = indexes,
            ScrollsFurther = further,
        };
    }

    /// <summary>How many screens of one page to scroll through before giving up.</summary>
    private const int MaxScrolls = 400;

    /// <summary>
    /// Reads the rows of the page on screen that ag-Grid has not drawn.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The grid draws only what is in view. The case list puts 197 cases on one page and
    /// drew 17, the next button was rightly disabled, and every sync stored 17 cases as the
    /// identity's whole list. Rows are joined by their <c>row-index</c>, so the overlap between
    /// reads is not counted twice, and returned in that order.
    /// </para>
    /// <para>
    /// Three ways in, each tried only while rows are still missing (see
    /// <see cref="PortalScripts.ScrollGrid"/>): scroll, stretch the grid so it draws every
    /// row, and the down arrow. 0.7.3 had only the first, asked whether one element scrolled,
    /// was told no, and returned the 17 without a word. "Missing" is the page's own summary —
    /// "1 עד 197" is 197 rows on this page — so a page that fits is returned untouched, and so
    /// is one whose rows carry no index: there would be no way to join them.
    /// </para>
    /// </remarks>
    private async Task<GridContent> ReadScrolledAsync(
        GridContent page, CancellationToken cancellationToken)
    {
        if (page.Rows.Count == 0 || page.RowIndexes.Any(i => i is null))
            return page;

        // Items, not rows, on grids that group — but never more items than rows, so a short
        // count here is always a real shortfall.
        int? expected = page.From is int from && page.To is int to && to >= from ? to - from + 1 : null;

        var byIndex = new SortedDictionary<int, PortalRow>();
        void Take(GridContent g)
        {
            for (var i = 0; i < g.Rows.Count; i++)
                if (g.RowIndexes[i] is int at) byIndex[at] = g.Rows[i];
        }

        bool Short() => expected is int e && byIndex.Count < e;

        Take(page);
        if (!page.ScrollsFurther && !Short()) return page;

        string? problem = null;
        var tried = new List<string>();

        // 1. Scrolling, where something in the grid scrolls.
        if (page.ScrollsFurther)
        {
            tried.Add("גלילה");
            for (var step = 0; step < MaxScrolls; step++)
            {
                var moved = await MoveAsync(page.Index, "down", cancellationToken).ConfigureAwait(false);
                if (!moved) break;

                var before = byIndex.Count;
                var next = await WaitForMoreAsync(page.Index, Take, () => byIndex.Count, before, 10, cancellationToken)
                    .ConfigureAwait(false);

                if (next is null)
                {
                    problem = $"נאספו {byIndex.Count} שורות; הרשת נעלמה בזמן הגלילה.";
                    break;
                }

                // The view moved and nothing new was drawn into it. Not the end of the list —
                // that is a scroll that cannot move — but a grid that stopped painting.
                if (byIndex.Count == before)
                {
                    problem = $"נאספו {byIndex.Count} שורות; הגלילה לא הציגה שורות נוספות.";
                    break;
                }

                if (!next.ScrollsFurther) break;
            }
        }

        // 2. Stretch the grid's box until every row of the page fits, then put it back.
        if (Short() && expected is int want)
        {
            tried.Add("הגדלה");
            if (await MoveAsync(page.Index, $"grow:{want}", cancellationToken).ConfigureAwait(false))
            {
                try
                {
                    for (var round = 0; round < 3 && Short(); round++)
                    {
                        var before = byIndex.Count;
                        await WaitForMoreAsync(page.Index, Take, () => byIndex.Count, before, 10, cancellationToken)
                            .ConfigureAwait(false);
                        if (byIndex.Count == before) break;
                    }
                }
                finally
                {
                    await MoveAsync(page.Index, "shrink", CancellationToken.None).ConfigureAwait(false);
                }
            }
        }

        // 3. The down arrow, ten rows at a time, as a person would page through it.
        if (Short())
        {
            tried.Add("מקלדת");
            var stalls = 0;
            for (var step = 0; step < MaxScrolls && Short(); step++)
            {
                await MoveAsync(page.Index, "keys", cancellationToken).ConfigureAwait(false);

                var before = byIndex.Count;
                var next = await WaitForMoreAsync(page.Index, Take, () => byIndex.Count, before, 5, cancellationToken)
                    .ConfigureAwait(false);
                if (next is null) break;

                stalls = byIndex.Count == before ? stalls + 1 : 0;
                if (stalls >= 2) break;
            }
        }

        // Back to the top, so the next button and the next read meet the page as it was.
        await MoveAsync(page.Index, "top", cancellationToken).ConfigureAwait(false);

        // Whatever the means, the page's own count decides. A scroll that stalled and was then
        // made good by stretching the grid is not a problem; any shortfall left is one.
        if (expected is int wanted)
        {
            problem = byIndex.Count < wanted
                ? $"נאספו {byIndex.Count} מתוך {wanted} שורות בעמוד (נוסו: {string.Join(", ", tried)})."
                : null;
        }

        // Indexes run without a gap on a page that was read whole — on a page that does not
        // say how many rows it holds. Where it does, the count above decides: the motions
        // grid numbers its unfolded detail rows ("פירוט") in the same sequence and draws them
        // in another container, so its centre rows have gaps that are not missing rows. 16.12,
        // live: "11–15 מתוך 18", 17 rows, a gap of 4 — and a whole list held back as partial.
        if (problem is null && expected is null && byIndex.Count > 0)
        {
            var first = byIndex.Keys.First();
            var last = byIndex.Keys.Last();

            if (last - first + 1 != byIndex.Count)
                problem = $"נאספו {byIndex.Count} שורות; בגלילה חסרות {last - first + 1 - byIndex.Count} שורות באמצע.";
        }

        if (problem is not null) await LogMeasurementAsync(page, byIndex.Count, cancellationToken).ConfigureAwait(false);

        return new GridContent
        {
            Index = page.Index,
            Labels = page.Labels,
            Rows = [.. byIndex.Values],
            Total = page.Total,
            To = page.To,
            From = page.From,
            RowIndexes = [.. byIndex.Keys.Select(k => (int?)k)],
            Problem = problem,
        };
    }

    /// <summary>
    /// Reads the grid until it shows a row not yet taken, or the attempts run out.
    /// </summary>
    /// <returns>The last read, or null when the grid is gone.</returns>
    private async Task<GridContent?> WaitForMoreAsync(
        int index, Action<GridContent> take, Func<int> count, int before, int attempts,
        CancellationToken cancellationToken)
    {
        GridContent? next = null;

        // The grid draws the newly visible rows on its next frame. Wait for one we have not
        // seen rather than guessing at a delay.
        for (var attempt = 0; attempt < attempts; attempt++)
        {
            await Task.Delay(TimeSpan.FromMilliseconds(150), cancellationToken).ConfigureAwait(false);

            next = await ReadPageAsync(index, cancellationToken).ConfigureAwait(false);
            if (next is null) return null;

            take(next);
            if (count() > before) break;
        }

        return next;
    }

    private async Task<bool> MoveAsync(int index, string step, CancellationToken cancellationToken)
    {
        string json;
        try
        {
            json = await browser.EvaluateAsync(PortalScripts.ScrollGridAt(index, step), cancellationToken)
                .ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return false;
        }

        try
        {
            using var parsed = JsonDocument.Parse(json);
            return parsed.RootElement.TryGetProperty("moved", out var moved)
                && moved.ValueKind == JsonValueKind.True;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    /// <summary>
    /// Writes the grid's sizes to the portal log when rows are still missing.
    /// </summary>
    /// <remarks>
    /// The fix in 0.7.3 was written from the log alone, against a page nobody had measured,
    /// and it did not take. The next shortfall carries what it takes to see why: the window,
    /// the grid, its viewports and the paging summary. Sizes and class names only — nothing
    /// the page says about any case.
    /// </remarks>
    private async Task LogMeasurementAsync(GridContent page, int gathered, CancellationToken cancellationToken)
    {
        try
        {
            var json = await browser.EvaluateAsync(PortalScripts.ScrollGridAt(page.Index, "measure"), cancellationToken)
                .ConfigureAwait(false);
            PortalLog.Write(
                $"מדידת רשת {page.Index}: נאספו {gathered}; סיכום הדף {page.From?.ToString() ?? "?"}–{page.To?.ToString() ?? "?"} " +
                $"מתוך {page.Total?.ToString() ?? "?"}; גלילה {(page.ScrollsFurther ? "יש" : "אין")}; {json}");
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            PortalLog.Write($"מדידת רשת {page.Index}: לא הצליחה — {ex.Message}");
        }
    }

    /// <summary>
    /// Walks the grid's pages and gathers all of them.
    ///
    /// These grids page rather than scroll, and the paging summary — "1 עד 10 מתוך 25" —
    /// is the only thing that separates a complete list from the first page of a longer
    /// one. Where it is absent, the result says so rather than letting the page on screen
    /// pass for the whole list.
    /// </summary>
    public async Task<GridContent> ReadAllPagesAsync(
        int index, GridContent first, CancellationToken cancellationToken)
    {
        // The page on screen may hold more rows than were drawn. See ReadScrolledAsync.
        first = await ReadScrolledAsync(first, cancellationToken).ConfigureAwait(false);

        var rows = new List<PortalRow>(first.Rows);
        var total = first.Total;
        var shownTo = first.To;
        string? problem = first.Problem;

        if (problem is not null)
        {
            return new GridContent
            {
                Index = index, Labels = first.Labels, Rows = rows, Total = total, Problem = problem,
            };
        }
        var reachedEnd = false;

        // Driven by the next button rather than by the reported total.
        //
        // It used to stop unless the paging summary parsed — "1 עד 10 מתוך 25" — so a grid
        // whose summary read differently, or was not rendered at all, returned its first
        // page and only a note saying it might be partial. That is ten decisions out of
        // twenty-five in a case file, which is the failure this layer exists to prevent.
        // The button knows when it is on the last page; the summary is now only a
        // cross-check on what was gathered.
        for (var page = 1; page < MaxPages; page++)
        {
            // The page on screen says it is the last one. Nothing more to ask for.
            //
            // Asked of the page's own summary, never of the rows gathered so far. It used to
            // stop once it held as many rows as the total — and the motions grid's total counts
            // a motion with its decisions and responses as one. A case with 50 motions and 81
            // rows stopped at row 50, on the sixth of ten pages, with no problem recorded: every
            // motion before 18.9.2024 in 56001-12-22 was missing, and the list looked whole.
            if (total is int done && shownTo is int last && last >= done)
            {
                reachedEnd = true;
                break;
            }

            var moved = await browser.EvaluateAsync(PortalScripts.NextPageAt(index), cancellationToken)
                .ConfigureAwait(false);

            using var step = JsonDocument.Parse(moved);
            var root = step.RootElement;

            if (!root.GetProperty("clicked").GetBoolean())
            {
                var reason = root.TryGetProperty("reason", out var why) ? why.GetString() : null;

                // "Last page" and "no next button" are the grid saying it is complete, not
                // a failure to page. Anything else is a failure to page.
                // Except a missing button on a page whose own summary says there is more:
                // "1 עד 17 מתוך 197" with no button found is the reader failing to see the
                // button, not the grid ending, and was taken for the end for a month.
                var summarySaysMore = total is int all && shownTo is int upTo && upTo < all;
                if (reason is "last-page" || (reason is "no-next-button" && !summarySaysMore))
                {
                    reachedEnd = true;
                    break;
                }

                problem = $"נאספו {rows.Count} שורות; המעבר לעמוד הבא לא זמין ({reason}).";
                break;
            }

            // The grid repaints in place, so there is no navigation to wait for. Wait for
            // the rows themselves to change rather than guessing at a delay.
            var turned = await WaitForPageTurnAsync(index, rows[^1], cancellationToken)
                .ConfigureAwait(false);

            if (turned is null)
            {
                problem = $"נאספו {rows.Count} שורות; העמוד לא התחלף.";
                break;
            }

            turned = await ReadScrolledAsync(turned, cancellationToken).ConfigureAwait(false);

            rows.AddRange(turned.Rows);
            shownTo = turned.To;

            if (turned.Problem is not null)
            {
                problem = turned.Problem;
                break;
            }
        }

        // The summary is the cross-check. Where it exists and disagrees with what was
        // gathered, the gap is named rather than left for the reader to notice.
        if (problem is null && total is int expected && rows.Count < expected)
        {
            problem = $"נאספו {rows.Count} מתוך {expected} שורות שהדף מדווח עליהן.";
            await LogMeasurementAsync(first, rows.Count, cancellationToken).ConfigureAwait(false);
        }

        // Only when the grid never said it was finished *and* never said how many there
        // are is the result genuinely of unknown completeness.
        if (problem is null && total is null && !reachedEnd && rows.Count > 0)
        {
            problem = "הדף לא מדווח כמה שורות יש בסך הכול, כך שייתכן שזהו רק העמוד הראשון.";
        }

        return new GridContent
        {
            Index = index,
            Labels = first.Labels,
            Rows = rows,
            Total = total,
            Problem = problem,
        };
    }

    /// <summary>Waits for the grid to actually show a different page.</summary>
    /// <returns>The new page, or null if it never changed.</returns>
    private async Task<GridContent?> WaitForPageTurnAsync(
        int index, PortalRow previousLast, CancellationToken cancellationToken)
    {
        for (var attempt = 0; attempt < 20; attempt++)
        {
            await Task.Delay(TimeSpan.FromMilliseconds(500), cancellationToken).ConfigureAwait(false);

            var page = await ReadPageAsync(index, cancellationToken).ConfigureAwait(false);
            if (page is null || page.Rows.Count == 0) continue;

            // Compared against the last row rather than the first: a grid that appends as
            // it loads can briefly show the old first row above the new ones.
            if (!page.Rows[^1].SameAs(previousLast)) return page;
        }

        return null;
    }
}
