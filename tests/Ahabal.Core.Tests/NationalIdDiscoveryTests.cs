using Ahabal.Core.Portal;

using Xunit;

namespace Ahabal.Core.Tests;

/// <summary>
/// What a national-identity sign-in leaves behind in writing — where it went, and nothing else.
/// </summary>
public class NationalIdDiscoveryTests
{
    private static readonly DateTimeOffset At = new(2026, 9, 13, 10, 0, 0, TimeSpan.FromHours(3));

    [Theory]
    [InlineData(
        "https://login.gov.il/nidp/saml2/sso?SAMLRequest=PHNhbWxwOkF1dGhu&RelayState=abc#frag",
        "https://login.gov.il/nidp/saml2/sso")]
    [InlineData(
        "https://SECURE.court.gov.il/Ngcs.Web.Secured/HomePage.aspx?token=secret",
        "https://secure.court.gov.il/Ngcs.Web.Secured/HomePage.aspx")]
    public void An_address_is_written_down_without_its_query(string address, string expected)
    {
        // The query is where a SAML request, a relay state or a token travels.
        Assert.Equal(expected, PortalAddress.WithoutQuery(address));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("about:blank")]
    [InlineData("data:text/html,hello")]
    public void Anything_that_is_not_a_web_address_is_not_written_at_all(string? address)
    {
        Assert.Null(PortalAddress.WithoutQuery(address));
    }

    [Fact]
    public void The_record_keeps_the_route_and_the_landing_but_no_query_anywhere()
    {
        var outcome = new NationalIdSignInOutcome(
            Completed: true,
            LandingUrl: "https://secure.court.gov.il/Ngcs.Web.Secured/HomePage.aspx?sid=1",
            Title: "נט המשפט - דף הבית",
            IdentitySelectorPresent: true,
            IdentityOptions: 3,
            Route:
            [
                "https://www.court.gov.il/NGCS.Web.Site/HomePage.aspx",
                "https://login.gov.il/nidp/saml2/sso?SAMLRequest=PHNhbWxw",
                "about:blank",
                "https://secure.court.gov.il/Ngcs.Web.Secured/HomePage.aspx?sid=1",
            ],
            Problem: null);

        var reading = PortalSessionClassifier.Classify(outcome.LandingUrl, true, []);
        var record = NationalIdDiscovery.From(outcome, reading, At);
        var json = record.ToJson();

        Assert.Equal("https://secure.court.gov.il/Ngcs.Web.Secured/", record.LandingRoot);
        Assert.Equal("https://secure.court.gov.il/Ngcs.Web.Secured/HomePage.aspx", record.LandingPage);
        Assert.Equal(3, record.Route.Count);
        Assert.Equal(3, record.IdentityOptions);

        // Unverified, and said so: the first live sign-in is recorded, not trusted.
        Assert.Equal(nameof(PortalSessionState.Unknown), record.State);

        Assert.DoesNotContain("SAMLRequest", json);
        Assert.DoesNotContain("sid=", json);
        Assert.DoesNotContain("?", json);
    }

    [Fact]
    public void A_window_that_did_not_complete_says_why_rather_than_what_the_page_would_have_meant()
    {
        var outcome = new NationalIdSignInOutcome(
            false, null, null, null, null, [], "החלון נסגר לפני שהכניסה הסתיימה.");

        var record = NationalIdDiscovery.From(
            outcome, PortalSessionClassifier.Classify(null, null, []), At);

        Assert.False(record.Completed);
        Assert.Equal("החלון נסגר לפני שהכניסה הסתיימה.", record.Reason);
        Assert.Null(record.LandingRoot);
    }
}
