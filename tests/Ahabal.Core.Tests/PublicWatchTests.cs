using Ahabal.Core.Portal;
using Ahabal.Core.Public;
using Ahabal.Core.Storage;

using Xunit;

namespace Ahabal.Core.Tests;

/// <summary>
/// Watching a case from the published record — and the four ways that could quietly lie.
/// </summary>
/// <remarks>
/// This source is the one with no identity behind it, which makes it the one most likely to
/// be believed without question: nothing about it prompts, nothing fails visibly, and it runs
/// on a timer while nobody is looking. So what is pinned here is mostly what it refuses to
/// claim — that a failed read is not an empty case, that a first read is not a pile of news,
/// and that a stamp is only ever written when something actually came back.
/// </remarks>
public class PublicWatchTests
{
    private static readonly DateTimeOffset First = new(2026, 9, 9, 8, 0, 0, TimeSpan.FromHours(3));
    private static readonly DateTimeOffset Later = First.AddHours(6);

    private static PortalRow Row(string type, string date) => new()
    {
        Fields = new Dictionary<string, string>
        {
            ["CaseDisplayIdentifier"] = "67001-11-25",
            ["DecisionTypeName"] = type,
            ["DecisionSignatureDate"] = date,
        },
        Labels = new Dictionary<string, string>
        {
            ["CaseDisplayIdentifier"] = "מספר תיק",
            ["DecisionTypeName"] = "סוג החלטה",
            ["DecisionSignatureDate"] = "תאריך מתן החלטה",
        },
    };

    private static PublicCaseResult Read(DateTimeOffset at, params PortalRow[] rows) => new(
        "67001-11-25",
        "זומר נ' פלוני",
        "המחוזי ירושלים",
        new PortalTable { What = "החלטות פומביות", Rows = [.. rows], CollectedAt = at },
        at,
        Problem: null);

    private static PublicCaseResult Broken(DateTimeOffset at, string problem) =>
        new("67001-11-25", null, null, new PortalTable { What = "החלטות פומביות", Problem = problem }, at, problem);

    private static string Key() => "67001-11-" + Guid.NewGuid().ToString("N")[..8];

    // ---- what a check records -------------------------------------------------------

    [Fact]
    public void The_first_read_announces_nothing()
    {
        // Everything in a case is new to a machine that has just met it. A notification
        // listing twenty "new" decisions is how somebody learns to ignore the notifications.
        var key = Key();

        var arrivals = PublicStore.Record(
            key, Read(First, Row("פסק דין", "01/09/2026"), Row("החלטה", "02/09/2026")), First);

        Assert.True(arrivals.Baseline);
        Assert.Empty(arrivals.Added);
    }

    [Fact]
    public void A_decision_that_appears_later_is_reported_as_new()
    {
        var key = Key();
        PublicStore.Record(key, Read(First, Row("החלטה", "02/09/2026")), First);

        var arrivals = PublicStore.Record(
            key, Read(Later, Row("החלטה", "02/09/2026"), Row("פסק דין", "09/09/2026")), Later);

        Assert.False(arrivals.Baseline);
        var added = Assert.Single(arrivals.Added);
        Assert.Equal("פסק דין", added.Fields["DecisionTypeName"]);
    }

    [Fact]
    public void Reading_the_same_case_again_reports_nothing_new()
    {
        var key = Key();
        PublicStore.Record(key, Read(First, Row("החלטה", "02/09/2026")), First);

        var arrivals = PublicStore.Record(key, Read(Later, Row("החלטה", "02/09/2026")), Later);

        Assert.Empty(arrivals.Added);
    }

    [Fact]
    public void A_decision_already_known_keeps_the_date_it_was_first_seen()
    {
        // Otherwise "new since you last looked" resets every time the case is read, and the
        // panel that shows it becomes a list of everything, permanently.
        var key = Key();
        PublicStore.Record(key, Read(First, Row("החלטה", "02/09/2026")), First);
        PublicStore.Record(key, Read(Later, Row("החלטה", "02/09/2026")), Later);

        var held = PublicStore.Load(key, "67001-11-25");
        Assert.Equal(First, Assert.Single(held.Decisions).FirstSeenAt);
    }

    [Fact]
    public void Rows_identical_in_every_column_stay_distinct()
    {
        // The public results carry no identifier at all, so identity is built from content —
        // and a case really can hold several rows that differ in nothing visible. Collapsing
        // them would silently drop decisions, so the occurrence index is part of the identity.
        var key = Key();

        PublicStore.Record(
            key,
            Read(First, Row("החלטה", "02/09/2026"), Row("החלטה", "02/09/2026"), Row("החלטה", "02/09/2026")),
            First);

        Assert.Equal(3, PublicStore.Load(key, "67001-11-25").Decisions.Count);
    }

    // ---- what a check refuses to claim ------------------------------------------------

    [Fact]
    public void A_read_that_failed_leaves_everything_it_found_last_time()
    {
        // The failure this whole layer exists to prevent: a page that would not load, read as
        // a case with nothing in it.
        var key = Key();
        PublicStore.Record(key, Read(First, Row("החלטה", "02/09/2026")), First);

        var arrivals = PublicStore.Record(key, Broken(Later, "מסך התוצאות לא נטען."), Later);

        var held = PublicStore.Load(key, "67001-11-25");
        Assert.Single(held.Decisions);
        Assert.Equal(First, held.CollectedAt);
        Assert.Equal("מסך התוצאות לא נטען.", held.Problem);
        Assert.Empty(arrivals.Added);
    }

