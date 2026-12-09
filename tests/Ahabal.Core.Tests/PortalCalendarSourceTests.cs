using Ahabal.Core.Portal;

using Xunit;

namespace Ahabal.Core.Tests;

/// <summary>
/// Every hearing the portal has given us, on the calendar that says it holds them all.
///
/// Two collections hold hearings. "הדיונים שלי" is account-wide and is what the calendar was
/// built from — but it is collected under the *pinned* identity, so a case held under
/// another one is not in it at all, and it is only re-collected when it goes stale while a
/// case's own detail is collected every time that case is synced. The case's own sittings
/// are the other collection, and they were drawn on the case's tab and nowhere else.
///
/// So a hearing sat in the case file, visible on one screen, and was missing from the
/// calendar that claims to answer "when am I next in court". That is this application's
/// defining failure — a screen showing less than it knows and looking complete doing it.
/// </summary>
public class PortalCalendarSourceTests
{
    private static readonly DateTimeOffset Morning =
        new(2026, 8, 29, 14, 0, 0, TimeSpan.FromHours(3));

    private static readonly DateTimeOffset Later =
        new(2026, 8, 30, 18, 34, 0, TimeSpan.FromHours(3));

    private static PortalCase Listed(string number, string? identity = null) => new()
    {
        CaseNumber = number,
        CaseName = "זומר נ' הממונה על חופש המידע",
        Court = "המחוזי תל אביב - יפו",
        Open = new PortalPostback("SearchResultsDG:btnCase", "83547478"),
        CollectedAt = Morning,
        Identity = identity,
    };

    private static PortalSitting Sitting(
        string date, string? time, DateTimeOffset? startsAt, string status = "נקבע") => new()
    {
        Date = date,
        StartTime = time,
        SittingType = "דיון מוקדם",
        Status = status,
        Judges = "אמיר לוקשינסקי-גל",
        StartsAt = startsAt,
        CollectedAt = Later,
    };

    private static PortalHearing Hearing(string number, DateTimeOffset? startsAt, string rawDate) => new()
    {
        CaseNumber = number,
        RawDate = rawDate,
        StartsAt = startsAt,
        CollectedAt = Morning,
        OpenCase = new PortalPostback("MyHearingsDG:btnCase", "1"),
    };

    [Fact]
    public void A_hearing_only_the_case_screen_knows_about_is_on_the_calendar()
    {
        // The report that found this: two hearings on the case's own tab, and a calendar
        // showing neither.
        var snapshot = new PortalSnapshot
        {
            Cases = [Listed("62002-05-26")],
            Hearings = [Hearing("80001-05-26", new DateTimeOffset(2026, 9, 14, 13, 0, 0, TimeSpan.FromHours(3)), "14/09/2026")],
            CaseDetails =
            {
                ["62002-05-26"] = new PortalCaseDetail
                {
                    CaseNumber = "62002-05-26",
                    Sittings =
                    [
                        Sitting("13/10/2026", "12:00", new DateTimeOffset(2026, 10, 13, 12, 0, 0, TimeSpan.FromHours(3))),
                        Sitting("14/10/2026", "09:00", new DateTimeOffset(2026, 10, 14, 9, 0, 0, TimeSpan.FromHours(3)), "נדחה"),
                    ],
                },
            },
        };

        var all = PortalStore.AllHearings(snapshot);

        Assert.Equal(3, all.Count);
        Assert.Contains(all, h => h.CaseNumber == "62002-05-26" && h.StartsAt?.Month == 10);

        // Named, not just dated. The calendar has nothing else to call a hearing by, and
        // the case's own sittings do not repeat what the case banner above them says.
        var october = all.First(h => h.StartsAt?.Month == 10);
        Assert.Equal("זומר נ' הממונה על חופש המידע", october.CaseName);
        Assert.Equal("המחוזי תל אביב - יפו", october.Court);
    }

    [Fact]
    public void A_case_held_under_another_identity_is_on_the_calendar_too()
    {
        // The structural half of the bug, as opposed to the staleness half: "הדיונים שלי"
        // is collected as one identity, and a case belonging to another is not in it however
        // recently it ran.
        var snapshot = new PortalSnapshot
        {
            Cases = [Listed("62002-05-26", identity: "3")],
            Hearings = [],
            CaseDetails =
            {
                ["62002-05-26"] = new PortalCaseDetail
                {
                    CaseNumber = "62002-05-26",
                    Sittings = [Sitting("13/10/2026", "12:00", new DateTimeOffset(2026, 10, 13, 12, 0, 0, TimeSpan.FromHours(3)))],
                },
            },
        };

        var hearing = Assert.Single(PortalStore.AllHearings(snapshot));

        Assert.Equal("3", hearing.Identity);
    }

