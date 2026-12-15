using System.Text.Json;

using Ahabal.Core.Portal;

using Xunit;

namespace Ahabal.Core.Tests;

/// <summary>
/// Reading and switching the identity נט המשפט acts under.
///
/// The three identities here are the ones the live portal returned for this card, from the
/// header's own select: a lawyer, an association they represent, and the private person
/// behind both. They matter because the portal shows a different set of cases under each —
/// so collecting under the wrong one files somebody else's cases under this one's name.
/// </summary>
[Collection(PortalLogBound.Name)]
public class PortalIdentityTests
{
    private const string Lawyer = "1";
    private const string Association = "2";
    private const string Person = "3";

    /// <summary>
    /// A portal whose header carries the identity picker, as the live one does.
    /// </summary>
    private class IdentityPortal : RecordingBrowser
    {
        public string Current { get; set; } = Lawyer;

        /// <summary>Identities the portal refuses to switch to, so a stuck picker can be staged.</summary>
        public HashSet<string> Refuses { get; } = [];

        /// <summary>The value the page has been set to but not yet posted back.</summary>
        private string? _pending;

        public List<(string Target, string Argument)> Clicks { get; } = [];

        /// <summary>
        /// The control's name prefix changes with the page — Header1, header, _ctl0:Header —
        /// so anything that writes the postback target down rather than reading it off the
        /// element will work on the home page and nowhere else.
        /// </summary>
        public string Prefix { get; set; } = "_ctl0:Header";

        private static readonly Dictionary<string, string> Labels = new()
        {
            [Lawyer] = "עו\"ד גיא זומר מ.ר. 12345",
            [Association] = "התמנון - מידע ציבורי לכל (ע\"ר) ת\"ז 111111118",
            [Person] = "ת\"ז 111111118",
        };

        public override Task<string> EvaluateAsync(string script, CancellationToken cancellationToken = default)
        {
            if (script.Contains("ddlUserIdentityType", StringComparison.Ordinal))
            {
                if (script.Contains("const wanted", StringComparison.Ordinal))
                {
                    var start = script.IndexOf("const wanted = ", StringComparison.Ordinal)
                                + "const wanted = ".Length;
                    var end = script.IndexOf(';', start);
                    var wanted = JsonSerializer.Deserialize<string>(script[start..end]) ?? "";

                    if (!Labels.ContainsKey(wanted))
                    {
                        return Task.FromResult(
                            """{"ok":false,"reason":"no-option","available":["1","2","3"]}""");
                    }

                    _pending = wanted;
                    return Task.FromResult(
                        JsonSerializer.Serialize(new { ok = true, label = Labels[wanted] }));
                }

                return Task.FromResult(JsonSerializer.Serialize(new
                {
                    found = true,
                    target = $"{Prefix}:ddlUserIdentityType".Replace(":", "$"),
                    selected = Current,
                    identities = Labels.Select(l => new
                    {
                        value = l.Key,
                        label = l.Value,
                        selected = l.Key == Current,
                    }),
                }));
            }

            return base.EvaluateAsync(script, cancellationToken);
        }

        public override Task<PortalPage> PostBackAsync(
            string target, string argument = "", CancellationToken cancellationToken = default)
        {
            Clicks.Add((target, argument));

            // The postback is what commits the choice the script staged.
            if (target.EndsWith("ddlUserIdentityType", StringComparison.Ordinal)
                && _pending is not null
                && !Refuses.Contains(_pending))
            {
                Current = _pending;
            }

            _pending = null;

            return Task.FromResult(new PortalPage(
                "https://secure.court.gov.il/Ngcs.Web.Secured/HomePage.aspx", 200, false, "דף הבית"));
        }
    }

    private static void Quiet() => PortalLog.Sink = _ => { };

    [Fact]
    public async Task Reads_every_identity_the_card_carries()
    {
        Quiet();
        var portal = new IdentityPortal();

        var list = await new PortalIdentities(portal).ReadAsync();

        Assert.Null(list.Problem);
        Assert.Equal(3, list.Identities.Count);
        Assert.Equal(Lawyer, list.Selected);
        Assert.Contains(list.Identities, i => i.Label.Contains("עו\"ד גיא זומר"));
        Assert.Contains(list.Identities, i => i.Label.Contains("התמנון"));
        Assert.Single(list.Identities, i => i.Selected);
    }

    [Fact]
    public async Task Switches_to_another_identity_and_confirms_it_took()
    {
        Quiet();
        var portal = new IdentityPortal();

        var problem = await new PortalIdentities(portal).SelectAsync(Association);

        Assert.Null(problem);
        Assert.Equal(Association, portal.Current);
    }

    [Fact]
    public async Task Posts_back_the_target_the_page_actually_carries()
    {
        Quiet();
        // The folder screens render the control under a different prefix from the home
        // page. A target written down here rather than read off the element would post
        // back to a control that does not exist on this page.
        var portal = new IdentityPortal { Prefix = "Header1" };

        await new PortalIdentities(portal).SelectAsync(Person);

        var click = Assert.Single(portal.Clicks);
        Assert.Equal("Header1$ddlUserIdentityType", click.Target);
    }

