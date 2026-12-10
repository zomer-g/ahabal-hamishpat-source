using Ahabal.Core.Storage;

using Xunit;

namespace Ahabal.Core.Tests;

/// <summary>
/// A scan that adds dozens of cases keeps automatic updating on for the newest twenty only.
/// </summary>
/// <remarks>
/// Dozens of cases each walked through נט המשפט on every pass is a sync measured in hours against a
/// site that rate-limits. The newest are the likeliest to be live; the rest stay listed, switch off.
/// </remarks>
public class CaseSyncLimitTests
{
    private static TrackedCase Case(int number, int month, int year) => new()
    {
        StorageKey = $"{number}-{month:00}-{year}",
        Display = $"{number}-{month:00}-{year}",
        Number = number,
        Month = month,
        Year = year,
    };

    private static HashSet<string> Keys(IEnumerable<TrackedCase> cases) => [.. cases.Select(c => c.StorageKey)];

    [Fact]
    public void Twenty_cases_are_all_updated()
    {
        var all = Enumerable.Range(1, 20).Select(i => Case(i, 1, 25)).ToList();

        Assert.Empty(CaseStore.BeyondNewest(all, Keys(all)));
    }

    [Fact]
    public void Beyond_twenty_the_oldest_of_those_added_are_left_off()
    {
        // 25 cases, one a month from January 2024: the five oldest are January to May 2024.
        var all = Enumerable.Range(0, 25).Select(i => Case(100 + i, i % 12 + 1, 24 + i / 12)).ToList();

        var off = CaseStore.BeyondNewest(all, Keys(all));

        Assert.Equal(5, off.Count);
        Assert.All(off, c => Assert.True(c.Year == 24 && c.Month <= 5));
    }

    [Fact]
    public void A_case_that_was_already_tracked_is_never_switched_off()
    {
        // Thirty old cases the lawyer already had, and one new one: nothing they set is touched,
        // and the new case is judged against the whole list.
        var existing = Enumerable.Range(1, 30).Select(i => Case(i, 1, 20)).ToList();
        var fresh = Case(999, 6, 26);
        var all = existing.Append(fresh).ToList();

        Assert.Empty(CaseStore.BeyondNewest(all, new HashSet<string> { fresh.StorageKey }));
    }

    [Fact]
    public void A_new_case_older_than_the_newest_twenty_is_left_off()
    {
        var existing = Enumerable.Range(1, 25).Select(i => Case(i, 1, 26)).ToList();
        var old = Case(999, 3, 19);
        var all = existing.Append(old).ToList();

        Assert.Equal(old.StorageKey, Assert.Single(CaseStore.BeyondNewest(all, new HashSet<string> { old.StorageKey })).StorageKey);
    }

    [Fact]
    public void Two_and_four_digit_years_are_compared_on_one_scale()
    {
        // "26" is 2026, which is newer than a four-digit 2025.
        var all = Enumerable.Range(1, 20).Select(i => Case(i, 12, 2025)).Append(Case(500, 1, 26)).ToList();

        var off = CaseStore.BeyondNewest(all, Keys(all));

        Assert.DoesNotContain(off, c => c.Year == 26);
        Assert.Single(off);
    }
}
