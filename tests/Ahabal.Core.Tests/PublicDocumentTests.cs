using System.Text.Json;

using Ahabal.Core.Portal;
using Ahabal.Core.Public;

using Xunit;

namespace Ahabal.Core.Tests;

/// <summary>
/// Opening a published decision — and telling the site's "no" from a viewer that did not load.
/// </summary>
/// <remarks>
/// Pinned from a live answer on 12.9.2026. Asked for a published decision, the public site
/// posted back to the results page it was already on and raised
/// <c>MessageLS_DocumentNotAvailable</c>, "מסמך אינו זמין כעת." — the same address, the same
/// title, and frames that were not the viewer. The collector read that as "no viewer id was
/// found", three times in a row, and never said what the site had actually said.
/// </remarks>
public class PublicDocumentTests
{
    private const string Case = "21001-08-21";

    private const string Results =
        "https://www.court.gov.il/NGCS.Web.Site/LocateDecisions/LocateDecisionOutput.aspx";

    private static readonly PortalPostback Open = new("btnDocument", "78557031&525494281&1");

    /// <summary>What the probe answers on the results page after the refused click.</summary>
    private static string Refused() => JsonSerializer.Serialize(new
    {
        documentNumber = (string?)null,
        urls = new[] { Results, "about:blank", "about:blank" },
        title = "איתור החלטות",
        messages = new[] { new { id = "MessageLS_DocumentNotAvailable", text = "מסמך אינו זמין כעת." } },
    });

    [Fact]
    public void A_dialog_raised_in_place_of_the_viewer_is_read_as_the_sites_answer()
    {
        var probe = PublicDecisionCollector.ReadViewerProbe(Refused());

        Assert.Null(probe.DocumentNumber);
        Assert.Equal("מסמך אינו זמין כעת.", probe.Refusal);
        Assert.Equal([Results, "about:blank", "about:blank"], probe.Urls);
    }

    [Fact]
    public void An_answer_without_dialogs_is_not_a_refusal()
    {
        // The probe answered without the field until now, and the secured portal still ignores
        // it. Its absence has to read as "nothing was said", never as an empty refusal.
        var probe = PublicDecisionCollector.ReadViewerProbe(
            """{"documentNumber":null,"urls":["https://www.court.gov.il/x.aspx"],"title":"x"}""");

        Assert.Null(probe.DocumentNumber);
        Assert.Null(probe.Refusal);
    }

    [Fact]
    public void The_viewer_id_is_read_when_the_viewer_opened()
    {
        var probe = PublicDecisionCollector.ReadViewerProbe(
            """{"documentNumber":"31b2bf2ce5ad4f11b845913458eff1d3","urls":[],"title":"מציג","messages":[]}""");

        Assert.Equal("31b2bf2ce5ad4f11b845913458eff1d3", probe.DocumentNumber);
        Assert.Null(probe.Refusal);
    }

    [Fact]
    public async Task A_refused_document_says_what_the_site_said_and_asks_the_viewer_for_nothing()
    {
        var site = new PublicSite();

        var started = DateTimeOffset.UtcNow;
        var result = await new PublicDecisionCollector(site).FetchDocumentAsync(Case, Open);

        Assert.Empty(result.Pages);
        Assert.NotNull(result.Problem);
        Assert.Contains("מסמך אינו זמין כעת.", result.Problem);
        Assert.DoesNotContain("מזהה מסמך של המציג", result.Problem);

        // No viewer was asked for pages: there was no document to ask about.
        Assert.Empty(site.Fetched);
        Assert.Single(site.PostedBack, t => t == Open.Target);

        // The answer was taken when it was given, not after the full wait for a viewer.
        Assert.True(DateTimeOffset.UtcNow - started < TimeSpan.FromSeconds(5));
    }

    /// <summary>
    /// The public decision search as it answered live: home, the search form, results holding
    /// one published decision, and the refusal dialog once its document button is pressed.
    /// </summary>
    private sealed class PublicSite : RecordingBrowser
    {
        public PublicSite()
        {
            GridJson = JsonSerializer.Serialize(new
            {
                ok = true,
                labels = new Dictionary<string, string>
                {
                    ["CaseDisplayIdentifier"] = "מספר תיק",
                    ["DecisionTypeName"] = "סוג החלטה",
                    ["0"] = "מסמך",
                },
                headers = new[] { "מספר תיק", "סוג החלטה", "מסמך" },
                rowCount = 1,
                paging = new { from = 1, to = 1, total = 1 },
                rows = new object[]
                {
                    new Dictionary<string, object>
                    {
                        ["CaseDisplayIdentifier"] = "21001-08-21 ת\"פ",
                        ["DecisionTypeName"] = "החלטה",
                        ["0"] = "",
                        ["__postback_0"] = new { target = Open.Target, argument = Open.Argument },
                    },
                },
            });
        }

        public override Task<PortalPage> PostBackAsync(
            string target, string argument = "", CancellationToken cancellationToken = default)
        {
            PostedBack.Add(target);

            // The menu opens the search form; the search and the document button both land on
            // the results page — the button on the very page it was pressed on.
            var url = target.Contains("btnVerdictLocalization", StringComparison.Ordinal)
                ? "https://www.court.gov.il/NGCS.Web.Site/LocateDecisions/LocateDecisionQuering.aspx"
                : Results;

            return Task.FromResult(new PortalPage(url, 200, false, "איתור החלטות"));
        }

        public override Task<string> EvaluateAsync(string script, CancellationToken cancellationToken = default)
        {
            if (script.Contains("CaseLocatorUC1_BamaCaseIdentifierOptionBoxVT", StringComparison.Ordinal))
                return Task.FromResult("ok");

            if (script.Contains("DocumentNumber=([0-9a-fA-F]{32})", StringComparison.Ordinal))
                return Task.FromResult(Refused());

            return base.EvaluateAsync(script, cancellationToken);
        }
    }
}