    [Fact]
    public async Task An_identity_that_did_not_change_is_a_failure_and_not_a_quiet_success()
    {
        Quiet();
        var portal = new IdentityPortal();
        portal.Refuses.Add(Association);

        var problem = await new PortalIdentities(portal).SelectAsync(Association);

        // Everything collected afterwards is attributed to the identity that was asked
        // for. A switch that silently did not happen files one person's cases under
        // another's name, which is the same class of failure as opening the wrong case.
        Assert.NotNull(problem);
        Assert.Contains("הזהות לא הוחלפה", problem);
        Assert.Contains("עו\"ד גיא זומר", problem);
        Assert.Equal(Lawyer, portal.Current);
    }

    [Fact]
    public async Task A_postback_that_never_answers_is_reported_in_words_a_lawyer_can_act_on()
    {
        Quiet();
        var portal = new StuckPortal();

        var problem = await new PortalIdentities(portal).SelectAsync(Association);

        Assert.NotNull(problem);

        // What surfaced on screen was "הדף לא הגיב ל-postback בזמן סביר:
        // Header1$ddlUserIdentityType" — a control id and a timeout, which is the right
        // detail for a log and tells the reader nothing about what failed or what to do.
        Assert.DoesNotContain("ddlUserIdentityType", problem);
        Assert.DoesNotContain("postback", problem);

        Assert.Contains("התמנון", problem);
        Assert.Contains("אפשר לנסות שוב", problem);
    }

    /// <summary>A portal whose identity postback never completes a navigation.</summary>
    private sealed class StuckPortal : IdentityPortal
    {
        public override Task<PortalPage> PostBackAsync(
            string target, string argument = "", CancellationToken cancellationToken = default) =>
            throw new PortalUnavailableException(
                $"הדף לא הגיב ל-postback בזמן סביר: {target}");
    }

    [Fact]
    public async Task Already_being_that_identity_costs_no_postback()
    {
        Quiet();
        var portal = new IdentityPortal();

        var problem = await new PortalIdentities(portal).SelectAsync(Lawyer);

        Assert.Null(problem);
        Assert.Empty(portal.Clicks);
    }

    [Fact]
    public async Task An_identity_the_portal_does_not_offer_names_the_ones_it_does()
    {
        Quiet();
        var portal = new IdentityPortal();

        var problem = await new PortalIdentities(portal).SelectAsync("99");

        Assert.NotNull(problem);
        Assert.Contains("התמנון", problem);
        Assert.Empty(portal.Clicks);
    }

    [Fact]
    public async Task A_page_with_no_picker_says_so_rather_than_reporting_no_identities()
    {
        Quiet();
        var portal = new NoPickerPortal();

        var list = await new PortalIdentities(portal).ReadAsync();

        // An empty list would read as a card with no identities, which is not a state that
        // exists — it means the page was not the one we thought.
        Assert.NotNull(list.Problem);
        Assert.Empty(list.Identities);
    }

    private sealed class NoPickerPortal : RecordingBrowser
    {
        public override Task<string> EvaluateAsync(string script, CancellationToken cancellationToken = default) =>
            script.Contains("ddlUserIdentityType", StringComparison.Ordinal)
                ? Task.FromResult("""{"found":false,"identities":[]}""")
                : base.EvaluateAsync(script, cancellationToken);
    }

    // ---- two identities, side by side on disk ---------------------------------------

    private static PortalResult CaseList(params (string Number, string Name)[] rows) => new()
    {
        What = "התיקים שלי",
        Success = true,
        Rows = [.. rows.Select(r => new PortalRow
        {
            Labels = new Dictionary<string, string>
            {
                ["CaseDisplayIdentifier"] = "מספר תיק",
                ["CaseName"] = "שם התיק",
            },
            Fields = new Dictionary<string, string>
            {
                ["CaseDisplayIdentifier"] = r.Number,
                ["CaseName"] = r.Name,
            },
        })],
    };

    [Fact]
    public void One_identitys_cases_do_not_erase_anothers()
    {
        var snapshot = new PortalSnapshot();

        PortalStore.MergeCases(snapshot, CaseList(("80001-05-26", "אלמוני נ' המשרד")), Lawyer);
        PortalStore.MergeCases(snapshot, CaseList(("11001-01-26", "פלמוני נ' משטרה")), Association);

        // Both, not the second only. A lawyer who switched identity and synced would
        // otherwise have watched the other identity's cases disappear from the list.
        Assert.Equal(2, snapshot.Cases.Count);
        Assert.Single(snapshot.Cases, c => c.Identity == Lawyer);
        Assert.Single(snapshot.Cases, c => c.Identity == Association);
    }

