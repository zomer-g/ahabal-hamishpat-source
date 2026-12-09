using Ahabal.Core.Export;
using Ahabal.Core.Models;
using Ahabal.Core.Portal;

using Xunit;

namespace Ahabal.Core.Tests;

/// <summary>
/// Exporting a case into the shape a motion is drafted from.
///
/// The case here is 80001-05-26 as the live portal returned it, with the two sittings it
/// actually carries. What matters most in these tests is not what gets filled in but what
/// does not: this output is read by someone drafting a document for a court, and a field
/// this application guessed at would be believed.
/// </summary>
public class MotionTemplateTests
{
    private static readonly DateTimeOffset Today = new(2026, 8, 24, 9, 30, 0, TimeSpan.FromHours(3));

    private static DateTimeOffset At(int year, int month, int day, int hour = 0, int minute = 0) =>
        new(year, month, day, hour, minute, 0, TimeSpan.FromHours(3));

    private static MotionExportInput Input(
        PortalCaseDetail? detail = null,
        List<Decision>? decisions = null,
        List<ProcessEntity>? processes = null) => new()
        {
            CaseDisplay = "80001-05-26",
            Today = Today,
            Portal = new PortalCase
            {
                CaseNumber = "80001-05-26 עת\"מ",
                CaseName = "אלמוני נ' המשרד לבטחון פנים - אגף רישוי כלי ירייה ואח'",
                CaseType = "עת\"מ",
                Court = "המחוזי חיפה",
                Status = "פתוח",
                CollectedAt = Today,
            },
            Detail = detail,
            Decisions = decisions ?? [],
            Processes = processes ?? [],
            LawyerName = "עו\"ד גיא זומר",
            LawyerLicence = "12345",
            LawyerAddress = "מרח' הרצל 1, חיפה",
            LawyerPhone = "052-0000000",
            LawyerFax = "077-0000000",
        };

    private static PortalCaseDetail Detail(params PortalSitting[] sittings) => new()
    {
        CaseNumber = "80001-05-26",
        Sittings = [.. sittings],
    };

    private static PortalSitting Sitting(
        DateTimeOffset? startsAt, string? time = "13:00", string? type = "דיון",
        string? judges = "פלוני אלמוני", string? status = "נקבע") => new()
        {
            Date = startsAt?.ToString("dd/MM/yyyy") ?? "",
            StartTime = time,
            SittingType = type,
            Judges = judges,
            Status = status,
            StartsAt = startsAt,
            CollectedAt = Today,
        };

    /// <summary>The value after "label: ", or null when the line is empty.</summary>
    private static string? Value(string text, string label)
    {
        var line = text.Split('\n').FirstOrDefault(l => l.StartsWith($"{label}:", StringComparison.Ordinal))
            ?? throw new Xunit.Sdk.XunitException($"the template has no '{label}' line at all");

        var value = line[(label.Length + 1)..].Trim();
        return value.Length == 0 ? null : value;
    }

    // ---- what it fills ---------------------------------------------------------------

    [Fact]
    public void Takes_the_court_and_the_case_type_from_the_portals_own_listing()
    {
        var text = MotionTemplate.Build(Input());

        Assert.Equal("המחוזי חיפה", Value(text, "בית משפט"));
        // The number alone is not how a case is written in a heading.
        Assert.Equal("עת\"מ 80001-05-26", Value(text, "תיק"));
    }

    [Fact]
    public void Writes_the_filing_lawyer_the_way_a_signature_block_does()
    {
        var text = MotionTemplate.Build(Input());

        Assert.Equal("עו\"ד גיא זומר, מ.ר. 12345", Value(text, "עו\"ד"));
        Assert.Equal("מרח' הרצל 1, חיפה", Value(text, "כתובת"));
        Assert.Equal("052-0000000", Value(text, "טלפון"));
    }

    [Fact]
    public void Dates_itself_today()
    {
        var text = MotionTemplate.Build(Input());

        Assert.Equal("24.8.2026", Value(text, "תאריך הגשה"));
    }

    [Fact]
    public void Offers_the_next_hearing_rather_than_the_first_one_listed()
    {
        // The portal returns these in its own order, which is not chronological.
        var text = MotionTemplate.Build(Input(Detail(
            Sitting(At(2026, 9, 14, 13, 0)),
            Sitting(At(2026, 9, 1, 13, 0), status: "נדחה"))));

        Assert.Equal("1.9.2026 בשעה 13:00, דיון (נדחה)", Value(text, "דיון"));
    }

    [Fact]
    public void Says_when_the_only_hearing_it_has_is_behind_us()
    {
        // A past date printed bare in a motion reads as the hearing being asked about.
        var text = MotionTemplate.Build(Input(Detail(Sitting(At(2026, 3, 2, 9, 0)))));

        var value = Value(text, "דיון");
        Assert.NotNull(value);
        Assert.Contains("אין דיון עתידי", value);
    }

    [Fact]
    public void Names_the_judge_from_the_most_recent_sitting_that_has_one()
    {
        var text = MotionTemplate.Build(Input(Detail(
            Sitting(At(2026, 3, 2), judges: "א. כהן"),
            Sitting(At(2026, 9, 14), judges: "פלוני אלמוני"))));

        Assert.Equal("פלוני אלמוני", Value(text, "שופט"));
    }