    [Fact]
    public void One_hearing_in_both_collections_is_one_appointment()
    {
        var when = new DateTimeOffset(2026, 10, 13, 12, 0, 0, TimeSpan.FromHours(3));

        var snapshot = new PortalSnapshot
        {
            Cases = [Listed("62002-05-26")],
            // The two screens print the date differently, which is exactly why the parsed
            // instant is what they are compared on.
            Hearings = [Hearing("62002-05-26", when, "13.10.2026")],
            CaseDetails =
            {
                ["62002-05-26"] = new PortalCaseDetail
                {
                    CaseNumber = "62002-05-26",
                    Sittings = [Sitting("13/10/2026", "12:00", when)],
                },
            },
        };

        var hearing = Assert.Single(PortalStore.AllHearings(snapshot));

        // The account-wide row survives: it is the calendar's native source and carries the
        // postback that opens the case from a hearing.
        Assert.Equal("MyHearingsDG:btnCase", hearing.OpenCase?.Target);
    }

    [Fact]
    public void Two_hearings_in_one_case_on_one_day_are_both_kept()
    {
        // Folding by case and day rather than by moment is how a second hearing on the same
        // morning disappears. It is the same mistake as deduplicating a diary by date.
        var snapshot = new PortalSnapshot
        {
            Cases = [Listed("62002-05-26")],
            CaseDetails =
            {
                ["62002-05-26"] = new PortalCaseDetail
                {
                    CaseNumber = "62002-05-26",
                    Sittings =
                    [
                        Sitting("13/10/2026", "09:00", new DateTimeOffset(2026, 10, 13, 9, 0, 0, TimeSpan.FromHours(3))),
                        Sitting("13/10/2026", "12:00", new DateTimeOffset(2026, 10, 13, 12, 0, 0, TimeSpan.FromHours(3))),
                    ],
                },
            },
        };

        Assert.Equal(2, PortalStore.AllHearings(snapshot).Count);
    }

    [Fact]
    public void A_sitting_whose_date_could_not_be_read_is_kept_and_sorted_last()
    {
        // Kept rather than dropped, and never given a guessed day: the calendar lists these
        // separately. A hearing on the wrong date is worse than one the screen admits it
        // could not place.
        var snapshot = new PortalSnapshot
        {
            Cases = [Listed("62002-05-26")],
            CaseDetails =
            {
                ["62002-05-26"] = new PortalCaseDetail
                {
                    CaseNumber = "62002-05-26",
                    Sittings =
                    [
                        Sitting("לא נקבע", null, null),
                        Sitting("13/10/2026", "12:00", new DateTimeOffset(2026, 10, 13, 12, 0, 0, TimeSpan.FromHours(3))),
                    ],
                },
            },
        };

        var all = PortalStore.AllHearings(snapshot);

        Assert.Equal(2, all.Count);
        Assert.Null(all[^1].StartsAt);
    }

    [Fact]
    public void Nothing_that_was_on_the_calendar_comes_off_it()
    {
        // This can only ever add. The account-wide list is the one the calendar has always
        // drawn, and a merge that could drop one of its rows would trade a missing hearing
        // for a missing hearing.
        var snapshot = new PortalSnapshot
        {
            Hearings =
            [
                Hearing("80001-05-26", new DateTimeOffset(2026, 9, 14, 13, 0, 0, TimeSpan.FromHours(3)), "14/09/2026"),
                Hearing("11001-01-26", null, "טרם נקבע"),
            ],
        };

        var all = PortalStore.AllHearings(snapshot);

        Assert.Equal(2, all.Count);
        Assert.Contains(all, h => h.CaseNumber == "11001-01-26");
    }

    [Fact]
    public void A_case_with_no_detail_collected_adds_nothing_and_breaks_nothing()
    {
        var snapshot = new PortalSnapshot
        {
            Cases = [Listed("62002-05-26")],
            CaseDetails =
            {
                ["62002-05-26"] = new PortalCaseDetail
                {
                    CaseNumber = "62002-05-26",
                    Problem = "התיק לא נפתח.",
                },
            },
        };

        Assert.Empty(PortalStore.AllHearings(snapshot));
    }
}
