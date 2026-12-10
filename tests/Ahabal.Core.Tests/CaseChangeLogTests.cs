using Ahabal.Core.Models;
using Ahabal.Core.Storage;
using Ahabal.Core.Timeline;

using Xunit;

namespace Ahabal.Core.Tests;

/// <summary>
/// "What is new since last time", and the three ways it could lie.
///
/// It could announce a whole case as news the first time it is read; it could re-announce
/// entries that briefly disappeared because a page failed to load; and it could quietly
/// reset itself after a failed sync so that the next good one reports everything again.
/// Each of those turns the one panel a lawyer would open every morning into noise, which
/// is the same as not having it.
/// </summary>
public class CaseChangeLogTests
{
    private static readonly DateTimeOffset Monday =
        new(2026, 8, 24, 9, 0, 0, TimeSpan.FromHours(3));

    /// <summary>A key of its own per test — the whole assembly shares one data directory.</summary>
    private static string AKey() => $"changes-{Guid.NewGuid():N}";

    private static CaseTimelineResult TimelineOf(params (long Id, string Name)[] decisions)
    {
        var snapshot = new CaseSnapshot
        {
            CaseDisplay = "80001-05-26",
            SyncedAt = Monday,
            Decisions =
            [
                .. decisions.Select(d => new Decision
                {
                    DecisionId = d.Id,
                    Name = d.Name,
                    SignedAt = Monday,
                }),
            ],
        };

        return CaseTimeline.Build(
            "80001-05-26", snapshot, null,
            new ArchiveManifest { CaseStorageKey = "k", CaseDisplay = "80001-05-26" });
    }

    [Fact]
    public void Announces_nothing_the_first_time_it_reads_a_case()
    {
        var key = AKey();

        var arrivals = CaseChangeLog.Record(
            key, TimelineOf((1, "החלטה"), (2, "החלטה שנייה")), Monday);

        // Everything in a case is new to this machine the moment the case is added.
        // Reporting twenty items as "new since last time" on the first sync is how a panel
        // teaches itself to be ignored.
        Assert.Empty(arrivals);
        Assert.Empty(CaseChangeLog.Load(key).Recent);
        Assert.NotNull(CaseChangeLog.Load(key).BaselineAt);
    }

    [Fact]
    public void Reports_what_arrived_after_the_baseline()
    {
        var key = AKey();
        CaseChangeLog.Record(key, TimelineOf((1, "החלטה")), Monday);

        var arrivals = CaseChangeLog.Record(
            key, TimelineOf((1, "החלטה"), (2, "החלטה חדשה")), Monday.AddDays(1));

        var arrival = Assert.Single(arrivals);
        Assert.Equal("החלטה חדשה", arrival.Title);
        Assert.Equal("החלטה", arrival.KindLabel);
        Assert.Equal(Monday.AddDays(1), arrival.FirstSeenAt);
    }

    [Fact]
    public void Does_not_announce_the_same_entry_twice()
    {
        var key = AKey();
        CaseChangeLog.Record(key, TimelineOf((1, "החלטה")), Monday);
        CaseChangeLog.Record(key, TimelineOf((1, "החלטה"), (2, "חדשה")), Monday.AddDays(1));

        var again = CaseChangeLog.Record(
            key, TimelineOf((1, "החלטה"), (2, "חדשה")), Monday.AddDays(2));

        Assert.Empty(again);

        // Still listed as recent, though — it has not been read, only re-observed.
        Assert.Single(CaseChangeLog.Load(key).Recent);
    }

    [Fact]
    public void Does_not_re_announce_an_entry_that_briefly_disappeared()
    {
        var key = AKey();
        CaseChangeLog.Record(key, TimelineOf((1, "החלטה"), (2, "שנייה")), Monday);

        // A folder screen that failed to load once. The list is genuinely shorter, and it
        // is not evidence that the entry has gone.
        CaseChangeLog.Record(key, TimelineOf((1, "החלטה")), Monday.AddHours(1));

        var back = CaseChangeLog.Record(
            key, TimelineOf((1, "החלטה"), (2, "שנייה")), Monday.AddHours(2));

        Assert.Empty(back);
    }

    [Fact]
    public void An_empty_reading_never_resets_the_baseline()
    {
        var key = AKey();
        CaseChangeLog.Record(key, TimelineOf((1, "החלטה")), Monday);

        // Both sources unreadable. This is not a case that has become empty, and treating
        // it as one would make the next successful sync report the whole case as new.
        var nothing = CaseChangeLog.Record(key, TimelineOf(), Monday.AddHours(1));
        Assert.Empty(nothing);

        var after = CaseChangeLog.Record(key, TimelineOf((1, "החלטה")), Monday.AddHours(2));
        Assert.Empty(after);
    }

    [Fact]
    public void Forgets_a_case_that_leaves_the_tracked_list()
    {
        var key = AKey();
        CaseChangeLog.Record(key, TimelineOf((1, "החלטה")), Monday);

        CaseChangeLog.Forget(key);

        Assert.Null(CaseChangeLog.Load(key).BaselineAt);
    }

    [Fact]
    public void Acknowledging_records_the_moment_rather_than_deleting_anything()
    {
        var at = Monday.AddDays(3);
        WhatsNewStore.Acknowledge(at);

        // The entries stay on disk; the line between read and unread moves. Deleting them
        // would mean a second machine, or a second look, had nothing to go on.
        Assert.Equal(at, WhatsNewStore.Load().AcknowledgedAt);
    }
}