    [Fact]
    public void Takes_the_latest_decision_as_the_previous_one()
    {
        var text = MotionTemplate.Build(Input(decisions:
        [
            new Decision { DecisionId = 1, Name = "החלטה בבקשה למתן ארכה", SignedAt = At(2026, 3, 24) },
            new Decision { DecisionId = 2, Name = "החלטה על בקשה של עותר 1", SignedAt = At(2026, 6, 2) },
        ]));

        Assert.Equal("2.6.2026 — החלטה על בקשה של עותר 1", Value(text, "החלטה קודמת"));
    }

    [Fact]
    public void Lists_the_background_in_order_and_in_the_courts_own_words()
    {
        var text = MotionTemplate.Build(Input(processes:
        [
            new ProcessEntity { EntityId = 2, DisplayName = "כתב תשובה", Date = At(2026, 6, 12) },
            new ProcessEntity { EntityId = 1, DisplayName = "עתירה מנהלית", Date = At(2026, 5, 28) },
        ]));

        var lines = text.Split('\n').Select(l => l.TrimEnd()).ToList();
        var start = lines.IndexOf("רקע:");

        Assert.Equal("- 28.5.2026 עתירה מנהלית", lines[start + 1]);
        Assert.Equal("- 12.6.2026 כתב תשובה", lines[start + 2]);
    }

    // ---- what it refuses to fill -----------------------------------------------------

    [Fact]
    public void Never_decides_which_side_is_the_client()
    {
        // "אלמוני נ' המשרד לבטחון פנים" names both sides and says nothing about which one
        // is represented here — a lawyer can appear for either. A guess would put the wrong
        // party into a document filed with a court, and it would look right.
        var text = MotionTemplate.Build(Input());

        Assert.Null(Value(text, "לקוח"));
        Assert.Null(Value(text, "משיבה"));
        Assert.Null(Value(text, "ב\"כ משיבה"));

        // The name is still there to be read, so the drafter is not left guessing either.
        Assert.Contains("אלמוני נ' המשרד לבטחון פנים", text);
    }

    [Fact]
    public void Leaves_the_argument_of_the_motion_entirely_to_the_lawyer()
    {
        var text = MotionTemplate.Build(Input(Detail(Sitting(At(2026, 9, 14)))));

        foreach (var field in new[] { "סוג", "נימוק", "אסמכתא", "הסכמה", "ציטוט", "דחוף", "בהסכמה" })
        {
            Assert.Null(Value(text, field));
        }
    }

    [Fact]
    public void Emits_every_field_even_when_it_has_nothing_for_it()
    {
        // The template is the contract. A missing line and an empty line say different
        // things: one is a field this application does not produce, the other is a blank
        // to fill.
        var text = MotionTemplate.Build(new MotionExportInput
        {
            CaseDisplay = "12345-05-26",
            Today = Today,
        });

        foreach (var label in new[]
                 {
                     "בית משפט", "שופט", "תיק", "לקוח", "עו\"ד", "כתובת", "טלפון", "פקס",
                     "משיבה", "ב\"כ משיבה", "נאשמים נוספים", "סוג", "תאריך הגשה", "דחוף",
                     "בהסכמה", "דיון", "החלטה קודמת", "רקע", "נימוק", "אסמכתא",
                     "דיונים מקבילים", "הסכמה", "ציטוט", "הסכמות נוספות", "מועדים",
                     "אורך דחייה", "תואם עם כולם", "פסקאות", "מצ\"ב",
                 })
        {
            Assert.Contains($"{label}:", text);
        }

        // With no portal listing at all, the case number still identifies the case.
        Assert.Equal("12345-05-26", Value(text, "תיק"));
    }

    [Fact]
    public void Keeps_the_two_section_headers_the_template_is_read_by()
    {
        var text = MotionTemplate.Build(Input());

        Assert.Contains("# ---- פרטי התיק — קבועים, נשלחים בכל בקשה בתיק ----", text);
        Assert.Contains("# ---- הבקשה ----", text);
    }

    [Fact]
    public void Says_where_it_came_from_and_that_the_blanks_are_deliberate()
    {
        // A half-filled form is dangerous precisely because the filled parts look
        // authoritative. The blanks have to read as the drafter's work, not as a fault.
        var text = MotionTemplate.Build(Input());

        Assert.StartsWith("# יוצא מאהבל המשפט · תיק 80001-05-26 · 24.8.2026 09:30", text);
        Assert.Contains("שדות ריקים לא נוצרו כאן ואינם תקלה", text);
    }

    [Fact]
    public void A_case_with_nothing_collected_still_exports()
    {
        // Before any sync there is a case number and nothing else, and the export is still
        // the right starting point for a motion.
        var text = MotionTemplate.Build(new MotionExportInput
        {
            CaseDisplay = "80001-05-26",
            Today = Today,
        });

        Assert.Null(Value(text, "בית משפט"));
        Assert.Null(Value(text, "דיון"));
        Assert.Equal("24.8.2026", Value(text, "תאריך הגשה"));
    }
}
