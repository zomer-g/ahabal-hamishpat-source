using System.Text.Json;

using Ahabal.Core.Portal;

using Xunit;

namespace Ahabal.Core.Tests;

/// <summary>
/// Gathering every page of a portal grid.
///
/// These grids page ten rows at a time, and a case file that shows the first ten of
/// twenty-five decisions is the failure this whole layer exists to prevent — it looks
/// exactly like a case with ten decisions.
/// </summary>
[Collection(PortalLogBound.Name)]
public class PortalGridPagingTests
{
    /// <summary>
    /// A grid of a given size that pages ten at a time, like the portal's.
    /// </summary>
    private sealed class PagedGrid : RecordingBrowser
    {
        private const int PageSize = 10;

        public required int Rows { get; init; }

        /// <summary>Whether the grid renders the "1 עד 10 מתוך 25" summary at all.</summary>
        public bool ReportsTotal { get; init; } = true;

        /// <summary>Pages after which the next button stops working without saying why.</summary>
        public int? StopsTurningAfter { get; init; }

        /// <summary>
        /// Rows shown for each item the summary counts. The motions grid shows a motion and the
        /// decisions under it as several rows, and counts them as one.
        /// </summary>
        public int RowsPerItem { get; init; } = 1;

        /// <summary>
        /// Whether the reader fails to see the next button, as it failed on ag-Grid 33's
        /// <c>data-ref</c> div. The grid itself has more pages all the same.
        /// </summary>
        public bool ButtonUnseen { get; init; }

        public int Page { get; private set; }
        public int NextClicks { get; private set; }

        private int Start => Page * PageSize;
        private int Count => Math.Max(0, Math.Min(PageSize, Rows - Start));

        public override Task<string> EvaluateAsync(
            string script, CancellationToken cancellationToken = default)
        {
            if (script.Contains("clicked", StringComparison.Ordinal))
            {
                NextClicks++;

                if (ButtonUnseen)
                    return Task.FromResult("""{"clicked":false,"reason":"no-next-button"}""");

                if (StopsTurningAfter is int stop && Page >= stop)
                    return Task.FromResult("""{"clicked":true,"before":"stuck"}""");

                if (Start + PageSize >= Rows)
                    return Task.FromResult("""{"clicked":false,"reason":"last-page"}""");

                Page++;
                return Task.FromResult("""{"clicked":true,"before":"x"}""");
            }

            if (!script.Contains("gridIndex", StringComparison.Ordinal))
                return base.EvaluateAsync(script, cancellationToken);

            // Only grid zero exists here.
            if (!script.TrimEnd().EndsWith(")(0)", StringComparison.Ordinal))
                return Task.FromResult("""{"ok":false,"error":"grid-not-found","gridCount":1}""");

            var rows = Enumerable.Range(Start, Count)
                .SelectMany(n => Enumerable.Range(1, RowsPerItem).Select(part => (n, part)))
                .Select(r => new Dictionary<string, string>
                {
                    ["EntityName"] = RowsPerItem == 1 ? $"החלטה {r.n + 1}" : $"בקשה {r.n + 1}/{r.part}",
                    ["EntityDate"] = "21/10/2025",
                });

            return Task.FromResult(JsonSerializer.Serialize(new
            {
                ok = true,
                labels = new Dictionary<string, string>
                {
                    ["EntityName"] = "שם",
                    ["EntityDate"] = "תאריך",
                },
                headers = new[] { "שם", "תאריך" },
                rowCount = Count * RowsPerItem,
                paging = ReportsTotal
                    ? new { from = Start + 1, to = Start + Count, total = Rows }
                    : null,
                rows,
            }));
        }

        public override Task<int> WaitForRowsAsync(
            TimeSpan timeout, CancellationToken cancellationToken = default) => Task.FromResult(Count * RowsPerItem);
    }

    /// <summary>
    /// One page holding every row, of which only the rows in view are drawn — how ag-Grid
    /// shows the case list: 197 cases on a page, 17 in the DOM.
    /// </summary>
    private sealed class VirtualGrid : RecordingBrowser
    {
        public required int Rows { get; init; }
        public int InView { get; init; } = 17;

