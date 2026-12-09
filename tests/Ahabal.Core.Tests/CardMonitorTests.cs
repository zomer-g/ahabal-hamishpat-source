using Ahabal.Core.Portal;
using Ahabal.Core.Security;
using Ahabal.Core.Storage;
using Ahabal.Server;

using Xunit;

namespace Ahabal.Core.Tests;

/// <summary>
/// The minute's look at the card reader.
/// </summary>
/// <remarks>
/// Written against the rule this feature is likeliest to break: a PIN dialog is never opened by
/// a timer (docs/STATUS.md §7). The monitor may *say* that the code is wanted; only a button may
/// ask for it. The rest is about saying it once rather than once a minute, and about what a card
/// being taken out has to undo.
///
/// In the host-bound collection because the job runner it drives reads the tracked and watched
/// lists from the shared test data root.
/// </remarks>
[Collection(HostBound.Name)]
public sealed class CardMonitorTests
{
    private sealed class FakeSession : ICardSession
    {
        public bool Unlocked { get; set; }
        public bool Unlocking { get; set; }
        public bool UnlockOpensTheCard { get; set; } = true;
        public int UnlockCalls { get; private set; }
        public int Forgotten { get; private set; }

        /// <summary>What the court's half does on unlock, when it differs from the whole.</summary>
        public bool? CourtOpens { get; set; }
        public CardUnlockReport? Report { get; set; }
        public bool Court { get; private set; }

        public bool IsUnlocked => Unlocked;
        public bool IsUnlocking => Unlocking;
        public bool CourtUnlocked => Court;
        public CardUnlockReport? LastUnlock => Report;

        public Task UnlockAsync(CancellationToken cancellationToken)
        {
            UnlockCalls++;
            Unlocked = UnlockOpensTheCard;
            Court = CourtOpens ?? UnlockOpensTheCard;
            return Task.CompletedTask;
        }

        public void Forget()
        {
            Forgotten++;
            Unlocked = false;
        }
    }

    private readonly FakeSession _session = new();
    private bool _cardInReader = true;
    private bool _certificateInStore = true;
    private string? _thumbprint = "A1B2C3D4E5F60718293A4B5C6D7E8F9012345678";
    private int _announced;

    private static SyncJobs Jobs() => new(
        () => throw new InvalidOperationException("no client in this test"),
        new CaseStore(),
        () => null,
        (_, _) => Task.CompletedTask,
        new WatchStore(),
        () => Task.FromResult<IPortalBrowser?>(null));

    private CardMonitor Monitor(SyncJobs? jobs = null)
    {
        var monitor = new CardMonitor(
            () => new CardReading(_cardInReader, 1, _cardInReader ? null : "אין כרטיס"),
            () => _thumbprint,
            _ => _certificateInStore,
            _session,
            jobs ?? Jobs());

        monitor.OnNeedsUnlock = () => _announced++;
        return monitor;
    }

    private static DateTimeOffset Minute(int n) =>
        new DateTimeOffset(2026, 9, 12, 13, 0, 0, TimeSpan.FromHours(3)).AddMinutes(n);

    private void TakeOut()
    {
        _cardInReader = false;
        // Certificate propagation removes the card's certificates with the card.
        _certificateInStore = false;
    }

    private void PutBack()
    {
        _cardInReader = true;
        _certificateInStore = true;
    }

    [Fact]
    public void The_minute_s_look_never_asks_the_card_for_its_code()
    {
        var monitor = Monitor();

        for (var minute = 0; minute < 5; minute++) monitor.Tick(Minute(minute));

        Assert.Equal(0, _session.UnlockCalls);
        Assert.True(monitor.State.NeedsUnlock);
    }

    [Fact]
    public void A_card_that_arrives_is_announced_once_and_not_once_a_minute()
    {
        var monitor = Monitor();

        monitor.Tick(Minute(0));
        monitor.Tick(Minute(1));
        monitor.Tick(Minute(2));

        Assert.Equal(1, _announced);
    }

    [Fact]
    public void Nothing_is_announced_before_a_certificate_has_been_chosen()
    {
        _thumbprint = null;
        var monitor = Monitor();

        monitor.Tick(Minute(0));

        Assert.Equal(0, _announced);
        Assert.False(monitor.State.CertificateConfigured);
        Assert.False(monitor.State.NeedsUnlock);
    }

    [Fact]
    public void A_card_whose_certificate_was_not_chosen_is_not_announced()
    {
        // A colleague's card in the reader. Offering its code would end in Windows' own "the
        // operation requires a different smart card" — the dialog this machine has already shown.
        _certificateInStore = false;
        var monitor = Monitor();

        monitor.Tick(Minute(0));

        Assert.Equal(0, _announced);
        Assert.True(monitor.State.CardInReader);
        Assert.False(monitor.State.CertificateOnCard);
        Assert.False(monitor.State.NeedsUnlock);
    }

