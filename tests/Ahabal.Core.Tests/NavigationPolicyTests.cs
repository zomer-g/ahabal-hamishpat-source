using Ahabal.Core.Portal;

using Xunit;

namespace Ahabal.Core.Tests;

/// <summary>
/// Where the engines may go and who the card is shown to. docs/SECURITY-AUDIT.md, S5 and S6.
/// </summary>
public sealed class NavigationPolicyTests
{
    [Theory]
    [InlineData("secure.court.gov.il")]
    [InlineData("www.court.gov.il")]
    [InlineData("securesso.court.gov.il")]
    [InlineData("court.gov.il")]
    [InlineData("SECURE.COURT.GOV.IL")]
    [InlineData("secure.court.gov.il.")]
    public void The_card_answers_the_court(string host) =>
        Assert.True(NavigationPolicy.MayPresentCard(host));

    [Theory]
    [InlineData("attacker.example")]
    [InlineData("evil-court.gov.il")]
    [InlineData("court.gov.il.evil.example")]
    [InlineData("notcourt.gov.il")]
    [InlineData("gov.il")]
    [InlineData("")]
    [InlineData(null)]
    public void The_card_answers_nobody_else(string? host) =>
        Assert.False(NavigationPolicy.MayPresentCard(host));

    [Theory]
    [InlineData("https://secure.court.gov.il/Ngcs.Web.Secured/HomePage.aspx", true)]
    [InlineData("https://www.court.gov.il/NGCS.Web.Site/HomePage.aspx", true)]
    [InlineData("about:blank", true)]
    [InlineData("http://secure.court.gov.il/", false)]
    [InlineData("https://court.gov.il.evil.example/", false)]
    [InlineData("https://evil-court.gov.il/", false)]
    [InlineData("https://attacker.example/?next=court.gov.il", false)]
    [InlineData("file:///C:/Windows/win.ini", false)]
    [InlineData("data:text/html,hi", false)]
    [InlineData("", false)]
    public void An_engine_stays_on_the_court(string uri, bool allowed) =>
        Assert.Equal(allowed, NavigationPolicy.EngineMayNavigate(uri));

    [Fact]
    public void A_popup_with_no_address_yet_is_judged_when_it_gets_one() =>
        Assert.True(NavigationPolicy.EngineMayOpen(""));

    [Theory]
    [InlineData("https://secure.court.gov.il/Ngcs.Web.Secured/Viewer/x.pdf", true)]
    [InlineData("https://attacker.example/x.pdf", false)]
    [InlineData("http://secure.court.gov.il/x.pdf", false)]
    public void Only_a_court_download_is_kept(string uri, bool allowed) =>
        Assert.Equal(allowed, NavigationPolicy.IsExpectedDownload(uri));

    private const string Base = "http://127.0.0.1:51234/";

    [Theory]
    [InlineData("http://127.0.0.1:51234/", true)]
    [InlineData("http://127.0.0.1:51234/cases/12345-05-2026", true)]
    [InlineData("about:blank", true)]
    [InlineData("http://127.0.0.1:51235/", false)]
    [InlineData("http://localhost:51234/", false)]
    [InlineData("https://127.0.0.1:51234/", false)]
    [InlineData("https://attacker.example/", false)]
    [InlineData("https://secure.court.gov.il/", false)]
    public void The_application_window_shows_only_the_application(string uri, bool allowed) =>
        Assert.Equal(allowed, NavigationPolicy.ApplicationMayNavigate(uri, Base));

    [Theory]
    [InlineData("http://127.0.0.1:51234/api/documents/1/content", true)]
    [InlineData("blob:http://127.0.0.1:51234/0b6f3c1e", true)]
    [InlineData("about:blank", true)]
    [InlineData("chrome-extension://mhjfbmdgcfjbbpaeojofohoefgiehjai/index.html", true)]
    [InlineData("https://attacker.example/", false)]
    [InlineData("http://127.0.0.1:9/", false)]
    public void A_frame_inside_it_never_loads_a_remote_site(string uri, bool allowed) =>
        Assert.Equal(allowed, NavigationPolicy.ApplicationFrameMayNavigate(uri, Base));
}

public sealed class SoapDtdTests
{
    [Fact]
    public void A_response_that_declares_entities_is_refused()
    {
        const string bomb =
            "<?xml version=\"1.0\"?><!DOCTYPE lolz [<!ENTITY lol \"lol\"><!ENTITY lol2 \"&lol;&lol;&lol;\">]>" +
            "<soap:Envelope xmlns:soap=\"http://schemas.xmlsoap.org/soap/envelope/\"><soap:Body><r>&lol2;</r></soap:Body></soap:Envelope>";

        Assert.ThrowsAny<Exception>(() => Ahabal.Core.Soap.ResponseUnwrapper.ExtractResultText(bomb));
    }
}
