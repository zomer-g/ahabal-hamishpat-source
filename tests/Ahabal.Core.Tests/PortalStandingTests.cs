using System.Text.Json;

using Ahabal.Core.Portal;

using Xunit;

namespace Ahabal.Core.Tests;

/// <summary>
/// Marks every test class that captures the portal trail, so no two of them run at once.
/// </summary>
/// <remarks>
/// <see cref="PortalLog.Sink"/> is a single static, and four classes here assign it — three
/// to silence the trail and one to read it back. xUnit runs test classes in parallel, so
/// whichever assigns last wins, and a test asserting on the lines *it* captured finds them
/// in another class's list instead.
///
/// It failed as a flake in roughly two runs out of three, always in the one test that reads
/// the trail rather than merely silencing it, and always in whichever class happened to lose
/// the race. That is the worst shape a test failure can take: intermittent, and pointing at
/// code that is not the problem.
///
/// The same answer as <see cref="HostBound"/>, for the same reason — shared global state
/// that cannot be made per-test is serialised instead.
/// </remarks>
[CollectionDefinition(PortalLogBound.Name, DisableParallelization = true)]
public class PortalLogBound
{
    public const string Name = "portal-log-bound";
}

/// <summary>
/// The case that will not open until נט המשפט is told who you are in it.
///
/// Three cases in a live practice were reported as permanently unreadable: the row was
/// clicked, the browser stayed on the list, and every reading of it said "refused". It was
/// not a refusal. The portal had answered with a modal — "בחר את מעמדך בתיק" — offering the
/// association and the private person behind it, and nothing was answering it.
///
/// The dialog warns that the choice "עשויה להשפיע/לשנות את זהותך באתר", which is why these
/// tests are as much about what is *not* chosen as about what is. A wrong pick here does not
/// fail loudly; it opens the case as somebody else, and everything collected afterwards is
/// filed under the wrong capacity.
/// </summary>
[Collection(PortalLogBound.Name)]
public class PortalStandingTests
{
    private const string Wanted = "38001-02-26";
    private const string Argument = "83878714";

    private const string Association = "התמנון - מידע ציבורי לכל (ע\"ר)";
    private const string Person = "ת\"ז 111111118";

    /// <summary>
    /// A portal that will not open its one case until the standing dialog is answered.
    ///
    /// The options are the ones the live portal offered on 30.8.2026, spelt as it spelt
    /// them: the association carries the id number of the person behind it, so the person's
    /// own option is a substring of the association's.
    /// </summary>
    private class AsksStandingPortal : RecordingBrowser
    {
        private const string ListUrl =
            "https://secure.court.gov.il/Ngcs.Web.Secured/SearchCase/MyCasesListView.aspx";

        private const string CaseUrl =
            "https://secure.court.gov.il/Ngcs.Web.Secured/FolderCaseDetails/CaseDetails.aspx";

        /// <summary>Which identity the header picker says is in force.</summary>
        public string ActiveIdentity { get; set; } = "2";

        /// <summary>What the dialog offers. Empty means it is not showing at all.</summary>
        public List<string> Offers { get; set; } = [$"{Association} {Person}", Person];

        /// <summary>The confirm button's label, as the portal writes it.</summary>
        public string ConfirmLabel { get; set; } = "אישור";

        /// <summary>
        /// Whether the dialog reports any buttons at all. False reproduces the first live
        /// run: the options were read, and the box the buttons were looked for in was the
        /// table holding the radios, not the modal that holds both.
        /// </summary>
        public bool HasButtons { get; set; } = true;

        /// <summary>Which option was marked, and how. Null while nothing has been chosen.</summary>
        public int? ChosenIndex { get; private set; }

        public string? ChosenKind { get; private set; }

        /// <summary>Whether the "why did it not open" diagnostic was reached.</summary>
        public bool AskedWhyNotOpened { get; private set; }

        public List<(string Target, string Argument)> Clicks { get; } = [];

        private bool _answered;

