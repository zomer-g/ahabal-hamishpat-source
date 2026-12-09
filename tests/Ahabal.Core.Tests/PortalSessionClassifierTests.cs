using Ahabal.Core.Portal;

using Xunit;

namespace Ahabal.Core.Tests;

/// <summary>
/// Reading a page as a national-identity session — and refusing to guess.
/// </summary>
/// <remarks>
/// Where a sign-in through הזדהות לאומית lands has not been observed yet. So "signed in" needs a
/// verified root and the identity selector, and everything short of that is unknown, which stops
/// the work. A collector that took an unrecognised page as a session would read a login screen
/// as a list of cases.
/// </remarks>
public class PortalSessionClassifierTests
{
    private const string CardHome = "https://secure.court.gov.il/Ngcs.Web.Secured/HomePage.aspx";
    private static readonly string[] Verified = ["https://secure.court.gov.il/Ngcs.Web.Secured/"];

    [Fact]
    public void Being_sent_to_the_sign_in_service_means_a_sign_in_is_required()
    {
        var reading = PortalSessionClassifier.Classify(
            "https://login.gov.il/nidp/saml2/sso?id=usernamePasswordSMSOtp", null, Verified);

        Assert.Equal(PortalSessionState.SignInRequired, reading.State);
        Assert.Null(reading.LandingRoot);
    }

    [Fact]
    public void Being_sent_back_to_the_public_site_means_the_session_is_gone()
    {
        var reading = PortalSessionClassifier.Classify(PortalRoots.PublicHome, true, Verified);

        Assert.Equal(PortalSessionState.SignInRequired, reading.State);
    }

    [Fact]
    public void A_court_page_on_a_root_nobody_has_verified_is_unknown_even_with_the_selector()
    {
        // The state the first live sign-in will be in: the list is empty, so whatever it lands
        // on is recorded and nothing is collected until the root has been written down.
        var reading = PortalSessionClassifier.Classify(CardHome, true, []);

        Assert.Equal(PortalSessionState.Unknown, reading.State);
        Assert.Equal("https://secure.court.gov.il/Ngcs.Web.Secured/", reading.LandingRoot);
    }

    [Fact]
    public void A_verified_root_with_the_identity_selector_is_signed_in()
    {
        var reading = PortalSessionClassifier.Classify(CardHome, true, Verified);

        Assert.Equal(PortalSessionState.SignedIn, reading.State);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(null)]
    public void A_verified_root_without_the_selector_is_not_taken_as_signed_in(bool? selector)
    {
        // Null is "could not ask", which is not "absent" — and is not "present" either.
        var reading = PortalSessionClassifier.Classify(CardHome, selector, Verified);

        Assert.Equal(PortalSessionState.Unknown, reading.State);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("about:blank")]
    [InlineData("not an address")]
    public void No_page_at_all_is_unknown(string? address)
    {
        Assert.Equal(PortalSessionState.Unknown, PortalSessionClassifier.Classify(address, true, Verified).State);
    }

    [Fact]
    public void A_look_alike_host_is_not_a_court_page()
    {
        var reading = PortalSessionClassifier.Classify(
            "https://secure.court.gov.il.example.com/Ngcs.Web.Secured/HomePage.aspx", true, Verified);

        Assert.NotEqual(PortalSessionState.SignedIn, reading.State);
    }

    [Theory]
    [InlineData("https://secure.court.gov.il/Ngcs.Web.Secured/HomePage.aspx", "https://secure.court.gov.il/Ngcs.Web.Secured/")]
    [InlineData("https://SECURE.court.gov.il/Ngcs.Web.Secured/", "https://secure.court.gov.il/Ngcs.Web.Secured/")]
    [InlineData("https://www.court.gov.il/NGCS.Web.Site/LocateDecisions/LocateDecisionOutput.aspx", "https://www.court.gov.il/NGCS.Web.Site/")]
    [InlineData("https://secure.court.gov.il/", null)]
    [InlineData("https://login.gov.il/nidp/", null)]
    public void The_landing_root_is_the_application_the_page_belongs_to(string address, string? root)
    {
        Assert.Equal(root, PortalSessionClassifier.LandingRoot(address));
    }

    [Fact]
    public void A_root_matches_whatever_page_under_it_was_verified()
    {
        // The verified list may hold a page rather than a bare root; it is compared as a root.
        var reading = PortalSessionClassifier.Classify(
            "https://secure.court.gov.il/Ngcs.Web.Secured/SearchCase/MyCasesListView.aspx", true, [CardHome]);

        Assert.Equal(PortalSessionState.SignedIn, reading.State);
    }

    [Fact]
    public void The_page_the_first_live_sign_in_settled_on_reads_as_signed_in()
    {
        // Recorded on 13.9, with the selector offering three identities. Its title — "דף כניסה
        // לעורכי דין" — reads like a login page and is not one.
        var reading = PortalSessionClassifier.Classify(
            "https://securesso.court.gov.il/Ngcs.Web.Secured/LawyerHomePage.aspx", true,
            PortalRoots.VerifiedNationalIdRoots);

        Assert.Equal(PortalSessionState.SignedIn, reading.State);
    }

    [Theory]
    // The hops on the way in, from the same recording. None of them is the application.
    [InlineData("https://securesso.court.gov.il/ssoauth")]
    [InlineData("https://securesso.court.gov.il/my.policy")]
    [InlineData("https://securesso.court.gov.il/saml/sp/profile/post/acs")]
    // The card's host, which that session could not open.
    [InlineData(CardHome)]
    public void Nothing_else_on_the_way_in_reads_as_signed_in(string address)
    {
        var reading = PortalSessionClassifier.Classify(address, true, PortalRoots.VerifiedNationalIdRoots);

        Assert.NotEqual(PortalSessionState.SignedIn, reading.State);
    }
}