    [Fact]
    public void Taking_the_card_out_forgets_the_session_and_its_return_is_announced_again()
    {
        var monitor = Monitor();

        monitor.Tick(Minute(0));
        _session.Unlocked = true;
        monitor.Tick(Minute(1));
        Assert.False(monitor.State.NeedsUnlock);

        TakeOut();
        monitor.Tick(Minute(2));

        Assert.Equal(1, _session.Forgotten);
        Assert.False(monitor.State.CardInReader);

        PutBack();
        monitor.Tick(Minute(3));

        Assert.Equal(2, _announced);
        Assert.True(monitor.State.NeedsUnlock);
    }

    [Fact]
    public void A_card_that_was_never_usable_has_no_session_to_forget()
    {
        _certificateInStore = false;
        var monitor = Monitor();

        monitor.Tick(Minute(0));
        TakeOut();
        monitor.Tick(Minute(1));

        Assert.Equal(0, _session.Forgotten);
    }

    [Fact]
    public void Not_now_holds_until_the_card_comes_out_and_goes_back_in()
    {
        var monitor = Monitor();

        monitor.Tick(Minute(0));
        monitor.Dismiss();
        monitor.Tick(Minute(1));

        Assert.True(monitor.State.Dismissed);
        Assert.Equal(1, _announced);

        TakeOut();
        monitor.Tick(Minute(2));
        PutBack();
        monitor.Tick(Minute(3));

        Assert.False(monitor.State.Dismissed);
        Assert.Equal(2, _announced);
    }

    [Fact]
    public void A_prompt_already_on_screen_is_not_announced_over()
    {
        // The launch-time sync, say, already asking for the code. A notification telling the
        // lawyer to enter it, raised over the very dialog asking for it, is noise at best.
        _session.Unlocking = true;
        var monitor = Monitor();

        monitor.Tick(Minute(0));

        Assert.Equal(0, _announced);
        Assert.False(monitor.State.NeedsUnlock);
        Assert.True(monitor.State.Unlocking);

        // And once that prompt is abandoned, the next look does announce.
        _session.Unlocking = false;
        monitor.Tick(Minute(1));

        Assert.Equal(1, _announced);
    }

    [Fact]
    public async Task Pressing_the_button_asks_once_and_says_so_when_the_card_did_not_open()
    {
        var jobs = Jobs();
        var monitor = Monitor(jobs);
        monitor.Tick(Minute(0));

        _session.UnlockOpensTheCard = false;
        var state = await monitor.UnlockAsync();

        Assert.Equal(1, _session.UnlockCalls);
        Assert.NotNull(state.UnlockProblem);
        Assert.True(state.NeedsUnlock);
        Assert.DoesNotContain(jobs.All, j => j.Kind == "allCases");
    }

    // ---- one half open, the other not ---------------------------------------------------------
    //
    // Reported live, 4.11: "the code is asked for once, not twice, and the cases do not sync" —
    // the lawyer pressed "נסו שוב", typed the code into the one dialog that appeared, and came
    // back to the same red strip. Either half failing used to sync nothing, and the strip
    // guessed at a dialog closed unanswered while the reason sat in a log.

    [Fact]
    public async Task When_only_the_court_s_half_opens_the_cases_sync_and_the_strip_says_the_site_is_closed()
    {
        var monitor = Monitor();
        monitor.Tick(Minute(0));

        _session.UnlockOpensTheCard = false;
        _session.CourtOpens = true;
        _session.Report = new CardUnlockReport(null, "דפדפן הפורטל לא עלה: WebView2 חסר.");

        var state = await monitor.UnlockAsync();

        Assert.True(state.CourtUnlocked);
        Assert.False(state.Unlocked);
        Assert.NotNull(state.UnlockProblem);
        Assert.StartsWith("הקוד הראשון התקבל, והתיקים מסתנכרנים", state.UnlockProblem);
        Assert.Contains("WebView2 חסר", state.UnlockProblem);

        // Still asking — but now only for the site's half.
        Assert.True(state.NeedsUnlock);
    }

    [Fact]
    public async Task When_the_court_s_half_fails_the_strip_says_why_rather_than_guessing()
    {
        var jobs = Jobs();
        var monitor = Monitor(jobs);
        monitor.Tick(Minute(0));

        _session.UnlockOpensTheCard = false;
        _session.Report = new CardUnlockReport("הקוד שהוזן שגוי. (0x8010006B)", null);

        var state = await monitor.UnlockAsync();

        Assert.False(state.CourtUnlocked);
        Assert.Contains("הקוד שהוזן שגוי", state.UnlockProblem);
        Assert.DoesNotContain("ייתכן שחלון הקוד נסגר", state.UnlockProblem);
        Assert.DoesNotContain(jobs.All, j => j.Kind == "allCases");
    }