        public AsksStandingPortal()
        {
            // The case number and the row's argument are written out here rather than
            // interpolated: this is a recording of what the portal returned, and it should
            // read as one.
            GridJson = """
                {"ok":true,
                 "labels":{"CaseDisplayIdentifier":"מספר תיק","CaseName":"שם התיק"},
                 "headers":["מספר תיק","שם התיק"],
                 "rowCount":1,
                 "paging":{"from":1,"to":1,"total":1},
                 "rows":[
                   {"CaseDisplayIdentifier":"38001-02-26","CaseName":"התמנון נ' משרד המשפטים",
                    "__postback_CaseDisplayIdentifier":{"target":"SearchResultsDG:btnCase","argument":"83878714"}}
                 ]}
                """;
        }

        public override Task<PortalPage> PostBackAsync(
            string target, string argument = "", CancellationToken cancellationToken = default)
        {
            Clicks.Add((target, argument));
            PostedBack.Add(target);

            // The row's own click. It opens nothing while the dialog is up — which is
            // exactly what made this look like a refusal.
            if (target == "SearchResultsDG:btnCase")
            {
                return Task.FromResult(Offers.Count == 0 || _answered
                    ? new PortalPage(CaseUrl, 200, false, "פרטים כלליים")
                    : new PortalPage(ListUrl, 200, false, "רשימת התיקים שלי"));
            }

            if (target == "ctl00$Confirm")
            {
                _answered = true;
                return Task.FromResult(new PortalPage(CaseUrl, 200, false, "פרטים כלליים"));
            }

            return Task.FromResult(new PortalPage(ListUrl, 200, false, "רשימת התיקים שלי"));
        }

        public override Task<int> WaitForRowsAsync(
            TimeSpan timeout, CancellationToken cancellationToken = default) => Task.FromResult(1);

        public override Task<string> EvaluateAsync(
            string script, CancellationToken cancellationToken = default)
        {
            if (script.Contains("ddlUserIdentityType", StringComparison.Ordinal))
            {
                return Task.FromResult(JsonSerializer.Serialize(new
                {
                    found = true,
                    target = "Header1$ddlUserIdentityType",
                    selected = ActiveIdentity,
                    identities = new[]
                    {
                        new { value = "1", label = "עו\"ד ישראלה ישראלי מ.ר. 12345", selected = ActiveIdentity == "1" },
                        new { value = "2", label = Association, selected = ActiveIdentity == "2" },
                        new { value = "3", label = Person, selected = ActiveIdentity == "3" },
                    },
                }));
            }

            if (script.Contains("prompt: clean(prompts[0]", StringComparison.Ordinal))
            {
                if (Offers.Count == 0 || _answered)
                    return Task.FromResult("""{"found":false}""");

                return Task.FromResult(JsonSerializer.Serialize(new
                {
                    found = true,
                    prompt = "בחר את מעמדך בתיק. *שים לב כי בחירה זו עשויה להשפיע/לשנות את זהותך באתר.",
                    choices = Offers.Select((label, i) => new
                    {
                        kind = "radio",
                        index = i,
                        value = $"v{i}",
                        label,
                        posts = false,
                    }),
                    buttons = HasButtons
                        ? new[]
                        {
                            new { label = "ביטול", target = "ctl00$Cancel", argument = "" },
                            new { label = ConfirmLabel, target = "ctl00$Confirm", argument = "" },
                        }
                        : [],
                    climbed = HasButtons ? 1 : -1,
                    elsewhere = HasButtons ? [] : new[] { "חיפוש", "נקה" },
                }));
            }

            if (script.Contains("'no-such-choice'", StringComparison.Ordinal))
            {
                var start = script.IndexOf("const wanted = ", StringComparison.Ordinal)
                            + "const wanted = ".Length;
                var end = script.IndexOf(';', start);
                ChosenIndex = int.Parse(script[start..end].Trim());

                var kindStart = script.IndexOf("const kind = ", StringComparison.Ordinal)
                                + "const kind = ".Length;
                var kindEnd = script.IndexOf(';', kindStart);
                ChosenKind = JsonSerializer.Deserialize<string>(script[kindStart..kindEnd].Trim());

                return Task.FromResult("""{"ok":true,"chosen":"v0"}""");
            }

            if (script.Contains("firstVisible:", StringComparison.Ordinal))
            {
                AskedWhyNotOpened = true;
                return Task.FromResult(
                    """{"messages":[],"anchors":1,"firstVisible":true,"anyVisible":true,"documents":1}""");
            }

            if (script.Contains("const needles", StringComparison.Ordinal))
            {
                var start = script.IndexOf("const needles = ", StringComparison.Ordinal)
                            + "const needles = ".Length;
                var end = script.IndexOf(';', start);
                var needles = JsonSerializer.Deserialize<string[]>(script[start..end]) ?? [];

                var shown = _answered ? Wanted.Replace("-", "-") : string.Empty;
                var found = _answered && needles.Any(n => shown.Contains(n, StringComparison.Ordinal));

                return Task.FromResult(JsonSerializer.Serialize(new
                {
                    found,
                    matched = found ? needles : [],
                    url = CaseUrl,
                    title = "פרטים כלליים",
                    length = shown.Length,
                }));
            }

            return base.EvaluateAsync(script, cancellationToken);
        }
    }

