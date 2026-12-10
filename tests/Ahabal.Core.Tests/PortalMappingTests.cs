using Ahabal.Core.Portal;

using Xunit;

namespace Ahabal.Core.Tests;

/// <summary>
/// Mapping and storage rules for portal-collected data.
///
/// The rows here are the ones the live portal actually returned on 21.8.2026, so these
/// tests fail if the mapping stops understanding real data — not merely if it stops
/// understanding data I invented.
/// </summary>
public class PortalMappingTests
{
    private static readonly DateTimeOffset Collected = new(2026, 8, 21, 13, 29, 0, TimeSpan.FromHours(3));

    private static PortalRow HearingRow() => new()
    {
        Labels = new Dictionary<string, string>
        {
            ["SittingDate"] = "תאריך דיון 1",
            ["StartTime"] = "שעת דיון",
            ["CourtName"] = "בית משפט",
            ["CaseName"] = "שם התיק",
            ["CaseDisplayIdentifier"] = "מספר תיק",
            ["SittingTypeName"] = "סוג דיון",
            ["UserList"] = "בפני",
            ["SittingActivityStatusName"] = "סטטוס הדיון",
        },
        Fields = new Dictionary<string, string>
        {
            ["SittingDate"] = "14/09/2026",
            ["StartTime"] = "13:00",
            ["CourtName"] = "המחוזי חיפה",
            ["CaseName"] = "אלמוני נ' המשרד לבטחון פנים - אגף רישוי כלי ירייה ואח'",
            ["CaseDisplayIdentifier"] = "80001-05-26 עת\"מ",
            ["SittingTypeName"] = "דיון",
            ["UserList"] = "פלוני אלמוני",
            ["SittingActivityStatusName"] = "נקבע",
        },
    };

    [Fact]
    public void Maps_a_hearing_row_the_portal_actually_returned()
    {
        var hearing = PortalMapper.ToHearing(HearingRow(), Collected);

        Assert.NotNull(hearing);
        Assert.Equal("80001-05-26 עת\"מ", hearing.CaseNumber);
        Assert.Equal("אלמוני נ' המשרד לבטחון פנים - אגף רישוי כלי ירייה ואח'", hearing.CaseName);
        Assert.Equal("פלוני אלמוני", hearing.Judge);
        Assert.Equal("נקבע", hearing.Status);
        Assert.Equal(new DateTime(2026, 9, 14, 13, 0, 0), hearing.StartsAt!.Value.DateTime);
    }

    [Fact]
    public void Finds_fields_by_hebrew_label_when_the_column_ids_are_unfamiliar()
    {
        // The secured screens were only ever observed by their Hebrew headers, so a build
        // whose column ids differ from the public site's must still resolve.
        var row = new PortalRow
        {
            Labels = new Dictionary<string, string> { ["c0"] = "מספר תיק", ["c1"] = "שם התיק" },
            Fields = new Dictionary<string, string> { ["c0"] = "80001-05-26", ["c1"] = "אלמוני נ' המשטרה" },
        };

        var hearing = PortalMapper.ToHearing(row, Collected);

        Assert.Equal("80001-05-26", hearing!.CaseNumber);
        Assert.Equal("אלמוני נ' המשטרה", hearing.CaseName);
    }

    [Fact]
    public void Leaves_an_unreadable_date_null_rather_than_guessing_one()
    {
        // A hearing shown on the wrong day is worse than one the calendar admits it could
        // not place. Both "today" and MinValue would look like real appointments.
        Assert.Null(PortalMapper.ParseWhen("לא ידוע", "13:00"));
        Assert.Null(PortalMapper.ParseWhen(null, "13:00"));
    }

    [Fact]
    public void Keeps_a_date_that_has_no_readable_time()
    {
        var when = PortalMapper.ParseWhen("14/09/2026", "");

        Assert.NotNull(when);
        Assert.Equal(new DateTime(2026, 9, 14), when!.Value.Date);
    }

