using Ahabal.Core.Security;

using Xunit;

namespace Ahabal.Core.Tests;

/// <summary>
/// Reading the ת.ז. out of a certificate's subject, and checking one typed by hand.
/// </summary>
/// <remarks>
/// Reported 4.11: a lawyer's certificate did not carry the number where this looked, the field
/// stayed empty, the first PIN prompt was skipped for want of it, and nothing synced. The
/// numbers below are made up and pass the check digit; none is a real person's.
/// </remarks>
public sealed class IdNumberExtractionTests
{
    [Theory]
    [InlineData("CN=Israel Israeli, SERIALNUMBER=01 123456782, C=IL", "123456782")]
    [InlineData("CN=Israel Israeli, OID.2.5.4.5=IL-123456782, C=IL", "123456782")]
    // A prefix run into the number, once the dash is gone.
    [InlineData("CN=Israel Israeli, SERIALNUMBER=25-123456782, C=IL", "123456782")]
    // No SERIALNUMBER: the number repeated in CN and O, as the card this was written on does.
    [InlineData("CN=Israeli Israel ID_123456782, OU=Israel Israeli, O=25-123456782, C=IL", "123456782")]
    // Leading zeroes kept.
    [InlineData("CN=Israel Israeli 000000018, C=IL", "000000018")]
    public void Finds_the_number_where_issuers_put_it(string subject, string expected)
    {
        Assert.Equal(expected, CertificateResolver.ExtractIdNumber(subject));
    }

    [Theory]
    // Nine digits that fail the check digit are not an ID number, wherever they stand.
    [InlineData("CN=Israel Israeli 123456789, C=IL")]
    // Two different valid numbers: two people, or one that only looks like one. No guess.
    [InlineData("CN=Israel Israeli 123456782, O=Office 000000018, C=IL")]
    [InlineData("CN=Israel Israeli, C=IL")]
    public void Says_nothing_rather_than_guess(string subject)
    {
        Assert.Null(CertificateResolver.ExtractIdNumber(subject));
    }

    [Theory]
    [InlineData("123456782", true)]
    [InlineData("18", false)]
    [InlineData("000000018", true)]
    [InlineData("18000", false)]
    [InlineData("123456789", false)]
    [InlineData("000000000", false)]
    [InlineData("12345678a", false)]
    [InlineData("1234567820", false)]
    public void Checks_a_typed_number_by_its_check_digit(string value, bool valid)
    {
        Assert.Equal(valid, CertificateResolver.IsValidIsraeliId(value));
    }

    [Fact]
    public void The_subject_s_shape_keeps_the_layout_and_drops_the_name_and_number()
    {
        var shape = CertificateResolver.SubjectShape("CN=Israel Israeli ID_123456782, SERIALNUMBER=01 123456782, C=IL");

        Assert.Equal("CN=xxxxxx xxxxxxx xx_#########, SERIALNUMBER=## #########, C=xx", shape);
        Assert.DoesNotContain("Israel", shape);
        Assert.DoesNotContain("123456782", shape);
    }
}