    private static List<string> Quiet()
    {
        var lines = new List<string>();
        PortalLog.Sink = lines.Add;
        return lines;
    }

    [Fact]
    public async Task Answers_the_standing_dialog_as_the_identity_the_case_is_collected_under()
    {
        Quiet();
        var portal = new AsksStandingPortal { ActiveIdentity = "2" };

        var problem = await new PortalCaseCollector(portal) { Identity = "2" }
            .OpenCaseAsync(Wanted, CancellationToken.None);

        Assert.Null(problem);
        Assert.Equal(0, portal.ChosenIndex);      // the association, not the person
        Assert.Equal("radio", portal.ChosenKind);
        Assert.Contains(portal.Clicks, c => c.Target == "ctl00$Confirm");
    }

    [Fact]
    public async Task Never_takes_the_association_when_the_case_is_collected_as_the_person()
    {
        // The trap this exists for. The association's option is written as the association
        // followed by the id number of the person behind it, so the person's own option —
        // "ת"ז 111111118" — is a substring of it. Matched loosely and taken greedily, a
        // case belonging to the person opens as the association, and every document
        // collected afterwards is filed under the wrong capacity.
        Quiet();
        var portal = new AsksStandingPortal { ActiveIdentity = "3" };

        var problem = await new PortalCaseCollector(portal) { Identity = "3" }
            .OpenCaseAsync(Wanted, CancellationToken.None);

        Assert.Null(problem);
        Assert.Equal(1, portal.ChosenIndex);
    }

    [Fact]
    public async Task Chooses_nothing_when_no_offered_standing_is_the_one_we_are_acting_as()
    {
        // The lawyer's own identity is not among the capacities offered in this case. There
        // is no safe pick, so there is no pick — and the message says what was offered, so
        // the person reading it can set the case's identity themselves.
        Quiet();
        var portal = new AsksStandingPortal { ActiveIdentity = "1" };

        var problem = await new PortalCaseCollector(portal) { Identity = "1" }
            .OpenCaseAsync(Wanted, CancellationToken.None);

        Assert.NotNull(problem);
        Assert.Null(portal.ChosenIndex);
        Assert.Contains("מעמד", problem);
        Assert.Contains(Association, problem);
        Assert.DoesNotContain("ctl00$Confirm", portal.Clicks.Select(c => c.Target));
    }