        /// <summary>Screens after which the grid stops drawing the rows it scrolled to.</summary>
        public int? StopsDrawingAfter { get; init; }

        /// <summary>Whether drawn rows carry their row-index.</summary>
        public bool Indexed { get; init; } = true;

        /// <summary>
        /// The step between consecutive rows' row-index. The motions grid numbers its unfolded
        /// detail rows in the same sequence and draws them elsewhere, so its rows skip numbers.
        /// </summary>
        public int IndexStride { get; init; } = 1;

        /// <summary>Whether any of the grid's viewports scrolls. 0.7.3 met one that did not.</summary>
        public bool Scrollable { get; init; } = true;

        /// <summary>Whether a taller box makes the grid draw every row.</summary>
        public bool Grows { get; init; }

        /// <summary>Whether the down arrow moves the drawn window.</summary>
        public bool AnswersKeys { get; init; }

        public int Top { get; private set; }
        public int Scrolls { get; private set; }
        public int KeyPresses { get; private set; }
        public int NextClicks { get; private set; }
        public int Measurements { get; private set; }
        public bool Grown { get; private set; }

        private int Drawn { get; set; }

        public override Task<string> EvaluateAsync(
            string script, CancellationToken cancellationToken = default)
        {
            if (script.Contains("scrollStep", StringComparison.Ordinal))
            {
                // The mode is the call's last argument. The script's own body names every
                // mode too, so looking anywhere else reads every call as the first one found.
                var tail = script.TrimEnd();
                var open = tail.LastIndexOf(", '", StringComparison.Ordinal);
                var mode = tail[(open + 3)..^2];

                var before = Top;
                var moved = false;
                switch (mode.Split(':')[0])
                {
                    case "top":
                        Top = 0;
                        Drawn = 0;
                        moved = before != 0;
                        break;
                    case "down" when Scrollable:
                        Scrolls++;
                        // Most of a screen, as the real script moves.
                        Top = Math.Min(Rows - InView, Top + InView * 8 / 10);
                        if (StopsDrawingAfter is not int stop || Scrolls <= stop) Drawn = Top;
                        moved = Top != before;
                        break;
                    case "grow":
                        Grown = Grows;
                        moved = true;
                        break;
                    case "shrink":
                        Grown = false;
                        moved = true;
                        break;
                    case "keys" when AnswersKeys:
                        KeyPresses++;
                        Drawn = Math.Min(Rows - InView, Drawn + 10);
                        moved = true;
                        break;
                    case "measure":
                        Measurements++;
                        break;
                }

                return Task.FromResult(JsonSerializer.Serialize(new { moved, mode, top = Top }));
            }

            if (script.Contains("clicked", StringComparison.Ordinal))
            {
                NextClicks++;
                return Task.FromResult("""{"clicked":false,"reason":"last-page"}""");
            }

            if (!script.Contains("gridIndex", StringComparison.Ordinal))
                return base.EvaluateAsync(script, cancellationToken);

            if (!script.TrimEnd().EndsWith(")(0)", StringComparison.Ordinal))
                return Task.FromResult("""{"ok":false,"error":"grid-not-found","gridCount":1}""");

            // Drawn out of order, as ag-Grid appends recycled rows wherever it likes.
            var rows = (Grown ? Enumerable.Range(0, Rows) : Enumerable.Range(Drawn, Math.Min(InView, Rows - Drawn)))
                .Reverse()
                .Select(n => Indexed
                    ? (object)new Dictionary<string, object>
                    {
                        ["__row_index"] = n * IndexStride,
                        ["CaseDisplayIdentifier"] = $"{10000 + n}-01-24",
                    }
                    : new Dictionary<string, object> { ["CaseDisplayIdentifier"] = $"{10000 + n}-01-24" });

            const int rowHeight = 10;
            return Task.FromResult(JsonSerializer.Serialize(new
            {
                ok = true,
                labels = new Dictionary<string, string> { ["CaseDisplayIdentifier"] = "מספר תיק" },
                paging = new { from = 1, to = Rows, total = Rows },
                scroll = Scrollable
                    ? new { top = Top * rowHeight, height = Rows * rowHeight, client = InView * rowHeight }
                    : new { top = 0, height = InView * rowHeight, client = InView * rowHeight },
                rows,
            }));
        }

