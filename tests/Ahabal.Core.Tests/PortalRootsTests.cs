using Ahabal.Core.Portal;
using Ahabal.Core.Storage;

using Xunit;

namespace Ahabal.Core.Tests;

/// <summary>
/// What counts as נט המשפט — the question a browser holding a session must never get wrong.
/// </summary>
public class PortalRootsTests
{
    [Theory]
    [InlineData("https://secure.court.gov.il/Ngcs.Web.Secured/HomePage.aspx")]
    [InlineData("https://www.court.gov.il/NGCS.Web.Site/HomePage.aspx")]
    [InlineData("https://court.gov.il/")]
    [InlineData("https://SECURE.Court.Gov.Il/x")]
    public void The_courts_own_hosts_are_home(string address)
    {
        Assert.True(PortalRoots.IsCourtHost(address));
    }

    [Theory]
    // The sign-in service is somewhere a hidden browser must never wander by itself.
    [InlineData("https://login.gov.il/nidp/saml2/sso")]
    // Not https: a session sent in the clear is not a session to keep.
    [InlineData("http://secure.court.gov.il/Ngcs.Web.Secured/HomePage.aspx")]
    // The name appears, and the server is somebody else's.
    [InlineData("https://court.gov.il.example.com/")]
    [InlineData("https://evilcourt.gov.il/")]
    [InlineData("https://example.com/?next=https://secure.court.gov.il/")]
    [InlineData("about:blank")]
    [InlineData("")]
    [InlineData(null)]
    public void Anything_else_is_not(string? address)
    {
        Assert.False(PortalRoots.IsCourtHost(address));
    }

    [Fact]
    public void The_only_trusted_national_identity_root_is_the_one_a_live_sign_in_landed_on()
    {
        // Seen on 13.9: securesso.court.gov.il/Ngcs.Web.Secured/LawyerHomePage.aspx. A root written
        // here from a guess is how a collector would read a login page as a list of cases.
        Assert.Equal(["https://securesso.court.gov.il/Ngcs.Web.Secured/"], PortalRoots.VerifiedNationalIdRoots);
    }

    [Fact]
    public void The_card_root_is_not_trusted_for_a_national_identity_session()
    {
        // Opened in the same signed-in session, secure.court.gov.il failed before any page came.
        Assert.DoesNotContain(PortalRoots.CardRoot, PortalRoots.VerifiedNationalIdRoots);
    }

    [Fact]
    public void An_installation_that_chose_a_card_before_modes_existed_is_a_card_installation()
    {
        var settings = new Settings { CertificateThumbprint = "ABC123", AuthMode = null };

        Assert.Equal(AuthModes.Card, settings.EffectiveAuthMode);
        Assert.False(settings.UsesNationalId);
    }

    [Fact]
    public void Nothing_chosen_is_no_mode_rather_than_a_guess()
    {
        Assert.Null(new Settings().EffectiveAuthMode);
    }

    [Fact]
    public void A_national_identity_choice_stands_even_beside_an_old_certificate()
    {
        // Switching modes keeps the thumbprint, so switching back needs no second setup. The
        // thumbprint must not quietly win.
        var settings = new Settings { CertificateThumbprint = "ABC123", AuthMode = AuthModes.NationalId };

        Assert.Equal(AuthModes.NationalId, settings.EffectiveAuthMode);
        Assert.True(settings.UsesNationalId);
    }

    [Fact]
    public void A_mode_nobody_knows_falls_back_to_what_the_certificate_says()
    {
        Assert.Equal(AuthModes.Card, new Settings { CertificateThumbprint = "ABC", AuthMode = "smoke" }.EffectiveAuthMode);
        Assert.Null(new Settings { AuthMode = "smoke" }.EffectiveAuthMode);
    }
}