    [Fact]
    public async Task Chooses_nothing_when_more_than_one_standing_could_be_the_one_we_hold()
    {
        // Two options carrying the same name is not a case for picking the first. It is a
        // case for stopping: they are different capacities and the portal is asking which.
        Quiet();
        var portal = new AsksStandingPortal
        {
            ActiveIdentity = "2",
            Offers = [$"{Association} {Person}", $"{Association} מיופה כוח"],
        };

        var problem = await new PortalCaseCollector(portal) { Identity = "2" }
            .OpenCaseAsync(Wanted, CancellationToken.None);

        Assert.NotNull(problem);
        Assert.Null(portal.ChosenIndex);
        Assert.Contains("יותר מאחת", problem);
    }

    [Fact]
    public async Task An_exact_name_wins_over_one_that_merely_contains_it()
    {
        // Both options mention the person; only one of them *is* the person.
        Quiet();
        var portal = new AsksStandingPortal
        {
            ActiveIdentity = "3",
            Offers = [$"{Person} — {Association}", Person],
        };

        var problem = await new PortalCaseCollector(portal) { Identity = "3" }
            .OpenCaseAsync(Wanted, CancellationToken.None);

        Assert.Null(problem);
        Assert.Equal(1, portal.ChosenIndex);
    }

    [Fact]
    public async Task Reports_the_dialog_rather_than_the_confirm_when_no_button_can_be_pressed()
    {
        Quiet();
        var portal = new AsksStandingPortal { ActiveIdentity = "2", ConfirmLabel = "המשך לתיק" };

        var problem = await new PortalCaseCollector(portal) { Identity = "2" }
            .OpenCaseAsync(Wanted, CancellationToken.None);

        Assert.NotNull(problem);
        Assert.Contains("אישור", problem);
        Assert.DoesNotContain("ctl00$Confirm", portal.Clicks.Select(c => c.Target));
    }

    [Fact]
    public async Task Says_the_window_had_no_buttons_rather_than_listing_nothing()
    {
        // What the first live run produced: options read, and the report ended
        // "הכפתורים שהוצעו: " with nothing after it — a sentence that names an empty list
        // and explains none of it. The reason was ours (the buttons live beside the radios,
        // not inside them), and the message has to be readable enough to say so.
        var lines = Quiet();
        var portal = new AsksStandingPortal { ActiveIdentity = "2", HasButtons = false };

        var problem = await new PortalCaseCollector(portal) { Identity = "2" }
            .OpenCaseAsync(Wanted, CancellationToken.None);

        Assert.NotNull(problem);
        Assert.Contains("לא נמצאו כפתורים בחלון כלל", problem);
        Assert.Null(portal.ChosenIndex);

        // And the log carries what the page does offer, so the next round starts from
        // evidence instead of from another live run.
        Assert.Contains(lines, l => l.Contains("מה שכן יש בדף") && l.Contains("חיפוש"));
    }

    [Fact]
    public async Task A_click_that_opened_nothing_and_raised_no_dialog_is_still_diagnosed()
    {
        // The dialog is one explanation among several. With no dialog up, the case falls
        // back to reading the page's own message — which is what found this in the first
        // place, and must go on working.
        Quiet();
        var stuck = new StaysOnTheListPortal();

        var problem = await new PortalCaseCollector(stuck) { Identity = null }
            .OpenCaseAsync(Wanted, CancellationToken.None);

        Assert.NotNull(problem);
        Assert.True(stuck.AskedWhyNotOpened);
        Assert.Contains("בלי הודעה", problem);
    }

    /// <summary>A portal that re-renders the list and shows no dialog at all.</summary>
    private sealed class StaysOnTheListPortal : AsksStandingPortal
    {
        public StaysOnTheListPortal() => Offers = [];

        public override Task<PortalPage> PostBackAsync(
            string target, string argument = "", CancellationToken cancellationToken = default)
        {
            Clicks.Add((target, argument));
            PostedBack.Add(target);

            return Task.FromResult(new PortalPage(
                "https://secure.court.gov.il/Ngcs.Web.Secured/SearchCase/MyCasesListView.aspx",
                200, false, "רשימת התיקים שלי"));
        }
    }
}
