using Ahabal.Core.Models;

using Xunit;

namespace Ahabal.Core.Tests;

public class CaseKeyTests
{
    [Theory]
    [InlineData("12345-05-26", 12345, 5, 2026)]
    [InlineData("12345-5-26", 12345, 5, 2026)]
    [InlineData("12345-05-2026", 12345, 5, 2026)]
    [InlineData(" 12345-05-26 ", 12345, 5, 2026)]
    [InlineData("12345/05/26", 12345, 5, 2026)]      // pasted from a system that uses slashes
    [InlineData("12345–05–26", 12345, 5, 2026)]      // en-dashes from a Word document
    public void Parses_the_forms_users_actually_paste(string input, int number, int month, int year)
    {
        Assert.True(CaseKey.TryParseNew(input, out var key, out var error), error);
        Assert.Equal(new CaseKey.New(number, month, year), key);
    }

    [Fact]
    public void Strips_bidi_marks_that_ride_along_with_copied_text()
    {
        // Copying a case number out of an RTL page routinely picks up LRM/RLM characters.
        // They are invisible, so a user cannot see why their input was rejected.
        Assert.True(CaseKey.TryParseNew("‎12345-05-26‏", out var key, out _));
        Assert.Equal(new CaseKey.New(12345, 5, 2026), key);
    }

    [Theory]
    [InlineData("", "יש להזין מספר תיק.")]
    [InlineData("12345", null)]
    [InlineData("12345-13-26", null)]     // month 13
    [InlineData("12345-00-26", null)]
    [InlineData("abc-05-26", null)]
    public void Rejects_bad_input_with_a_hebrew_message(string input, string? expected)
    {
        Assert.False(CaseKey.TryParseNew(input, out _, out var error));
        Assert.False(string.IsNullOrWhiteSpace(error));
        if (expected is not null) Assert.Equal(expected, error);
    }

    [Theory]
    [InlineData(26, 2026, 2026)]
    [InlineData(99, 2026, 1999)]   // a case from 1999, not 2099
    [InlineData(27, 2026, 2027)]   // next year is plausible
    [InlineData(28, 2026, 1928)]   // two years out is not; it belongs to the last century
    [InlineData(2026, 2026, 2026)] // already four digits, left alone
    public void Two_digit_years_resolve_to_the_past_not_the_future(int input, int today, int expected)
    {
        Assert.Equal(expected, CaseKey.NormaliseYear(input, today));
    }

    [Fact]
    public void Storage_key_keeps_the_full_year_but_display_shows_two_digits()
    {
        var key = new CaseKey.New(12345, 5, 2026);

        // The display form is what a lawyer recognises; the storage form must never
        // collide between 1926 and 2026.
        Assert.Equal("12345-05-26", key.Display);
        Assert.Equal("12345-05-2026", key.StorageKey);
    }

    [Fact]
    public void Internal_and_new_forms_emit_different_request_xml()
    {
        Assert.Contains("<CaseID>99999999</CaseID>", new CaseKey.Internal(99999999).ToRequestXml());
        Assert.Contains("<NumeratorGroupID>1</NumeratorGroupID>", new CaseKey.New(12345, 5, 2026).ToRequestXml());
    }
}