    [Fact]
    public async Task When_the_fix_is_in_settings_the_strip_sends_the_lawyer_there_rather_than_offering_a_retry()
    {
        // 4.11, in 0.6.4: "ממשק בתי תוכנה לא נפתח: חסר מספר הזהות בהגדרות. אפשר לנסות שוב." —
        // and trying again could only bring the same row back.
        var monitor = Monitor();
        monitor.Tick(Minute(0));

        _session.UnlockOpensTheCard = false;
        _session.Report = new CardUnlockReport("מספר הזהות לא נקרא מהתעודה.", null, FixInSettings: true);

        var state = await monitor.UnlockAsync();

        Assert.True(state.UnlockFixInSettings);
        Assert.DoesNotContain("אפשר לנסות שוב", state.UnlockProblem);
    }

    [Fact]
    public void Without_the_card_the_passes_that_need_it_do_not_start()
    {
        // 10.9: a launch with the card out walked all ten cases and marked every one "נכשל".
        var jobs = Jobs();
        jobs.CourtReachable = () => false;

        Assert.Null(jobs.StartStartupSync(force: true));
        Assert.Null(jobs.StartBackgroundSweep());
    }

    // ---- no card, no prompt ------------------------------------------------------------------
    //
    // Reported live: with no card anywhere near the machine, the PIN dialog kept coming up. Two
    // doors let it through. Opening or adding a case started a sync that was never checked
    // against the reader, and its first step asked Windows for the card's key; and before the
    // minute's first look, "unknown" refused nothing at all.

    private int _warmUps;

    private SyncJobs CountingJobs() => new(
        () => throw new InvalidOperationException("the card was reached for"),
        new CaseStore(),
        () => null,
        (_, _) =>
        {
            _warmUps++;
            return Task.CompletedTask;
        },
        new WatchStore(),
        () => Task.FromResult<IPortalBrowser?>(null));

    [Fact]
    public void Opening_or_adding_a_case_with_the_card_out_never_reaches_for_the_card()
    {
        TakeOut();
        var jobs = CountingJobs();
        var monitor = Monitor(jobs);
        jobs.CourtReachable = monitor.LookNow;
        jobs.CourtUnreachableReason = () => monitor.UnavailableReason!;

        var job = jobs.Start("no-such-case-12345-05-2026");

        Assert.Equal("paused", job.Status);
        Assert.NotNull(job.FinishedAt);
        Assert.Contains("אינו מחובר", job.Error);
        Assert.Equal(0, _warmUps);
        Assert.Equal(0, _session.UnlockCalls);
    }

    [Fact]
    public void A_document_with_the_card_out_is_not_fetched_through_it_either()
    {
        TakeOut();
        var jobs = CountingJobs();
        var monitor = Monitor(jobs);
        jobs.CourtReachable = monitor.LookNow;

        var job = jobs.StartDocumentFetch(
            "no-such-case-12345-05-2026", "12345-05-26", "12345-05-26",
            PortalCaseCollector.Folder.Pleas, new PortalPostback("target", "1"), "1", "כתב תביעה");

        Assert.Equal("paused", job.Status);
        Assert.Equal(0, _warmUps);
    }

    [Fact]
    public void A_case_that_never_started_is_not_the_last_sync_to_have_ended()
    {
        // "הסנכרון האחרון הסתיים ב…" dated from a refusal to reach for a missing card would
        // report a sync that never ran.
        TakeOut();
        var jobs = CountingJobs();
        var monitor = Monitor(jobs);
        jobs.CourtReachable = monitor.LookNow;

        jobs.Start("no-such-case-12345-05-2026");

        Assert.Null(jobs.Snapshot().LastOutcome);
    }

    [Fact]
    public void The_reader_is_looked_at_when_the_card_is_needed_not_a_minute_later()
    {
        // The minute's first look comes three seconds after launch. The launch-time sync used
        // to be let through before it, because "unknown" refused nothing.
        TakeOut();
        var monitor = Monitor();

        Assert.Null(monitor.State.CheckedAt);
        Assert.False(monitor.LookNow());
        Assert.NotNull(monitor.State.CheckedAt);
        Assert.Contains("אינו מחובר", monitor.UnavailableReason);
        Assert.Equal(0, _session.UnlockCalls);
    }

    [Fact]
    public void A_card_put_in_since_the_last_look_is_seen_at_once()
    {
        TakeOut();
        var monitor = Monitor();
        monitor.Tick(Minute(0));

        PutBack();

        Assert.True(monitor.LookNow());
        Assert.Null(monitor.UnavailableReason);
    }

    [Fact]
    public void An_installation_without_a_card_is_not_paused_for_one()
    {
        // National identity has no card to be missing; its own gate is the session.
        var jobs = CountingJobs();
        jobs.ApiInUse = false;
        jobs.CourtReachable = () => false;

        var job = jobs.Start("no-such-case-12345-05-2026");

        Assert.NotEqual("paused", job.Status);
    }
}