        public override Task<int> WaitForRowsAsync(
            TimeSpan timeout, CancellationToken cancellationToken = default) => Task.FromResult(InView);
    }

    [Fact]
    public async Task Reads_the_rows_of_a_long_page_that_the_grid_has_not_drawn()
    {
        Quiet();
        // 15.12: the personal identity's case list, 197 cases on one page, read as the 17
        // in view — in every sync since at least 19.11. The next button was right to be
        // disabled; there was no next page, only rows below the fold.
        var browser = new VirtualGrid { Rows = 197 };

        var grid = await new PortalGridReader(browser).ReadFirstPopulatedAsync();

        Assert.NotNull(grid);
        Assert.Null(grid.Problem);
        Assert.Equal(197, grid.Rows.Count);

        // In the grid's order, each once, though drawn backwards and with overlap.
        Assert.Equal(
            Enumerable.Range(0, 197).Select(n => $"{10000 + n}-01-24"),
            grid.Rows.Select(r => r.Get("CaseDisplayIdentifier", "מספר תיק")));

        // Left at the top for whatever reads the page next, and no click on the live site.
        Assert.Equal(0, browser.Top);
        Assert.Equal(0, browser.NextClicks);
    }

    [Fact]
    public async Task A_page_that_fits_on_screen_is_not_scrolled()
    {
        Quiet();
        var browser = new VirtualGrid { Rows = 12 };

        var grid = await new PortalGridReader(browser).ReadFirstPopulatedAsync();

        Assert.Equal(12, grid!.Rows.Count);
        Assert.Null(grid.Problem);
        Assert.Equal(0, browser.Scrolls);
    }

    [Fact]
    public async Task Rows_the_grid_never_drew_are_named_rather_than_passed_over()
    {
        Quiet();
        // The grid scrolls but stops painting: what arrives has a hole in it, and a list
        // with a hole must not be saved as the whole list.
        var browser = new VirtualGrid { Rows = 197, StopsDrawingAfter = 2 };

        var grid = await new PortalGridReader(browser).ReadFirstPopulatedAsync();

        Assert.NotNull(grid);
        Assert.NotNull(grid.Problem);
        Assert.True(grid.Rows.Count < 197);
    }

    [Fact]
    public async Task Rows_without_an_index_are_not_scrolled_and_the_shortfall_is_reported()
    {
        Quiet();
        // Nothing to join screens by, so no joining — and the summary still says 197.
        var browser = new VirtualGrid { Rows = 197, Indexed = false };

        var grid = await new PortalGridReader(browser).ReadFirstPopulatedAsync();

        Assert.Equal(17, grid!.Rows.Count);
        Assert.Contains("מתוך 197", grid.Problem);
        Assert.Equal(0, browser.Scrolls);
    }

    private static void Quiet() => PortalLog.Sink = _ => { };

    [Fact]
    public async Task Gaps_in_the_row_numbers_are_not_missing_rows_when_the_page_says_how_many_it_holds()
    {
        Quiet();
        // 16.12, live: a motions page "11–15 מתוך 18" read whole, 17 rows, and their row-index
        // skipping the detail rows drawn in another container. The gap check called it four
        // rows missing and held the list back as partial. The page's own count says otherwise.
        var browser = new VirtualGrid { Rows = 60, IndexStride = 2 };

        var grid = await new PortalGridReader(browser).ReadFirstPopulatedAsync();

        Assert.NotNull(grid);
        Assert.Null(grid.Problem);
        Assert.Equal(60, grid.Rows.Count);
    }


