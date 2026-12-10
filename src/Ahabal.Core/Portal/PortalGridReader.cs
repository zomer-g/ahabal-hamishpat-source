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

    /// <summary>Set when the rows are known to be incomplete, and why.</summary>
    public string? Problem { get; init; }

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
        foreach (var rowElement in root.GetProperty("rows").EnumerateArray())
        {
            var row = new PortalRow { Labels = labels };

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
        if (root.TryGetProperty("paging", out var paging) && paging.ValueKind == JsonValueKind.Object)
        {
            total = paging.GetProperty("total").GetInt32();
            if (paging.TryGetProperty("to", out var last) && last.ValueKind == JsonValueKind.Number)
                to = last.GetInt32();
        }

        return new GridContent { Index = index, Labels = labels, Rows = rows, Total = total, To = to };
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
        var rows = new List<PortalRow>(first.Rows);
        var total = first.Total;
        var shownTo = first.To;
        string? problem = null;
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
                if (reason is "last-page" or "no-next-button")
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

            rows.AddRange(turned.Rows);
            shownTo = turned.To;
        }

        // The summary is the cross-check. Where it exists and disagrees with what was
        // gathered, the gap is named rather than left for the reader to notice.
        if (problem is null && total is int expected && rows.Count < expected)
        {
            problem = $"נאספו {rows.Count} מתוך {expected} שורות שהדף מדווח עליהן.";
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
