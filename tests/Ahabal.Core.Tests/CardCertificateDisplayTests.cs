using System.Security.Cryptography.X509Certificates;

using Ahabal.Core.Security;

using Xunit;

namespace Ahabal.Core.Tests;

/// <summary>
/// Naming a certificate so a person can tell it from the one next to it.
///
/// The three subjects here are the ones actually in this machine's store, and they are the
/// whole problem: two are the same person and differ only in what they are for, and the
/// third is a different lawyer entirely. Rendered as distinguished names they are three
/// near-identical lines that have to be compared character by character — which is exactly
/// what a live user reported.
/// </summary>
public class CardCertificateDisplayTests
{
    private const string Zomer =
        "CN=Zomer Gai ID_111111118, OU=Gai Zomer, O=25-111111118, C=IL, " +
        "SERIALNUMBER=01 111111118, T=Adv, SN=Zomer, G=Gai";

    private const string Cohen =
        "CN=Cohen Dana ID_222222226, OU=Dana Cohen, O=25-222222226, C=IL, " +
        "SERIALNUMBER=01 222222226, T=Adv, SN=Cohen, G=Dana";

    private static CardCertificate Card(
        string subject,
        bool clientAuth = true,
        string thumbprint = "0123456789ABCDEF0123456789ABCDEFA1B2C3",
        string? idNumber = "111111118") =>
        new(
            Certificate: null!,
            Thumbprint: thumbprint,
            Subject: subject,
            Issuer: "CN=PersonalID CA",
            NotAfter: new DateTime(2027, 5, 12),
            IdNumber: idNumber,
            SupportsClientAuthentication: clientAuth);

    [Fact]
    public void Names_the_person_rather_than_reprinting_the_whole_subject()
    {
        Assert.Equal("Gai Zomer", Card(Zomer).DisplayName);
        Assert.Equal("Dana Cohen", Card(Cohen).DisplayName);
    }

    [Fact]
    public void Separates_the_signing_certificate_from_the_one_that_connects()
    {
        // The two on a card share a subject exactly. What they are for is the only thing
        // that differs, and it is also the thing that decides whether anything works.
        var tls = Card(Zomer, clientAuth: true);
        var signing = Card(Zomer, clientAuth: false);

        Assert.Equal(tls.DisplayName, signing.DisplayName);
        Assert.NotEqual(tls.Purpose, signing.Purpose);

        // Says what the certificate does, not how it does it. The label is read by someone
        // choosing between two lines that are identical in every other respect, and "TLS"
        // named the mechanism while telling them nothing about which one to pick.
        Assert.Contains("מתחברת", tls.Purpose);
        Assert.DoesNotContain("TLS", tls.Purpose);
        Assert.Contains("חתימה בלבד", signing.Purpose);
    }

    [Fact]
    public void Two_that_are_alike_in_every_other_way_are_still_told_apart()
    {
        // Both certificates on this card came back with the same subject *and* the same
        // purpose. The thumbprint is what is left, and it is always different.
        var first = Card(Zomer, thumbprint: "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAA111111");
        var second = Card(Zomer, thumbprint: "BBBBBBBBBBBBBBBBBBBBBBBBBBBBBB222222");

        Assert.Equal("111111", first.ShortThumbprint);
        Assert.Equal("222222", second.ShortThumbprint);
        Assert.NotEqual(first.ShortThumbprint, second.ShortThumbprint);
    }

    [Fact]
    public void Falls_back_through_the_subjects_own_name_components()
    {
        // Not every issuer writes G= and SN=. The organisational unit repeats the name on
        // these certificates, and the common name is there on all of them.
        Assert.Equal("Gai Zomer", Card("CN=Zomer Gai ID_111111118, OU=Gai Zomer, C=IL").DisplayName);
        Assert.Equal("Zomer Gai ID_111111118", Card("CN=Zomer Gai ID_111111118, C=IL").DisplayName);
    }

    [Fact]
    public void A_subject_it_cannot_read_is_shown_whole_rather_than_blank()
    {
        // An unfamiliar shape must not produce an empty line in the picker — a nameless
        // option is worse than a long one.
        const string odd = "something entirely unexpected";
        Assert.Equal(odd, Card(odd).DisplayName);
    }

    [Fact]
    public void A_short_thumbprint_is_not_truncated_past_itself()
    {
        Assert.Equal("ABC", Card(Zomer, thumbprint: "ABC").ShortThumbprint);
    }
    [Theory]
    [InlineData("111111118", "••••••118")]
    [InlineData(" 000000018 ", "••••••018")]
    [InlineData("12", "••")]
    [InlineData(null, "—")]
    [InlineData("", "—")]
    public void An_id_number_in_a_log_shows_only_its_last_three_digits(string? id, string expected)
    {
        Assert.Equal(expected, Ahabal.Core.Security.CertificateResolver.MaskIdNumber(id));
    }
}