    [Fact]
    public void A_row_with_no_case_number_identifies_nothing_and_is_dropped()
    {
        var row = new PortalRow
        {
            Labels = new Dictionary<string, string> { ["CaseName"] = "שם התיק" },
            Fields = new Dictionary<string, string> { ["CaseName"] = "תיק כלשהו" },
        };

        Assert.Null(PortalMapper.ToHearing(row, Collected));
        Assert.Null(PortalMapper.ToCase(row, Collected));
    }

    [Fact]
    public void A_failed_collection_never_erases_what_was_collected_before()
    {
        var snapshot = new PortalSnapshot();
        PortalStore.MergeHearings(snapshot, new PortalResult
        {
            What = "הדיונים שלי",
            Success = true,
            Rows = [HearingRow()],
            CollectedAt = Collected,
        });

        Assert.Single(snapshot.Hearings);

        var outcome = PortalStore.MergeHearings(snapshot, new PortalResult
        {
            What = "הדיונים שלי",
            Success = false,
            Problem = "דף הבית של הפורטל לא נטען.",
        });

        Assert.Equal(PortalSaveOutcome.NotCollected, outcome);
        Assert.Single(snapshot.Hearings);
        Assert.Equal(Collected, snapshot.HearingsCollectedAt);
        Assert.Contains("לא נאספה", snapshot.Notice);
    }

    [Fact]
    public void Rows_that_no_longer_parse_are_a_shape_change_and_are_not_written()
    {
        var snapshot = new PortalSnapshot();
        PortalStore.MergeHearings(snapshot, new PortalResult
        {
            What = "הדיונים שלי",
            Success = true,
            Rows = [HearingRow()],
            CollectedAt = Collected,
        });

        // Rows are there, but the columns have moved and nothing carries a case number.
        var outcome = PortalStore.MergeHearings(snapshot, new PortalResult
        {
            What = "הדיונים שלי",
            Success = true,
            Rows = [new PortalRow { Fields = new Dictionary<string, string> { ["x"] = "y" } }],
            CollectedAt = Collected.AddHours(1),
        });

        Assert.Equal(PortalSaveOutcome.ShapeChanged, outcome);
        Assert.Single(snapshot.Hearings);
        Assert.Equal(Collected, snapshot.HearingsCollectedAt);
        Assert.Contains("מבנה הדף", snapshot.Notice);
    }

    [Fact]
    public void A_genuinely_empty_result_does_clear_the_list()
    {
        // The distinction the whole collector is built around: "you have no hearings" is a
        // real answer and must be recorded, unlike "we could not read the page".
        var snapshot = new PortalSnapshot { Hearings = [] };
        PortalStore.MergeHearings(snapshot, new PortalResult
        {
            What = "הדיונים שלי",
            Success = true,
            Rows = [HearingRow()],
            CollectedAt = Collected,
        });

        var outcome = PortalStore.MergeHearings(snapshot, new PortalResult
        {
            What = "הדיונים שלי",
            Success = true,
            GenuinelyEmpty = true,
            CollectedAt = Collected.AddHours(1),
        });

        Assert.Equal(PortalSaveOutcome.SavedEmpty, outcome);
        Assert.Empty(snapshot.Hearings);
        Assert.Null(snapshot.Notice);
    }

    [Fact]
    public void Hearings_are_ordered_by_when_they_sit()
    {
        var later = HearingRow();
        later.Fields["SittingDate"] = "20/10/2026";
        later.Fields["CaseDisplayIdentifier"] = "11111-01-26";

        var snapshot = new PortalSnapshot();
        PortalStore.MergeHearings(snapshot, new PortalResult
        {
            What = "הדיונים שלי",
            Success = true,
            Rows = [later, HearingRow()],
            CollectedAt = Collected,
        });

        Assert.Equal("80001-05-26 עת\"מ", snapshot.Hearings[0].CaseNumber);
    }
}