    [Fact]
    public async Task A_next_button_not_found_while_the_summary_says_more_is_a_problem_not_the_end()
    {
        Quiet();
        // 16.12, measured live on 0.7.4: "1 עד 17 מתוך 197" and "no-next-button". ag-Grid 33
        // draws the button as a div with data-ref, which the reader did not look for, and the
        // missing button was taken for the last page — every sync for a month.
        var browser = new PagedGrid { Rows = 25, ButtonUnseen = true };

        var grid = await new PortalGridReader(browser).ReadFirstPopulatedAsync();

        Assert.NotNull(grid);
        Assert.Equal(10, grid.Rows.Count);
        Assert.NotNull(grid.Problem);
        Assert.Contains("no-next-button", grid.Problem);
    }

    [Fact]
    public void The_next_button_is_looked_for_as_ag_Grid_33_draws_it()
    {
        var script = PortalScripts.NextPageAt(0);

        Assert.Contains("data-ref=\"btNext\"", script);
        Assert.Contains("[role=\"button\"]", script);
        Assert.Contains("aria-disabled", script);
    }


    [Fact]
    public async Task A_list_whose_viewport_does_not_scroll_is_read_by_stretching_the_grid()
    {
        Quiet();
        // 15.12, on 0.7.3: the personal identity's list again read as 17 of 197, and no
        // scroll was even tried — the one viewport asked said it did not scroll. Made tall
        // enough, the grid draws every row at once, and nothing has to scroll.
        var browser = new VirtualGrid { Rows = 197, Scrollable = false, Grows = true };

        var grid = await new PortalGridReader(browser).ReadFirstPopulatedAsync();

        Assert.NotNull(grid);
        Assert.Null(grid.Problem);
        Assert.Equal(
            Enumerable.Range(0, 197).Select(n => $"{10000 + n}-01-24"),
            grid.Rows.Select(r => r.Get("CaseDisplayIdentifier", "מספר תיק")));

        // Put back as it was, and never a click.
        Assert.False(browser.Grown);
        Assert.Equal(0, browser.NextClicks);
    }

    [Fact]
    public async Task When_neither_scrolling_nor_stretching_draws_rows_the_down_arrow_does()
    {
        Quiet();
        var browser = new VirtualGrid { Rows = 197, Scrollable = false, AnswersKeys = true };

        var grid = await new PortalGridReader(browser).ReadFirstPopulatedAsync();

        Assert.NotNull(grid);
        Assert.Null(grid.Problem);
        Assert.Equal(197, grid.Rows.Count);
        Assert.True(browser.KeyPresses > 0);
    }