    [Fact]
    public void Collecting_again_replaces_only_that_identitys_cases()
    {
        var snapshot = new PortalSnapshot();

        PortalStore.MergeCases(snapshot, CaseList(("80001-05-26", "אלמוני")), Lawyer);
        PortalStore.MergeCases(snapshot, CaseList(("11001-01-26", "פלמוני")), Association);

        // The lawyer's list has changed since: one case closed, another opened.
        PortalStore.MergeCases(snapshot, CaseList(("70000-01-26", "חדש")), Lawyer);

        Assert.Equal(2, snapshot.Cases.Count);
        Assert.Single(snapshot.Cases, c => c.CaseNumber.Contains("70000"));
        Assert.Single(snapshot.Cases, c => c.CaseNumber.Contains("11001"));
        Assert.DoesNotContain(snapshot.Cases, c => c.CaseNumber.Contains("80001"));
    }

    [Fact]
    public void An_identity_that_genuinely_has_no_cases_clears_only_its_own()
    {
        var snapshot = new PortalSnapshot();

        PortalStore.MergeCases(snapshot, CaseList(("80001-05-26", "אלמוני")), Lawyer);
        PortalStore.MergeCases(snapshot, CaseList(("11001-01-26", "פלמוני")), Association);

        PortalStore.MergeCases(
            snapshot,
            new PortalResult { What = "התיקים שלי", Success = true, GenuinelyEmpty = true },
            Association);

        Assert.Single(snapshot.Cases);
        Assert.Equal(Lawyer, snapshot.Cases[0].Identity);
    }

    [Fact]
    public void A_narrowed_search_adds_to_an_identitys_list_and_removes_nothing()
    {
        var snapshot = new PortalSnapshot();

        PortalStore.MergeCases(
            snapshot, CaseList(("80001-05-24", "ישן"), ("81001-11-26", "קיים")), Lawyer);

        // The case search reads only the months around one number. What it found is added;
        // what it could not have seen stays.
        var added = PortalStore.AddCases(
            snapshot, CaseList(("90001-12-26", "חדש"), ("81001-11-26", "קיים, מעודכן")), Lawyer);

        Assert.Equal(1, added);
        Assert.Equal(3, snapshot.Cases.Count);
        Assert.Single(snapshot.Cases, c => c.CaseNumber.Contains("80001"));
        Assert.Single(snapshot.Cases, c => c.CaseNumber.Contains("90001") && c.Identity == Lawyer);
        Assert.Equal("קיים, מעודכן", snapshot.Cases.Single(c => c.CaseNumber.Contains("81001")).CaseName);
    }

    [Fact]
    public void A_narrowed_search_that_found_nothing_clears_nothing()
    {
        var snapshot = new PortalSnapshot();

        PortalStore.MergeCases(snapshot, CaseList(("80001-05-24", "ישן")), Lawyer);

        PortalStore.AddCases(
            snapshot,
            new PortalResult { What = "התיקים שלי", Success = true, GenuinelyEmpty = true },
            Lawyer);

        Assert.Single(snapshot.Cases);
    }

    [Fact]
    public void A_failed_collection_still_leaves_every_identity_alone()
    {
        var snapshot = new PortalSnapshot();

        PortalStore.MergeCases(snapshot, CaseList(("80001-05-26", "אלמוני")), Lawyer);

        var outcome = PortalStore.MergeCases(
            snapshot,
            new PortalResult { What = "התיקים שלי", Success = false, Problem = "הדף לא נטען" },
            Lawyer);

        // A bad read never destroys a good one — the rule this whole store exists for, and
        // scoping the replacement must not have quietly weakened it.
        Assert.Equal(PortalSaveOutcome.NotCollected, outcome);
        Assert.Single(snapshot.Cases);
        Assert.NotNull(snapshot.Notice);
    }

    [Fact]
    public async Task A_case_is_opened_as_the_identity_that_can_see_it()
    {
        Quiet();
        var portal = new CaseListPortal();

        var problem = await new PortalCaseCollector(portal) { Identity = Association }
            .OpenCaseAsync("80001-05-26", default);

        // The switch has to happen before the list is asked for. Asking first and switching
        // after would search one identity's list and open from another's.
        Assert.Equal(Association, portal.SwitchedBefore);
        Assert.NotNull(problem);
    }

    /// <summary>Records which identity was in force when the case list was read.</summary>
    private sealed class CaseListPortal : IdentityPortal
    {
        public string? SwitchedBefore { get; private set; }

        public override Task<int> WaitForRowsAsync(TimeSpan timeout, CancellationToken cancellationToken = default)
        {
            SwitchedBefore ??= Current;
            return Task.FromResult(0);
        }
    }

    [Fact]
    public void The_switch_script_carries_the_value_as_a_literal()
    {
        // Embedded as JSON rather than pasted in, so a value carrying a quote cannot break
        // out of the script it is placed in.
        const string hostile = "2\" || alert(1) || \"";
        var script = PortalScripts.SelectIdentity(hostile);

        // Read back the way the page would, rather than matched as text: the encoder is
        // free to write a quote as \" or as ", and only one of those is a bug.
        var start = script.IndexOf("const wanted = ", StringComparison.Ordinal) + "const wanted = ".Length;
        var end = script.IndexOf(';', start);

        Assert.Equal(hostile, JsonSerializer.Deserialize<string>(script[start..end]));
    }
}
