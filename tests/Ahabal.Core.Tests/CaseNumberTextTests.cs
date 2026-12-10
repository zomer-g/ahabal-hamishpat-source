using Ahabal.Core.Models;

using Xunit;

namespace Ahabal.Core.Tests;

/// <summary>
/// Finding the case number in what a person actually pastes.
/// </summary>
/// <remarks>
/// The strict parser reads a whole string as a number and refuses anything else. That is
/// right for an API and wrong for a form: what a lawyer has in their hand is a line out of a
/// decision or a mail, with the number in the middle of it. Refusing that is technically
/// correct and asks them to do the deleting.
///
/// So the interesting cases here are not the ones it finds — they are the ones it declines
/// to decide. Taking the first of two candidates would set a watch on the wrong case, and a
/// watch on the wrong case is indistinguishable from a watch on the right one with no news.
/// </remarks>
public class CaseNumberTextTests
{
    private static string Found(string input)
    {
        Assert.True(CaseNumberText.TryFind(input, out var core, out var error), error);
        return core!;
    }

    private static string Refused(string input)
    {
        Assert.False(CaseNumberText.TryFind(input, out var core, out var error));
        Assert.Null(core);
        return error!;
    }

    [Fact]
    public void Finds_the_number_inside_a_line_copied_out_of_a_decision()
    {
        // The line that prompted this, verbatim.
        Assert.Equal(
            "21001-08-21",
            Found("ת\"פ 21001-08-21 מדינת ישראל נ' פלוני ואח' 13 נו"));
    }

    [Theory]
    [InlineData("67001-11-25", "67001-11-25")]
    [InlineData("  67001-11-25  ", "67001-11-25")]
    [InlineData("67001-11-2025", "67001-11-25")]
    [InlineData("עת\"מ 67001-11-25", "67001-11-25")]
    [InlineData("תיק 67001-11-25 — זומר נ' אלמוני ואח'", "67001-11-25")]
    [InlineData("67001-11-25 עת\"מ · המחוזי ירושלים", "67001-11-25")]
    public void Reads_the_number_however_it_is_wrapped(string input, string expected)
    {
        Assert.Equal(expected, Found(input));
    }

    [Fact]
    public void Normalises_the_dash_the_source_happened_to_use()
    {
        // Pasted text carries en dashes, figure dashes and non-breaking hyphens, none of
        // which the person typed and all of which look identical.
        Assert.Equal("67001-11-25", Found("67001‐11‐25"));
        Assert.Equal("67001-11-25", Found("67001–11–25"));
    }

    [Fact]
    public void Survives_the_bidi_marks_Hebrew_text_carries()
    {
        // A Latin-digit number inside Hebrew is usually wrapped in direction marks. One
        // sitting between a digit and a hyphen breaks the match, with nothing visible to say
        // why — the string on screen looks exactly right.
        Assert.Equal("21001-08-21", Found("ת\"פ ‎21001-08-21‏ מדינת ישראל"));
    }

    [Fact]
    public void Pads_the_month_and_drops_leading_zeros_from_the_number()
    {
        Assert.Equal("1234-05-26", Found("01234-5-26"));
    }

    // ---- what it refuses to decide -----------------------------------------------------

    [Fact]
    public void A_date_beside_the_case_number_does_not_win()
    {
        // The ordinary paste: a decision line carrying both. A case number's first group is
        // three to six digits and a date's is one or two, which is enough to tell them apart
        // without asking.
        Assert.Equal(
            "21001-08-21",
            Found("החלטה מיום 14-04-2026 בתיק 21001-08-21"));
    }

    [Fact]
    public void Two_real_case_numbers_are_handed_back_rather_than_guessed()
    {
        // Both look like case numbers, so there is nothing to prefer. Taking the first would
        // watch the wrong case — and that failure is invisible, because a watch on the wrong
        // case looks like a watch that simply has no news.
        var error = Refused("21001-08-21 ו-67001-11-25");

        Assert.Contains("21001-08-21", error);
        Assert.Contains("67001-11-25", error);
    }

    [Fact]
    public void Two_dates_and_no_case_number_are_handed_back_too()
    {
        var error = Refused("מ-14-04-2026 עד 13-04-2026");

        Assert.Contains("14-04-26", error);
        Assert.Contains("13-04-26", error);
    }

    [Fact]
    public void The_same_number_twice_is_one_answer()
    {
        Assert.Equal("67001-11-25", Found("תיק 67001-11-25 (67001-11-25)"));
    }

    [Fact]
    public void A_slash_is_not_a_case_number_separator_here()
    {
        // Deliberately narrower than the strict parser, which accepts slashes because a whole
        // string given as a number is unambiguous. In a sentence, every date written
        // 14/04/2026 has that exact shape.
        var error = Refused("החלטה מיום 14/04/2026");
        Assert.Contains("לא נמצא מספר תיק", error);
    }

    [Fact]
    public void A_longer_run_of_digits_is_not_mined_for_a_number_inside_it()
    {
        // Without the boundaries, "1234512-08-2199" yields a match out of its middle — a
        // number nobody wrote, which would then be watched.
        Assert.Contains("לא נמצא מספר תיק", Refused("1234512-08-2199"));
    }

    [Fact]
    public void A_month_that_cannot_be_a_month_is_not_a_case_number()
    {
        Assert.Contains("לא נמצא מספר תיק", Refused("12345-13-26"));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(null)]
    public void Nothing_typed_says_so(string? input)
    {
        Assert.False(CaseNumberText.TryFind(input, out _, out var error));
        Assert.Equal("יש להזין מספר תיק.", error);
    }

    [Fact]
    public void Text_with_no_number_at_all_says_what_the_shape_is()
    {
        var error = Refused("מדינת ישראל נ' פלוני ואח'");

        Assert.Contains("לא נמצא מספר תיק", error);
        Assert.Contains("12345-05-26", error);
    }
}