    [Fact]
    public async Task A_shortfall_nothing_could_fill_is_named_and_measured_for_the_log()
    {
        var lines = new List<string>();
        PortalLog.Sink = lines.Add;

        // Every way in fails. The list must not pass for whole, and the log must say what the
        // grid looked like, so the next fix is not written blind as 0.7.3's was.
        var browser = new VirtualGrid { Rows = 197, Scrollable = false };

        var grid = await new PortalGridReader(browser).ReadFirstPopulatedAsync();

        Assert.NotNull(grid);
        Assert.Equal(17, grid.Rows.Count);
        Assert.Contains("מתוך 197", grid.Problem);
        Assert.True(browser.Measurements > 0);
        Assert.Contains(lines, l => l.StartsWith("מדידת רשת", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_scroll_that_stalls_is_made_good_by_stretching_and_is_not_a_problem()
    {
        Quiet();
        var browser = new VirtualGrid { Rows = 197, StopsDrawingAfter = 2, Grows = true };

        var grid = await new PortalGridReader(browser).ReadFirstPopulatedAsync();

        Assert.NotNull(grid);
        Assert.Null(grid.Problem);
        Assert.Equal(197, grid.Rows.Count);
    }


    [Fact]
    public async Task Gathers_every_page_and_not_only_the_first()
    {
        Quiet();
        var browser = new PagedGrid { Rows = 25 };

        var grid = await new PortalGridReader(browser).ReadFirstPopulatedAsync();

        Assert.NotNull(grid);
        Assert.Equal(25, grid.Rows.Count);
        Assert.Null(grid.Problem);

        // Rows arrive in order, and none is collected twice.
        Assert.Equal("החלטה 1", grid.Rows[0].Get("EntityName", "שם"));
        Assert.Equal("החלטה 25", grid.Rows[^1].Get("EntityName", "שם"));
    }

    [Fact]
    public async Task Pages_even_when_the_grid_never_says_how_many_rows_there_are()
    {
        Quiet();
        // The paging summary is Hebrew text this application parses; a grid whose summary
        // reads differently, or renders not at all, used to return its first page and a
        // note that it might be partial. The next button knows perfectly well when it has
        // reached the end.
        var browser = new PagedGrid { Rows = 25, ReportsTotal = false };

        var grid = await new PortalGridReader(browser).ReadFirstPopulatedAsync();

        Assert.NotNull(grid);
        Assert.Equal(25, grid.Rows.Count);

        // The button said "last-page", so completeness is known even with no summary.
        Assert.Null(grid.Problem);
    }

    [Fact]
    public async Task A_grid_that_already_reported_everything_is_not_paged_at_all()
    {
        Quiet();
        // One short page, and the summary agrees. There is nothing to ask the next button,
        // and asking anyway would be a click on a live court system for no reason.
        var browser = new PagedGrid { Rows = 4 };

        var grid = await new PortalGridReader(browser).ReadFirstPopulatedAsync();

        Assert.Equal(4, grid!.Rows.Count);
        Assert.Null(grid.Problem);
        Assert.Equal(0, browser.NextClicks);
    }

    [Fact]
    public async Task Stops_once_the_reported_total_has_been_gathered()
    {
        Quiet();
        // Exactly two full pages: one turn to reach the second, and then the total is met.
        var browser = new PagedGrid { Rows = 20 };

        var grid = await new PortalGridReader(browser).ReadFirstPopulatedAsync();

        Assert.Equal(20, grid!.Rows.Count);
        Assert.Null(grid.Problem);
        Assert.Equal(1, browser.NextClicks);
    }

    [Fact]
    public async Task A_total_that_counts_groups_is_not_mistaken_for_a_count_of_rows()
    {
        Quiet();
        // 56001-12-22, 17.10: "6 עד 10 מתוך 50" on a grid of 81 rows, because a motion and
        // its decisions are one item. The reader stopped once it held 50 rows, on the sixth
        // page of ten, and called the list complete. Every motion before 18.9.2024 was gone.
        var browser = new PagedGrid { Rows = 50, RowsPerItem = 2 };

        var grid = await new PortalGridReader(browser).ReadFirstPopulatedAsync();

        Assert.NotNull(grid);
        Assert.Equal(100, grid.Rows.Count);
        Assert.Equal("בקשה 50/2", grid.Rows[^1].Get("EntityName", "שם"));
        Assert.Null(grid.Problem);

        // Five pages, four turns, and not one more: the last page says it is the last.
        Assert.Equal(4, browser.NextClicks);
    }

    [Fact]
    public async Task A_page_that_will_not_turn_reports_what_was_gathered()
    {
        Quiet();
        // The button reports success and the grid does not move. Silently returning ten of
        // twenty-five is the outcome this must never have.
        var browser = new PagedGrid { Rows = 25, StopsTurningAfter = 1 };

        var grid = await new PortalGridReader(browser).ReadFirstPopulatedAsync();

        Assert.NotNull(grid);
        Assert.NotNull(grid.Problem);
        Assert.Contains("העמוד לא התחלף", grid.Problem);
        Assert.True(grid.Rows.Count < 25);
    }

    [Fact]
    public async Task Names_the_gap_when_fewer_rows_arrived_than_the_grid_claims()
    {
        Quiet();
        // The summary says thirty; the button says the tenth page is the last. Something
        // is inconsistent, and the reader is told rather than left to count.
        var browser = new PagedGrid { Rows = 25, StopsTurningAfter = 1 };

        var grid = await new PortalGridReader(browser).ReadFirstPopulatedAsync();

        Assert.NotNull(grid);
        Assert.NotNull(grid.Problem);
    }
}
