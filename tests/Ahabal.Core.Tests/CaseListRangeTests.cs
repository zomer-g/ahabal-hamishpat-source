using Ahabal.Core.Portal;

using Xunit;

namespace Ahabal.Core.Tests;

/// <summary>
/// "התיקים שלי" searches a range of opening dates, and the form's own range is the last year.
/// </summary>
/// <remarks>
/// Seen on 13.9 in both modes: three identities listing 2, 2 and 6 cases where the lawyer has
/// dozens, every one of them opened within a year of the day the list was read.
/// </remarks>
[Collection("PortalLogBound")]
public class CaseListRangeTests
{
    /// <summary>Records the order of what a collection did: postbacks by target, the range as "range".</summary>
    private sealed class OrderBrowser : RecordingBrowser
    {
        public List<string> Steps { get; } = [];

        public string? RangeScript { get; private set; }

        public string RangeAnswer { get; set; } = """{"ok":true,"reason":"not-kept","before":"13/09/2025–13/09/2026"}""";

        public override Task<string> EvaluateAsync(string script, CancellationToken cancellationToken = default)
        {
            if (script.Contains("fromDateCalendar", StringComparison.Ordinal))
            {
                Steps.Add("range");
                RangeScript = script;
                return Task.FromResult(RangeAnswer);
            }

            return base.EvaluateAsync(script, cancellationToken);
        }

        public override Task<PortalPage> PostBackAsync(
            string target, string argument = "", CancellationToken cancellationToken = default)
        {
            Steps.Add(target);
            return base.PostBackAsync(target, argument, cancellationToken);
        }
    }

    [Fact]
    public void The_script_writes_both_dates_in_the_forms_own_format_and_nothing_else()
    {
        var script = PortalScripts.SetCaseListDateRange(new DateOnly(2000, 1, 1), new DateOnly(2026, 9, 13));

        Assert.Contains("\"01/01/2000\"", script);
        Assert.Contains("\"13/09/2026\"", script);
        Assert.Contains("fromDateCalendar", script);
        Assert.Contains("toDateCalendar", script);

        // Values only. A change event could post the form back before the search does.
        Assert.DoesNotContain("dispatchEvent", script);
        Assert.DoesNotContain("__doPostBack", script);
    }

    [Fact]
    public async Task The_range_is_written_after_the_list_opens_and_before_its_search_runs()
    {
        var browser = new OrderBrowser();

        await new PortalCollector(browser) { CasesFrom = new DateOnly(2000, 1, 1) }.CollectMyCasesAsync();

        var range = browser.Steps.IndexOf("range");

        Assert.True(range > browser.Steps.IndexOf(PortalCollector.Targets.MyCases), string.Join(" → ", browser.Steps));
        Assert.True(range < browser.Steps.IndexOf(PortalCollector.Targets.SearchCases), string.Join(" → ", browser.Steps));
    }

    [Fact]
    public async Task By_default_the_case_list_is_searched_from_2000()
    {
        // Measured on 13.9: 2, 11 and 197 cases from 2000, where the form's own year gave 2, 2 and 6.
        var browser = new OrderBrowser();

        await new PortalCollector(browser).CollectMyCasesAsync();

        Assert.Contains("\"01/01/2000\"", browser.RangeScript);
    }

    [Fact]
    public async Task Asked_for_the_forms_own_range_the_form_is_left_as_the_site_set_it()
    {
        var browser = new OrderBrowser();

        await new PortalCollector(browser) { CasesFrom = null }.CollectMyCasesAsync();

        Assert.DoesNotContain("range", browser.Steps);
        Assert.Contains(PortalCollector.Targets.SearchCases, browser.Steps);
    }

    [Fact]
    public async Task A_range_the_form_would_not_take_does_not_stop_the_search()
    {
        // A short list, with its reason written down, is better than none.
        var browser = new OrderBrowser { RangeAnswer = """{"ok":false,"reason":"no-fields"}""" };

        await new PortalCollector(browser) { CasesFrom = new DateOnly(2000, 1, 1) }.CollectMyCasesAsync();

        Assert.Contains(PortalCollector.Targets.SearchCases, browser.Steps);
    }

    [Fact]
    public async Task Opening_a_case_writes_the_range_before_searching_for_it()
    {
        var browser = new OrderBrowser();

        await new PortalCaseCollector(browser) { CasesFrom = new DateOnly(2000, 1, 1) }
            .OpenCaseAsync("12345-05-20", CancellationToken.None);

        var range = browser.Steps.IndexOf("range");

        Assert.True(range >= 0, string.Join(" → ", browser.Steps));
        Assert.True(range < browser.Steps.IndexOf("buttonsGroup_searchButton"), string.Join(" → ", browser.Steps));

        // From the month before the one its number was opened in, not from 2000.
        Assert.Contains("\"01/04/2020\"", browser.RangeScript);
    }

    [Theory]
    [InlineData("36001-09-25", 2025, 8)]
    [InlineData("12345-01-26", 2025, 12)]
    [InlineData("12345-05-99", 1999, 4)]
    public void A_case_is_searched_for_from_the_month_before_its_number_was_opened(
        string caseNumber, int year, int month)
    {
        Assert.Equal(new DateOnly(year, month, 1), PortalCaseListRange.SearchFromFor(caseNumber));
    }

    [Theory]
    [InlineData("not a case number")]
    [InlineData("12345-13-25")]
    public void A_number_that_does_not_say_when_it_was_opened_gives_no_date(string caseNumber)
    {
        Assert.Null(PortalCaseListRange.SearchFromFor(caseNumber));
    }
}
