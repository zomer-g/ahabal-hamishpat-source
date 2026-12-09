using Ahabal.Core.Portal;

using Xunit;

namespace Ahabal.Core.Tests;

/// <summary>
/// A browser signed in with national identity, whose session lives on the SSO host.
/// </summary>
/// <remarks>
/// Re-lists the interface so its root replaces the default one — the same way the real engine
/// answers for its kind.
/// </remarks>
internal sealed class NationalIdBrowser : RecordingBrowser, IPortalBrowser
{
    public string ApplicationRoot => PortalRoots.NationalIdRoot;

    public List<string> Navigated { get; } = [];

    public override Task<PortalPage> NavigateAsync(string url, CancellationToken cancellationToken = default)
    {
        Navigated.Add(url);
        return base.NavigateAsync(url, cancellationToken);
    }
}

/// <summary>
/// Every address a collector builds starts at the browser's own root.
/// </summary>
/// <remarks>
/// The first live national-identity sign-in landed on securesso.court.gov.il, and the card's host
/// failed in that session before any page arrived. A collector still writing the card's address
/// would collect nothing and report that the pages did not load — true, and no help at all.
/// </remarks>
public class NationalIdRootTests
{
    [Fact]
    public async Task Page_methods_go_to_the_national_identity_host_in_that_session()
    {
        var browser = new NationalIdBrowser();

        await new PortalPageMethods(browser).CallAsync(PortalPageMethods.Methods.AllSittings);

        Assert.StartsWith(PortalRoots.NationalIdRoot, Assert.Single(browser.Fetched));
    }

    [Fact]
    public async Task Page_methods_for_the_card_go_where_they_always_went()
    {
        var browser = new RecordingBrowser();

        await new PortalPageMethods(browser).CallAsync(PortalPageMethods.Methods.AllSittings);

        Assert.StartsWith(PortalRoots.CardRoot, Assert.Single(browser.Fetched));
    }

    [Fact]
    public async Task A_root_given_explicitly_still_wins()
    {
        // The public collector names its root, and must keep reaching the public site whatever
        // browser it is handed.
        var browser = new NationalIdBrowser();

        await new PortalPageMethods(browser, PortalPageMethods.PublicRoot)
            .CallAsync(PortalPageMethods.Methods.NumberOfImages);

        Assert.StartsWith(PortalPageMethods.PublicRoot, Assert.Single(browser.Fetched));
    }

    [Fact]
    public async Task The_case_list_starts_at_the_national_identity_home_page_and_never_visits_the_card_host()
    {
        var browser = new NationalIdBrowser();

        try
        {
            await new PortalCollector(browser).CollectMyCasesAsync();
        }
        catch (Exception)
        {
            // What the scripted page led it to conclude is not the question here; where it went is.
        }

        Assert.Equal(PortalRoots.NationalIdRoot + "HomePage.aspx", browser.Navigated.First());
        Assert.DoesNotContain(browser.Navigated.Concat(browser.Fetched),
            url => url.StartsWith(PortalRoots.SecuredHost, StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void An_ordinary_browser_never_says_a_sign_in_is_required()
    {
        IPortalBrowser browser = new RecordingBrowser();

        Assert.False(browser.SignInRequired);
        Assert.Equal(PortalRoots.CardRoot, browser.ApplicationRoot);
    }
}