    [Fact]
    public void A_read_that_failed_before_any_read_succeeded_is_not_a_baseline()
    {
        // If it were, the first *successful* read afterwards would announce nothing — the
        // whole contents of the case silently swallowed by a failure that came first.
        var key = Key();
        PublicStore.Record(key, Broken(First, "הדפדפן אינו זמין."), First);

        Assert.False(PublicStore.Load(key, "67001-11-25").EverCollected);

        var arrivals = PublicStore.Record(key, Read(Later, Row("החלטה", "02/09/2026")), Later);
        Assert.True(arrivals.Baseline);
    }

    [Fact]
    public void An_empty_successful_read_does_not_erase_what_is_held()
    {
        // The site may have had a bad minute. The previous answer is still the best this
        // machine has, and dropping it would turn a glitch into "the case has nothing in it".
        var key = Key();
        PublicStore.Record(key, Read(First, Row("החלטה", "02/09/2026")), First);

        PublicStore.Record(key, Read(Later), Later);

        Assert.Single(PublicStore.Load(key, "67001-11-25").Decisions);
    }

    [Fact]
    public void Never_collected_and_collected_empty_are_different_answers()
    {
        var never = PublicStore.Load(Key(), "67001-11-25");
        Assert.False(never.EverCollected);
        Assert.Empty(never.Decisions);

        var key = Key();
        PublicStore.Record(key, Read(First), First);
        var empty = PublicStore.Load(key, "67001-11-25");

        Assert.True(empty.EverCollected);
        Assert.Empty(empty.Decisions);
    }

    // ---- the watch list itself ---------------------------------------------------------

    [Fact]
    public void A_failed_check_never_writes_a_freshness_stamp()
    {
        // "נבדק היום" over a case the site would not serve is a claim of currency for work
        // that did not happen — the same rule the tracked cases follow.
        var store = new WatchStore();
        var key = Key();
        store.Add(key, "67001-11-25", null, null);

        store.MarkFailed(key, "מסך התוצאות לא נטען.");

        var entry = store.Find(key)!;
        Assert.Null(entry.LastCheckedAt);
        Assert.Equal("מסך התוצאות לא נטען.", entry.LastProblem);

        store.Remove(key);
    }

    [Fact]
    public void A_check_that_worked_clears_the_previous_problem()
    {
        // A problem nobody clears is how a case that started working again goes on reporting
        // that it cannot be read.
        var store = new WatchStore();
        var key = Key();
        store.Add(key, "67001-11-25", null, null);
        store.MarkFailed(key, "מסך התוצאות לא נטען.");

        store.MarkChecked(key, Later, decisions: 3, caseName: "זומר נ' פלוני", court: "המחוזי ירושלים");

        var entry = store.Find(key)!;
        Assert.Null(entry.LastProblem);
        Assert.Equal(Later, entry.LastCheckedAt);
        Assert.Equal(3, entry.DecisionCount);

        store.Remove(key);
    }

    [Fact]
    public void A_read_without_a_name_does_not_erase_the_name_already_known()
    {
        var store = new WatchStore();
        var key = Key();
        store.Add(key, "67001-11-25", null, null);
        store.MarkChecked(key, First, 1, "זומר נ' פלוני", "המחוזי ירושלים");

        store.MarkChecked(key, Later, 1, caseName: null, court: null);

        Assert.Equal("זומר נ' פלוני", store.Find(key)!.CaseName);

        store.Remove(key);
    }

    [Fact]
    public void Adding_a_case_already_watched_does_not_reset_its_history()
    {
        // Otherwise it re-announces everything in the case, which is exactly what makes an
        // alert worth ignoring.
        var store = new WatchStore();
        var key = Key();
        store.Add(key, "67001-11-25", null, null);
        store.MarkChecked(key, First, 5, "זומר נ' פלוני", null);

        store.Add(key, "67001-11-25", "העתירה של התמנון", null);

        var entry = store.Find(key)!;
        Assert.Equal(First, entry.LastCheckedAt);
        Assert.Equal(5, entry.DecisionCount);
        Assert.Equal("העתירה של התמנון", entry.Nickname);

        store.Remove(key);
    }

    // ---- the number itself ---------------------------------------------------------------

    [Theory]
    [InlineData("67001-11-25", 67001, 11, 25)]
    [InlineData("38001-02-26", 38001, 2, 26)]
    public void The_number_splits_into_what_the_public_form_asks_for(
        string core, int number, int month, int year)
    {
        Assert.True(PublicDecisionCollector.TrySplit(core, out var n, out var m, out var y));
        Assert.Equal((number, month, year), (n, m, y));
    }

    [Theory]
    [InlineData("67001-11")]
    [InlineData("67001-13-25")]
    [InlineData("")]
    public void A_number_the_public_form_could_not_take_is_refused_rather_than_guessed(string core)
    {
        Assert.False(PublicDecisionCollector.TrySplit(core, out _, out _, out _));
    }
}
