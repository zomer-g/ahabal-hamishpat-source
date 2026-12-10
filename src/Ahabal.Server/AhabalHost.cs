using System.Net;

using Ahabal.Core;
using Ahabal.Core.Security;
using Ahabal.Core.Storage;
using Ahabal.Core.Transport;

using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Ahabal.Server;

/// <param name="BaseUrl">The random-port address the shell talks to.</param>
/// <param name="Token">The per-launch token, for that address only.</param>
/// <param name="LocalApiUrl">
/// The fixed integration address, when it is switched on and the port was free. Null
/// otherwise, and <see cref="AhabalHost.LocalApiProblem"/> then says why.
/// </param>
public sealed record HostStartup(string BaseUrl, string Token, string? LocalApiUrl = null);

/// <summary>
/// The in-process API and static host.
///
/// Kestrel rather than WebView2's virtual-host file mapping, for one reason that matters:
/// documents. A real HTTP origin lets document bytes stream to the viewer through an
/// iframe with Range support, instead of a 16MB base64 blob crossing the JS bridge.
/// </summary>
public sealed class AhabalHost : IAsyncDisposable, ICardSession
{
    private WebApplication? _app;

    public LoopbackGuard Guard { get; } = new();

    /// <summary>
    /// Demo mode. Binds the fixture transport instead of the card, so every screen is
    /// clickable with no certificate and no server — which is the situation development
    /// actually happens in.
    /// </summary>
    public bool UseFixtures { get; init; }

    /// <summary>
    /// The way into נט המשפט this process started with: card, national identity, or none chosen.
    /// </summary>
    /// <remarks>
    /// Read once, when the host is built, and never again. The portal engine and its browser
    /// profile are chosen at launch, so a mode saved since then is a mode still owed a restart —
    /// and <c>GET /api/auth</c> says so by comparing the two.
    /// </remarks>
    public string? StartedInAuthMode { get; } = Settings.Load().EffectiveAuthMode;

    /// <summary>
    /// The mode this run's engines follow: the one it started in, or one adopted since — which is
    /// possible only while no engine of the other kind exists.
    /// </summary>
    /// <remarks>
    /// A fresh installation starts with no mode at all, and the wizard is where it gets one. Fixing
    /// the engine at launch made choosing national identity there a dead end: the very next step
    /// opens a sign-in window, and the browser that could open it would only be built on the next
    /// launch. On a first run nothing has been built yet, so nothing stands in the way.
    /// </remarks>
    public string? RunningAuthMode => _adoptedAuthMode ?? StartedInAuthMode;

    private string? _adoptedAuthMode;

    /// <summary>Makes a mode chosen now take effect in this run, when it still can.</summary>
    /// <returns>
    /// False when a portal engine for the other mode is already running. Its profile and its
    /// answer to certificate requests cannot change under it, and only a restart changes it.
    /// </returns>
    public async Task<bool> TryAdoptAuthModeAsync(string mode)
    {
        if (RunningAuthMode == mode) return true;

        var root = mode == AuthModes.NationalId
            ? Core.Portal.PortalRoots.NationalIdRoot
            : Core.Portal.PortalRoots.CardRoot;

        if (Portal is { } engine && engine.ApplicationRoot != root) return false;

        _adoptedAuthMode = mode;

        if (Jobs is { } jobs)
        {
            jobs.ApiInUse = mode != AuthModes.NationalId;

            if (mode == AuthModes.NationalId)
            {
                // A card monitor left running would go on refusing every sync for a card this
                // installation no longer uses.
                if (Card is { } card)
                {
                    Card = null;
                    await card.DisposeAsync().ConfigureAwait(false);
                }

                WireNationalIdGate(jobs);
            }
            else
            {
                jobs.CourtReachable = null;
                jobs.CourtUnreachableReason = null;
                StartCardMonitor();
            }
        }

        return true;
    }

    /// <summary>The sync gate for an installation with no card: the session.</summary>
    private void WireNationalIdGate(SyncJobs jobs)
    {
        // Signed in once is not signed in now: a session that נט המשפט has since ended closes
        // the gate again, until the lawyer signs in from the button.
        jobs.CourtReachable = () =>
            NationalIdSession is { SignedIn: true } && Portal is not { SignInRequired: true };

        jobs.CourtUnreachableReason = () =>
            Portal is { SignInRequired: true }
                ? "הכניסה לנט המשפט פגה. לחצו \"היכנסו\" כדי להיכנס מחדש בהזדהות לאומית."
                : NationalIdSession is { SignedIn: false } session
                    ? $"נדרשת כניסה לנט המשפט בהזדהות לאומית. {session.Reason}"
                    : "נדרשת כניסה לנט המשפט בהזדהות לאומית.";
    }

    /// <summary>
    /// The portal driver, supplied by the shell because WebView2 needs a window and a UI
    /// thread. Null when the shell could not start one — every portal feature then reports
    /// itself unavailable rather than failing at the point of use.
    /// </summary>
    public Core.Portal.IPortalBrowser? Portal { get; set; }

    /// <summary>
    /// Starts the portal browser, supplied by the shell because WebView2 needs a window.
    /// </summary>
    /// <remarks>
    /// It exists because the browser used to be started exactly once, as the window came
    /// up. A lawyer who had not chosen a certificate yet — which is everyone, the first
    /// time — got no portal at all, and choosing one in settings did nothing until the
    /// application was restarted. Nothing said so: every portal feature reported "the
    /// browser is not available" over a settings screen showing a perfectly good
    /// certificate.
    /// </remarks>
    public Func<Task>? StartPortal { get; set; }

    /// <summary>Why the portal browser is not up, when it is not.</summary>
    public string? PortalProblem { get; set; }

    /// <summary>
    /// Opens the national-identity sign-in window and waits for it, supplied by the shell. Null
    /// outside that mode, and in the headless modes, which have no window to open.
    /// </summary>
    public Func<TimeSpan, CancellationToken, Task<Core.Portal.NationalIdSignInOutcome>>? ShowSignIn { get; set; }

    /// <summary>How long the sign-in window waits for the lawyer before it gives up.</summary>
    public static readonly TimeSpan SignInWindow = TimeSpan.FromMinutes(10);

    /// <summary>
    /// What the last sign-in window in this process showed. Null until one has closed.
    /// </summary>
    /// <remarks>
    /// In memory, and deliberately not restored from the discovery record on launch. A session
    /// seen yesterday is not a session today, and nothing collects on the strength of one that
    /// nobody has looked at since the application started.
    /// </remarks>
    public NationalIdSessionStatus? NationalIdSession { get; private set; }

    private int _signingIn;

    /// <summary>True for as long as the sign-in window is open.</summary>
    public bool SigningIn => Volatile.Read(ref _signingIn) == 1;

    /// <summary>The window started by the last <see cref="BeginSignIn"/>, settled or not.</summary>
    public Task SignInCompletion { get; private set; } = Task.CompletedTask;

    /// <summary>
    /// Opens the sign-in window, unless one is already open. Returns at once; the window settles
    /// in the background and <c>GET /api/auth</c> reports it.
    /// </summary>
    /// <remarks>
    /// Called from a button and from nowhere else. A session that has ended stops the work and
    /// says so; it never opens this window by itself, for the same reason the PIN is never
    /// automatic.
    /// </remarks>
    /// <param name="onSettled">Told the result, once, when the window closes.</param>
    /// <param name="verifiedRoots">The allow-list to read the landing against. Tests only.</param>
    /// <returns>False when there is no window to open, or one is already open.</returns>
    public bool BeginSignIn(
        Action<NationalIdSessionStatus>? onSettled = null, IReadOnlyList<string>? verifiedRoots = null)
    {
        if (ShowSignIn is not { } show) return false;
        if (Interlocked.CompareExchange(ref _signingIn, 1, 0) != 0) return false;

        SignInCompletion = Task.Run(() => RunSignInAsync(
            show, verifiedRoots ?? Core.Portal.PortalRoots.VerifiedNationalIdRoots, onSettled));

        return true;
    }

    private async Task RunSignInAsync(
        Func<TimeSpan, CancellationToken, Task<Core.Portal.NationalIdSignInOutcome>> show,
        IReadOnlyList<string> verifiedRoots,
        Action<NationalIdSessionStatus>? onSettled)
    {
        try
        {
            Core.Portal.NationalIdSignInOutcome outcome;

            try
            {
                outcome = await show(SignInWindow, CancellationToken.None).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                outcome = new(false, null, null, null, null, [], $"חלון הכניסה לא נפתח: {ex.Message}");
            }

            var reading = Core.Portal.PortalSessionClassifier.Classify(
                outcome.LandingUrl, outcome.IdentitySelectorPresent, verifiedRoots);
            var discovery = Core.Portal.NationalIdDiscovery.From(outcome, reading, DateTimeOffset.Now);
            var status = AuthState.SessionFrom(discovery);

            if (outcome.Completed)
            {
                // Only a window that came back is written down. A closed or timed-out one says
                // nothing about where נט המשפט lands, and must not overwrite the record that does.
                try
                {
                    discovery.Save();
                }
                catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException)
                {
                    // The record is for reading back later; the session in memory is what counts.
                }
            }

            // Closing the window over a session that already works does not end the session.
            NationalIdSession = !outcome.Completed && NationalIdSession is { SignedIn: true } previous
                ? previous
                : status;

            onSettled?.Invoke(NationalIdSession);
        }
        finally
        {
            Volatile.Write(ref _signingIn, 0);
        }
    }

    /// <summary>
    /// The browser for the public site, which carries no certificate at all.
    /// </summary>
    /// <remarks>
    /// A second engine rather than a mode of the first, and the separation is the feature.
    /// The portal browser answers client-certificate requests with the lawyer's card; this one
    /// answers "none", from a profile that has never held an authenticated session. So a look
    /// at a case nobody here is party to cannot raise a PIN, cannot be attributed to the
    /// lawyer in the court's own access log, and cannot change the identity the secured
    /// collection depends on.
    /// </remarks>
    public Core.Portal.IPortalBrowser? PublicBrowser { get; set; }

    /// <summary>Starts the public browser, supplied by the shell for the same reason.</summary>
    public Func<Task>? StartPublicBrowser { get; set; }

    /// <summary>Why the public browser is not up, when it is not.</summary>
    public string? PublicProblem { get; set; }

    private readonly SemaphoreSlim _publicStart = new(1, 1);

    /// <summary>
    /// The public browser, starting it if it is not already up.
    /// </summary>
    /// <returns>Null when it could not be started; <see cref="PublicProblem"/> says why.</returns>
    public async Task<Core.Portal.IPortalBrowser?> EnsurePublicBrowserAsync()
    {
        if (PublicBrowser is { IsReady: true }) return PublicBrowser;
        if (StartPublicBrowser is null) return null;

        await _publicStart.WaitAsync().ConfigureAwait(false);
        try
        {
            if (PublicBrowser is { IsReady: true }) return PublicBrowser;

            await StartPublicBrowser().ConfigureAwait(false);
            return PublicBrowser is { IsReady: true } ? PublicBrowser : null;
        }
        finally
        {
            _publicStart.Release();
        }
    }

    /// <summary>The public browser's unavailability, in words a screen can show.</summary>
    public string PublicUnavailableReason =>
        PublicProblem ?? "הדפדפן לאתר הציבורי אינו זמין.";

    /// <summary>
    /// Closes the application so a downloaded version can be installed, when the shell has
    /// supplied a way to. Null in a host with no window — the tests, and the diagnostic
    /// modes — and the endpoint then says so rather than pretending to restart.
    /// </summary>
    /// <remarks>
    /// It lives on the host rather than in the update service because only the shell can end
    /// the process cleanly: there are two WebView2 browsers, a Kestrel listener and possibly
    /// a sync writing to a case archive, and a restart that skips their shutdown is a
    /// restart that can leave a half-written archive behind.
    /// </remarks>
    public Action? RequestRestart { get; set; }

    /// <summary>
    /// Closes this copy and opens the one just installed elsewhere, when the shell has
    /// supplied a way to. Given the installed executable's path.
    /// </summary>
    /// <remarks>
    /// Separate from <see cref="RequestRestart"/> because it starts a *different* executable
    /// than the one running: the point of the exercise is to stop running from the folder
    /// this process is in.
    /// </remarks>
    public Action<string>? RequestInstall { get; set; }

    /// <summary>
    /// Opens the Windows folder picker and returns what was chosen, or null if it was
    /// cancelled. Supplied by the shell, because a dialog needs a window and a UI thread.
    /// </summary>
    /// <remarks>
    /// Worth the round trip rather than a text field. The alternative is a lawyer typing a
    /// path, and a mistyped path is either refused — which reads as the choice being ignored
    /// — or accepted and then wrong, which puts a court archive somewhere nobody looks.
    /// </remarks>
    public Func<string?, Task<string?>>? PickFolder { get; set; }

    /// <summary>
    /// Keeps the card's PIN dialog on the right screen, in front, and holding the keyboard,
    /// for as long as the returned token is alive. Supplied by the shell; null elsewhere.
    /// </summary>
    /// <remarks>
    /// It existed already and was applied to exactly one of the two prompts — the browser's.
    /// The other is raised inside this process by the card's own key provider, and got
    /// nothing: it opened wherever Windows put it, behind whatever was in front, with no
    /// caret in the field. Two dialogs asking the same question and behaving differently
    /// reads as one of them being a different, more suspicious thing.
    /// </remarks>
    public Func<IDisposable>? WatchPinPrompt { get; set; }

    /// <summary>
    /// Raises both PIN prompts, back to back, before any work that takes time.
    /// </summary>
    /// <remarks>
    /// Two separate TLS clients reach נט המשפט — this process for ממשק בתי תוכנה, and the
    /// browser engine in its own process for the site — and this card holds no PIN cache, so
    /// each handshake asks separately. That is structural and cannot be reduced to one
    /// prompt. What *was* wrong is when the second one arrived.
    ///
    /// Each prompt used to be raised by whatever first needed the card on that side, and the
    /// identity scan sits between them: the first prompt appeared, then a minute and a half
    /// of collection during which the screen said everything was fine and moving along, and
    /// only then the second. By that point the lawyer has walked away, and a card dialog that
    /// appears unannounced ninety seconds after a successful-looking step reads as a fault.
    ///
    /// So both are forced here, deliberately, in the order the screens announce them. The
    /// first costs one local signature and no network at all — see CardSession — and the
    /// second is a single navigation. Everything slow happens after both are answered.
    /// </remarks>
    public async Task WarmCardAsync(
        Action<string>? announce = null, CancellationToken cancellationToken = default)
    {
        if (UseFixtures) return;

        // No card, no prompt. Both halves below reach for the card's key, and with the card out
        // Windows answers that with a dialog of its own — the one a lawyer kept seeing on a
        // machine whose card was not even plugged in. Whatever called this reports the card's
        // absence in its own words; asking for a code nobody can type would add nothing to it.
        if (CardMissingReason() is { } missing)
        {
            Core.Portal.PortalLog.Write($"חימום כרטיס: לא התבקש קוד — {missing}");
            LastUnlock = new CardUnlockReport(missing, null);
            return;
        }

        var settings = Settings.Load();
        AdoptIdFromCertificate(settings);
        var wantsPortal = settings.CollectFromPortal;

        DiagnosticRecording.Write(
            "קוד",
            $"חימום כרטיס התבקש · ממשק בתי תוכנה פתוח כבר: {(_apiWarmed ? "כן" : "לא")}" +
            $" · איסוף מאתר נט המשפט: {(wantsPortal ? "מופעל" : "כבוי")}" +
            $" · האתר פתוח כבר: {(_portalWarmed && Portal is { IsReady: true } ? "כן" : "לא")}" +
            $" · דפדפן האתר קיים: {(Portal is { IsReady: true } ? "כן" : "לא")}");

        // Held out here so the watcher stops on every way out of the block below, including
        // the two early returns, exactly as the `using` it replaces did.
        IDisposable? placement = null;

        await _cardWarm.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            _warming = true;

            // Both halves already hold a live session. Asking again would cost a navigation
            // and buy nothing — and the portal half is re-warmed if its browser went away,
            // which is the case this flag alone would get wrong.
            if (_apiWarmed && (!wantsPortal || (_portalWarmed && Portal is { IsReady: true })))
            {
                DiagnosticRecording.Write("קוד", "שני החלקים כבר פתוחים — לא התבקש קוד.");
                LastUnlock = new CardUnlockReport(null, null);
                return;
            }

            // Kept half by half, so whoever pressed the button is told which half stayed closed
            // and why — rather than a guess, with the reason left in a log.
            string? courtProblem = null;
            string? siteProblem = null;
            var fixInSettings = false;

            // One watcher across both, so the second dialog is placed and focused exactly
            // like the first. Disposing it stops the watch; it never touches the PIN.
            //
            // Guarded, because of what it costs when it is not. This moves a window; it is
            // the smallest thing on this path and the first, and a throw from it took down
            // the request that raises both prompts — which is the wizard's third step, the
            // one screen a first run cannot get past. A lawyer who cannot see a PIN dialog
            // centred is in a far better place than one holding a 500.
            try
            {
                placement = WatchPinPrompt?.Invoke();
            }
            catch (Exception ex)
            {
                Core.Portal.PortalLog.Write($"חימום כרטיס: מיקום חלון ה‑PIN נכשל: {ex.Message}");
            }

            try
            {
                // ---- 1. this process, for ממשק בתי תוכנה --------------------------------
                if (_apiWarmed)
                {
                    DiagnosticRecording.Write("קוד", "חלק 1 (ממשק בתי תוכנה): כבר פתוח — לא התבקש קוד.");
                }
                else if (string.IsNullOrWhiteSpace(settings.CertificateThumbprint) ||
                         string.IsNullOrWhiteSpace(settings.UserId))
                {
                    // Said, not skipped in silence. Skipped in silence, this left the site's
                    // prompt as the only one, and a strip that blamed a dialog closed unanswered.
                    courtProblem = string.IsNullOrWhiteSpace(settings.CertificateThumbprint)
                        ? "לא נבחרה תעודה בהגדרות."
                        : "מספר הזהות לא נקרא מהתעודה. הזינו אותו בהגדרות, בחלק \"כרטיס חכם\".";
                    fixInSettings = true;

                    Core.Portal.PortalLog.Write($"חימום כרטיס: ממשק בתי תוכנה — לא התבקש קוד: {courtProblem}");
                }
                else
                {
                    announce?.Invoke("בקשה ראשונה מתוך שתיים — הזינו את ה‑PIN של הכרטיס");
                    DiagnosticRecording.Write("קוד", "חלק 1 (ממשק בתי תוכנה): פותח את חלון הקוד הראשון.");

                    var started = DateTimeOffset.UtcNow;

                    try
                    {
                        await _clients().UnlockCardAsync(cancellationToken).ConfigureAwait(false);
                        _apiWarmed = true;

                        Core.Portal.PortalLog.Write(
                            "חימום כרטיס: ממשק בתי תוכנה — נפתח אחרי " +
                            $"{(DateTimeOffset.UtcNow - started).TotalSeconds:0.0} שניות.");
                    }
                    catch (OperationCanceledException)
                    {
                        throw;
                    }
                    catch (Exception ex)
                    {
                        // Never fatal. The call that needs the card will raise its own prompt
                        // and report its own failure in its own words; this is only about
                        // *when* the prompt appears, and a warm-up that failed has changed
                        // nothing except that.
                        courtProblem = ex.Message;
                        Core.Portal.PortalLog.Write($"חימום כרטיס: ממשק בתי תוכנה — נכשל: {ex.Message}");
                        DiagnosticRecording.Write(
                            "קוד",
                            $"חלק 1 נכשל אחרי {(DateTimeOffset.UtcNow - started).TotalSeconds:0.0} שניות — {Describe(ex)}");
                    }
                }

                // ---- 2. the browser's process, for the site -------------------------------
                if (!wantsPortal)
                {
                    DiagnosticRecording.Write("קוד", "חלק 2 (אתר נט המשפט): האיסוף מהאתר כבוי בהגדרות — אין בקשה שנייה.");
                    return;
                }

                announce?.Invoke("בקשה שנייה מתוך שתיים — הזינו את ה‑PIN שוב, עבור אתר נט המשפט");
                DiagnosticRecording.Write("קוד", "חלק 2 (אתר נט המשפט): מעלה את דפדפן האתר.");

                var portal = await EnsurePortalAsync().ConfigureAwait(false);
                if (portal is null)
                {
                    // The silent way out this used to be: no browser, so no second prompt, and
                    // nothing on screen but "the card did not open".
                    siteProblem = PortalUnavailableReason;
                    Core.Portal.PortalLog.Write($"חימום כרטיס: אתר נט המשפט — הדפדפן לא עלה, ולכן לא התבקש קוד שני: {siteProblem}");
                    return;
                }

                DiagnosticRecording.Write("קוד", "חלק 2: הדפדפן עלה — נכנס לאתר, וכאן אמור להיפתח חלון הקוד השני.");
                var navigated = DateTimeOffset.UtcNow;

                try
                {
                    var home = await portal.NavigateAsync(
                        Core.Portal.PortalRoots.CardHome,
                        cancellationToken).ConfigureAwait(false);

                    _portalWarmed = true;
                    Core.Portal.PortalLog.Write(
                        $"חימום כרטיס: אתר נט המשפט — HTTP {home.HttpStatus}, אחרי " +
                        $"{(DateTimeOffset.UtcNow - navigated).TotalSeconds:0.0} שניות.");
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    siteProblem = ex.Message;
                    Core.Portal.PortalLog.Write($"חימום כרטיס: אתר נט המשפט — נכשל: {ex.Message}");
                    DiagnosticRecording.Write(
                        "קוד",
                        $"חלק 2 נכשל אחרי {(DateTimeOffset.UtcNow - navigated).TotalSeconds:0.0} שניות — {Describe(ex)}");
                }
            }
            finally
            {
                LastUnlock = new CardUnlockReport(courtProblem, siteProblem, fixInSettings);
                DiagnosticRecording.Write(
                    "קוד",
                    $"חימום הסתיים · ממשק בתי תוכנה: {(_apiWarmed ? "פתוח" : $"סגור ({courtProblem ?? "לא ידוע"})")}" +
                    $" · אתר נט המשפט: {(!wantsPortal ? "לא נדרש" : _portalWarmed ? "פתוח" : $"סגור ({siteProblem ?? "לא ידוע"})")}");
            }
        }
        finally
        {
            try
            {
                placement?.Dispose();
            }
            catch (Exception ex)
            {
                Core.Portal.PortalLog.Write($"חימום כרטיס: עצירת מעקב חלון ה‑PIN נכשלה: {ex.Message}");
            }
            finally
            {
                // The gate is released whatever the watcher did on its way out. Leaking it
                // would leave every later warm-up waiting on a semaphore nobody holds.
                _warming = false;
                _cardWarm.Release();
            }
        }
    }

    /// <summary>
    /// One warm-up at a time, and only as many as are needed.
    /// </summary>
    /// <remarks>
    /// Every path that needs the card calls the warm-up, and several of them run at once —
    /// ten cases in a sweep is ten calls. Without the gate they would race past each other's
    /// flags and stack PIN dialogs; with it, the first one asks and the rest wait and find
    /// the work already done.
    /// </remarks>
    private readonly SemaphoreSlim _cardWarm = new(1, 1);
    private bool _apiWarmed;
    private bool _portalWarmed;

    /// <summary>
    /// Set while a warm-up holds the gate — that is, while a PIN prompt may be on screen — so
    /// the card monitor does not announce "enter the code" over a dialog already asking for it.
    /// </summary>
    private volatile bool _warming;

    /// <summary>
    /// The minute's look at the reader, once the shell has started it. Null in demo mode and
    /// before <see cref="StartCardMonitor"/>.
    /// </summary>
    public CardMonitor? Card { get; private set; }

    /// <summary>
    /// Told once per insertion that the chosen card is in and its code is wanted. Supplied by
    /// the shell, which is the one that can raise a Windows notification.
    /// </summary>
    public Action? OnCardNeedsUnlock { get; set; }

    /// <inheritdoc />
    public bool IsUnlocked
    {
        get
        {
            if (UseFixtures || !_apiWarmed) return false;

            // The site's half counts only where the site is collected at all. A lawyer who has
            // switched that off has one prompt, not two, and is unlocked after the first.
            return !Settings.Load().CollectFromPortal || (_portalWarmed && Portal is { IsReady: true });
        }
    }

    bool ICardSession.IsUnlocking => _warming;

    /// <inheritdoc />
    public bool CourtUnlocked => !UseFixtures && _apiWarmed;

    /// <inheritdoc />
    public CardUnlockReport? LastUnlock { get; private set; }

    /// <summary>
    /// An exception as a diagnostic recording wants it: its type, its Windows error code and
    /// what it wrapped. The message alone was what the strip showed, and a card driver's refusal
    /// is told apart from another by the code, not the sentence.
    /// </summary>
    internal static string Describe(Exception ex)
    {
        var parts = new List<string>();

        for (var current = ex; current is not null && parts.Count < 4; current = current.InnerException)
        {
            parts.Add($"{current.GetType().Name} (0x{current.HResult:X8}): {current.Message.ReplaceLineEndings(" ")}");
        }

        return string.Join(" ← ", parts);
    }

    Task ICardSession.UnlockAsync(CancellationToken cancellationToken) =>
        WarmCardAsync(announce: null, cancellationToken);

    void ICardSession.Forget() => ForgetCardSession();

    /// <summary>
    /// Forgets that the card was ever unlocked, because it has been taken out.
    /// </summary>
    /// <remarks>
    /// Both flags and the transport's own. Left set, the card's return would find every
    /// warm-up already "done", and the first real call would raise its prompt inside the
    /// handshake — the race CardSession exists to avoid, which surfaces as a connection the
    /// server closed rather than as a code nobody typed.
    /// </remarks>
    public void ForgetCardSession()
    {
        DiagnosticRecording.Write("כרטיס", "הסשן נשכח — שני החלקים ייפתחו מחדש בקוד הבא.");
        _apiWarmed = false;
        _portalWarmed = false;

        try
        {
            // The ungated factory. The gated one looks at the reader first and refuses — and
            // this runs precisely because the card has gone, so it would never reach the
            // client whose unlock it has to forget.
            _rawClients().ForgetCardUnlock();
        }
        catch (Exception)
        {
            // No client could be built — no certificate, or the server not up — so there is no
            // unlock to forget.
        }
    }

    /// <summary>
    /// The half-hourly pass over the watched public cases. Null in demo mode and before
    /// <see cref="StartCardMonitor"/>.
    /// </summary>
    public WatchPassTimer? WatchTimer { get; private set; }

    /// <summary>
    /// Starts looking at the reader once a minute. Called by the shell once its window is up.
    /// </summary>
    /// <remarks>
    /// Not in demo mode, which promises no card. And not before the window exists: what the
    /// look can lead to is a notification, and one raised before there is anything on screen to
    /// explain it reads as coming from nowhere.
    ///
    /// The watched public cases start here too, on their own timer and in every mode. They need
    /// no card, and they used to be scheduled from inside the card monitor's minute — which an
    /// installation with no card would never have run.
    /// </remarks>
    public void StartCardMonitor()
    {
        if (UseFixtures || Card is not null) return;
        if (Jobs is not { } jobs) return;

        if (WatchTimer is null)
        {
            WatchTimer = WatchPassTimer.For(jobs);
            WatchTimer.Start();
        }

        // No reader to watch in a mode that has no card, and nothing to gate on one: a card
        // monitor here would find no certificate and refuse every sync for a card nobody uses.
        //
        // The gate is the session instead, and it starts closed. Nothing collects in this mode
        // until a sign-in in this process has been read as signed in — which, while the verified
        // roots are still empty, is never.
        if (RunningAuthMode == AuthModes.NationalId)
        {
            WireNationalIdGate(jobs);
            return;
        }

        var monitor = new CardMonitor(
            CardPresence.Read,
            () => Settings.Load().CertificateThumbprint,
            CardPresence.CertificateInStore,
            this,
            jobs)
        {
            OnNeedsUnlock = () => OnCardNeedsUnlock?.Invoke(),
        };

        // Looked at afresh each time, never read from the last minute. "Unknown refuses
        // nothing" used to stand here, and it was the hole a PIN prompt came through on a
        // machine with no card: the launch-time sync started before the first look, found
        // nothing to refuse it, and asked Windows for a key that was in a drawer. The look
        // costs a reader query and a store read, and neither can prompt.
        jobs.CourtReachable = monitor.LookNow;
        jobs.CourtUnreachableReason = () =>
            monitor.UnavailableReason ?? "הכרטיס החכם אינו מחובר — התיקים אינם מסתנכרנים כרגע.";

        Card = monitor;
        monitor.Start();
    }

    /// <summary>The cached SOAP client, so the warm-up unlocks the one that will be used.</summary>
    /// <remarks>
    /// Gated on the reader: with the card monitor running, a card that is not in refuses the
    /// call here, with a sentence, rather than letting it reach Windows — which answers a
    /// request for a missing card's key with a PIN or "insert your card" prompt of its own.
    /// Every SOAP path goes through this one door, so no path can forget to ask.
    /// </remarks>
    private Func<NetHamishpatClient> _clients = () =>
        throw new InvalidOperationException("השרת טרם הופעל.");

    /// <summary>The same client without the reader check, for forgetting an unlock.</summary>
    private Func<NetHamishpatClient> _rawClients = () =>
        throw new InvalidOperationException("השרת טרם הופעל.");

    /// <summary>
    /// Why the card cannot be used right now, looked at afresh. Null when it can — and when no
    /// monitor is running (demo mode, national identity, before the window is up), because
    /// then there is no card here to be missing.
    /// </summary>
    public string? CardMissingReason() =>
        Card is { } monitor && !monitor.LookNow() ? monitor.UnavailableReason : null;

    private readonly SemaphoreSlim _portalStart = new(1, 1);

    /// <summary>
    /// The portal browser, starting it if it is not already up.
    /// </summary>
    /// <returns>Null when it could not be started; <see cref="PortalProblem"/> says why.</returns>
    public async Task<Core.Portal.IPortalBrowser?> EnsurePortalAsync()
    {
        if (Portal is { IsReady: true }) return Portal;
        if (StartPortal is null) return null;

        // One at a time. Two screens asking at once would otherwise each build a browser,
        // and each would raise its own PIN prompt.
        await _portalStart.WaitAsync().ConfigureAwait(false);
        try
        {
            if (Portal is { IsReady: true }) return Portal;

            await StartPortal().ConfigureAwait(false);
            return Portal is { IsReady: true } ? Portal : null;
        }
        finally
        {
            _portalStart.Release();
        }
    }

    /// <summary>The portal's unavailability, in words a screen can show.</summary>
    public string PortalUnavailableReason =>
        PortalProblem ?? "דפדפן הפורטל אינו זמין. ודאו שנבחרה תעודה בהגדרות.";

    public string? FixtureDirectory { get; init; }

    /// <summary>
    /// Why the fixed integration port is not listening, when it was asked for and is not.
    /// </summary>
    /// <remarks>
    /// A port already in use must never stop the application from starting: the lawyer's
    /// case files do not depend on the CRM being able to read them. So the listener is
    /// dropped and the reason kept, to be shown on the settings screen — because a feature
    /// that is switched on, silent, and not working is the failure this project keeps
    /// refusing to ship.
    /// </remarks>
    public string? LocalApiProblem { get; private set; }

    /// <summary>The fixed integration address, when one is listening.</summary>
    public string? LocalApiUrl { get; private set; }

    public async Task<HostStartup> StartAsync(string webRoot, CancellationToken ct = default)
    {
        AppPaths.EnsureCreated();

        // A recording left running across a restart goes on, and says where the restart fell —
        // a problem that shows itself at launch is the one most often reported.
        DiagnosticRecording.Write(
            "הקלטה",
            $"התוכנה עלתה · גרסה {typeof(AhabalHost).Assembly.GetName().Version} · הדגמה: {(UseFixtures ? "כן" : "לא")}");

        var settings = Settings.Load();

        // Asked for, and possible. The port is probed here rather than discovered when
        // Kestrel throws, and the start below is guarded as well — a port this machine will
        // not give us must cost the integration surface and nothing else. The application
        // opening at all has nothing to do with whether another program can read it.
        var integrationPort = settings.LocalApiEnabled ? settings.LocalApiPort : 0;

        if (integrationPort is > 0 && !IsPortFree(integrationPort))
        {
            LocalApiProblem =
                $"פורט {integrationPort} תפוס על ידי תוכנה אחרת, ולכן שיתוף הנתונים אינו מאזין. " +
                "בחרו פורט אחר בהגדרות והפעילו מחדש.";
            integrationPort = 0;
        }

        var app = BuildApplication(webRoot, integrationPort);

        try
        {
            await app.StartAsync(ct).ConfigureAwait(false);
        }
        catch (IOException ex) when (integrationPort > 0)
        {
            // The probe above said the port was free and something took it in between, or
            // the machine refuses it for a reason a probe cannot see. Either way this must
            // not be how the application fails to open: the lawyer's case files have nothing
            // to do with whether another program can read them.
            await app.DisposeAsync().ConfigureAwait(false);

            LocalApiProblem =
                $"פורט {integrationPort} לא נתפס, ולכן שיתוף הנתונים אינו מאזין ({ex.Message}). " +
                "בחרו פורט אחר בהגדרות והפעילו מחדש.";

            integrationPort = 0;
            app = BuildApplication(webRoot, integrationPort);
            await app.StartAsync(ct).ConfigureAwait(false);
        }

        _app = app;

        var addresses = app.Services.GetRequiredService<IServer>()
            .Features.Get<IServerAddressesFeature>()!
            .Addresses.ToList();

        // The random one is whichever is not the port we asked for by name.
        var address = addresses.First(a => integrationPort == 0 || new Uri(a).Port != integrationPort);
        Guard.ExpectedHost = new Uri(address).Authority;

        if (integrationPort > 0)
        {
            LocalApiUrl = addresses.First(a => new Uri(a).Port == integrationPort);
            Guard.IntegrationHost = new Uri(LocalApiUrl).Authority;
            Guard.IntegrationToken = settings.LocalApiToken;

            if (string.IsNullOrWhiteSpace(settings.LocalApiToken))
            {
                LocalApiProblem =
                    "שיתוף הנתונים מופעל אך טרם נוצר טוקן, ולכן כל בקשה נדחית. " +
                    "צרו טוקן במסך ההגדרות.";
            }

            // Only now, with the socket actually listening: a discovery file written before
            // the bind would point a consumer at a port that may never open.
            ApplyLocalApiSettings(settings);
        }
        else
        {
            // Whatever a previous run advertised is no longer true.
            LocalApiDiscovery.Remove();
        }

        return new HostStartup(address, Guard.Token, LocalApiUrl);
    }

    /// <summary>
    /// The application itself, built for a given set of addresses.
    /// </summary>
    /// <remarks>
    /// A function rather than a straight line because it may have to be built twice: Kestrel
    /// binds its ports inside <c>StartAsync</c>, and the only way to recover from a port
    /// this machine will not give us is to build again without it.
    /// </remarks>
    private WebApplication BuildApplication(string webRoot, int integrationPort)
    {
        // Production, always. Left to ASPNETCORE_ENVIRONMENT, a machine where some other tool
        // set it to Development would get the developer exception page — stack traces and
        // paths in answers to anything on loopback.
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Production" });
        builder.Logging.ClearProviders();

        builder.WebHost.ConfigureKestrel(options =>
        {
            // Port 0: the OS picks a free port. Loopback only — the socket is never
            // reachable from another machine, whatever the firewall says.
            options.Listen(IPAddress.Loopback, 0);

            // The second address, for a consumer that cannot be told a port that changes
            // every launch. Loopback only, exactly like the first, and reachable only with
            // the integration key and only for reads under /api/local/v1 — see LoopbackGuard.
            if (integrationPort > 0) options.Listen(IPAddress.Loopback, integrationPort);

            options.AddServerHeader = false;
            // A submitted document can be large; the default 30MB cap would reject it.
            options.Limits.MaxRequestBodySize = 200L * 1024 * 1024;
        });

        builder.Services.AddSingleton(Guard);
        builder.Services.AddSingleton<CaseStore>();
        builder.Services.AddSingleton<WatchStore>();
        builder.Services.AddSingleton<NotificationStore>();
        builder.Services.AddSingleton<SubmissionStore>();
        builder.Services.AddSingleton(_ => Settings.Load());

        // Settings read on each call rather than injected: the feed address and the
        // automatic-check switch are editable while the application is open, and a captured
        // copy would keep checking a host the lawyer has just told it to stop using.
        //
        // Demo mode is passed through, and the service refuses to contact anyone in it:
        // demo promises no network, and an update check is a network call.
        builder.Services.AddSingleton(_ => new Core.Updates.UpdateService(Settings.Load, UseFixtures));

        _rawClients = BuildClientFactory();
        _clients = () =>
            CardMissingReason() is { } missing
                ? throw new Core.Errors.CardUnavailableException(missing)
                : _rawClients();
        builder.Services.AddSingleton(_clients);
        builder.Services.AddSingleton(_ => this);
        builder.Services.AddSingleton(sp => new SyncJobs(
            sp.GetRequiredService<Func<NetHamishpatClient>>(),
            sp.GetRequiredService<CaseStore>(),
            // Resolved on each call rather than captured: the portal browser is attached
            // by the shell after the server is already running.
            () => Portal,
            WarmCardAsync,
            sp.GetRequiredService<WatchStore>(),
            // The public engine is started on demand and never at launch. It reaches a
            // server, and a browser that comes up whether or not anything is being watched
            // would be a network capability sitting open for no reason.
            EnsurePublicBrowserAsync)
        {
            // What a watch finds is kept as well as announced. See NotificationStore.
            Notifications = sp.GetRequiredService<NotificationStore>(),

            // From the mode this process started in, like the engine. See SyncJobs.ApiInUse.
            ApiInUse = RunningAuthMode != AuthModes.NationalId,
        });
        builder.Services.AddRouting();
        builder.Services.Configure<Microsoft.AspNetCore.Http.Features.FormOptions>(o =>
        {
            // A filing can carry a large scanned exhibit. The 128MB default multipart cap
            // would reject it before the handler ran, with an error that says nothing
            // useful to a lawyer.
            o.MultipartBodyLengthLimit = 200L * 1024 * 1024;
        });

        var app = builder.Build();

        // Outermost, so a request refused by the guard is recorded too — a 403 nobody
        // expected is exactly the kind of thing a diagnostic session is looking for. Off
        // unless AHABAL_TRACE=1; see SessionTrace.
        app.Use((context, next) => SessionTrace.InvokeAsync(context, next));

        // Before the guard, so a refusal carries them too. See SecurityHeaders.
        app.Use((context, next) => SecurityHeaders.InvokeAsync(context, next));

        // Order matters: the guard runs before routing and before any endpoint, so an
        // unauthenticated request never reaches handler code at all.
        app.Use((context, next) => Guard.InvokeAsync(context, next));

        app.UseDefaultFiles(new DefaultFilesOptions
        {
            FileProvider = new PhysicalFileProvider(webRoot),
        });
        app.UseStaticFiles(new StaticFileOptions
        {
            FileProvider = new PhysicalFileProvider(webRoot),
            OnPrepareResponse = ctx =>
            {
                // The shell is reinstalled with each release; never let a stale index.html
                // pin an old asset bundle.
                ctx.Context.Response.Headers.CacheControl = "no-cache";
            },
        });

        app.UseRouting();
        app.MapApi();

        // Read-only queries over what is already on disk. A separate, versioned surface
        // because it is meant to be built against, while the rest of the API is shaped for
        // this application's own screens and changes with them.
        app.MapLocalQueries();

        // SPA fallback, so a deep link still resolves to index.html.
        app.MapFallbackToFile("index.html", new StaticFileOptions
        {
            FileProvider = new PhysicalFileProvider(webRoot),
        });

        return app;
    }

    /// <summary>Whether nothing else on this machine holds the port.</summary>
    private static bool IsPortFree(int port)
    {
        try
        {
            using var probe = new System.Net.Sockets.TcpListener(IPAddress.Loopback, port);
            probe.Start();
            probe.Stop();
            return true;
        }
        catch (System.Net.Sockets.SocketException)
        {
            return false;
        }
    }

    /// <summary>
    /// Applies a settings change to the integration surface, now rather than at next launch.
    /// </summary>
    /// <remarks>
    /// The socket cannot be unbound while the host runs, so switching the feature off — or
    /// replacing the key — takes effect by the guard refusing the old value, not by the port
    /// closing. That is what makes revocation immediate rather than a promise about the next
    /// launch. Changing the port number is the one thing that does need a restart, and the
    /// settings screen says so.
    /// </remarks>
    public void ApplyLocalApiSettings(Settings settings)
    {
        Guard.IntegrationToken = settings.LocalApiEnabled ? settings.LocalApiToken : null;

        // Advertised only while it can actually answer. A port with no key behind it refuses
        // every request, and pointing a consumer at one is how an integration ends up being
        // debugged against a machine that was never going to reply.
        if (LocalApiUrl is not null && Guard.IntegrationToken is not null)
        {
            LocalApiDiscovery.Write(new Uri(LocalApiUrl).Port);
        }
        else
        {
            LocalApiDiscovery.Remove();
        }
    }

    /// <summary>
    /// Starts the once-per-launch sync of every tracked case, if it is switched on.
    /// </summary>
    /// <remarks>
    /// Called by the shell rather than from <see cref="StartAsync"/>, because it must not
    /// begin until the portal driver exists: the half of the work that needs נט המשפט has
    /// nowhere to run before then, and starting early would make the first case's portal
    /// collection fail for a reason that has nothing to do with נט המשפט.
    /// </remarks>
    public void StartStartupSync()
    {
        if (UseFixtures) return;

        var jobs = _app?.Services.GetService<SyncJobs>();

        // From disk only, before anything reaches נט המשפט: a case synced before the plain
        // index existed gets one now rather than at its next sync.
        if (jobs is not null) _ = Task.Run(jobs.WriteReadableCopies);

        // The Claude skill, if the lawyer installed it, follows the application: an update that
        // changed it replaces the installed copy, one that did not leaves it alone. Never
        // installs by itself, and never touches a folder of that name it did not write.
        _ = Task.Run(() =>
        {
            try
            {
                if (Core.Claude.ClaudeSkill.UpdateIfInstalled())
                    Core.Portal.PortalLog.Write($"Claude: הסקיל {Core.Claude.ClaudeSkill.Name} עודכן לגרסה שבתוכנה.");
            }
            catch (Exception ex)
            {
                Core.Portal.PortalLog.Write($"Claude: עדכון הסקיל נכשל — {ex.Message}");
            }
        });

        jobs?.StartStartupSync();
    }

    /// <summary>
    /// The job runner, once the server is up. Null before that and in a host that never started.
    /// </summary>
    /// <remarks>
    /// Exposed so the shell can hand it somewhere to raise a notification from. The runner
    /// deliberately knows nothing about windows — it runs headless in the collect and report
    /// modes — so what it does instead is call back, and this is how the callback gets
    /// attached.
    /// </remarks>
    public SyncJobs? Jobs => _app?.Services.GetService<SyncJobs>();

    /// <summary>
    /// Starts the once-per-launch check of every watched case, if any are watched.
    /// </summary>
    /// <remarks>
    /// Separate from the sync above, and unlike it this needs no card and no certificate — so
    /// it runs on an installation nobody has set up yet, which is exactly the installation
    /// somebody watching public cases might have.
    ///
    /// It is still a network call nobody asked for at this moment, so it carries the same two
    /// obligations the update check does: it shows in the status strip while it runs, and
    /// every look it takes is written to <c>public\access.log</c> whether or not anyone is
    /// watching the screen.
    /// </remarks>
    public void StartWatchPass()
    {
        if (UseFixtures) return;
        _app?.Services.GetService<SyncJobs>()?.StartWatchPass();
    }

    /// <summary>
    /// Starts the launch-time update check, if one is due.
    /// </summary>
    /// <remarks>
    /// Called by the shell once the window is up, and deliberately not from
    /// <see cref="StartAsync"/>: the check reaches a server, and a server that is slow or
    /// unreachable must never be able to delay the application appearing. It is also the
    /// moment the banner exists to report it — starting before there is a screen would mean
    /// contacting a host with nothing on show to say so.
    ///
    /// Unlike the sync, this runs whether or not a certificate has been chosen. An
    /// installation nobody has finished setting up is still an installation that should get
    /// a fix.
    /// </remarks>
    public void StartUpdateCheck()
    {
        var updates = _app?.Services.GetService<Core.Updates.UpdateService>();
        if (updates is null) return;

        // Before anything reads the snapshot: a fresh install records its own version's
        // "what changed" note as seen, so it is not told about changes since a version it
        // never had. Local, and it never reaches the release host.
        updates.SettleReleaseNotes();
        updates.StartAutoCheck();
    }

    /// <summary>
    /// Builds the client lazily: resolving the certificate touches the smart card, and
    /// doing that at startup would prompt for a PIN before the user has asked for anything.
    /// </summary>
    private Func<NetHamishpatClient> BuildClientFactory()
    {
        if (UseFixtures)
        {
            var directory = FixtureDirectory
                ?? Path.Combine(AppContext.BaseDirectory, "fixtures");
            return () => new NetHamishpatClient(
                new FixtureSoapTransport(directory),
                new ClientOptions("012345678"));
        }

        NetHamishpatClient? cached = null;
        return () =>
        {
            if (cached is not null) return cached;

            var settings = Settings.Load();

            // The one door every SOAP path goes through, so it is where the mode is enforced:
            // a path nobody remembered to branch still cannot reach for a card this
            // installation does not have.
            if (settings.UsesNationalId) throw new Core.Errors.ApiNotInModeException();

            AdoptIdFromCertificate(settings);

            if (string.IsNullOrWhiteSpace(settings.CertificateThumbprint))
            {
                throw new Core.Errors.CardUnavailableException(
                    "טרם נבחרה תעודה. פתחו את מסך ההגדרות ובחרו את תעודת הכרטיס החכם.");
            }

            // Not "no certificate chosen": that sent a lawyer whose certificate was chosen
            // looking for a choice already made, 149 times in one log.
            if (string.IsNullOrWhiteSpace(settings.UserId))
            {
                throw new Core.Errors.CardUnavailableException(
                    "מספר הזהות לא נקרא מהתעודה. הזינו אותו בהגדרות, בחלק \"כרטיס חכם\".");
            }

            var card = CertificateResolver.ResolveByThumbprint(settings.CertificateThumbprint);

            // A UserId that does not match the certificate produces failures the server
            // never explains. Catch it here, where we can say what is wrong.
            if (!CertificateResolver.IdMatches(card.IdNumber, settings.UserId))
            {
                throw new Core.Errors.CardUnavailableException(
                    "מספר הזהות בהגדרות אינו תואם למספר הזהות שבתעודה שבכרטיס.");
            }

            cached = new NetHamishpatClient(
                new SchannelSoapTransport(card),
                new ClientOptions(settings.UserId));
            return cached;
        };
    }

    /// <summary>
    /// Fills a missing ת.ז. from the chosen certificate, and saves it.
    /// </summary>
    /// <remarks>
    /// The number was taken from the certificate only at the moment it was chosen. A
    /// certificate chosen before the reader learned its layout (0.6.4 and earlier) left
    /// UserId empty for good: 0.6.5 read the number, showed it in settings, hid the field
    /// for typing it — and still skipped the first half for want of it.
    /// </remarks>
    internal static void AdoptIdFromCertificate(Settings settings, Func<string, string?>? idOf = null)
    {
        if (!string.IsNullOrWhiteSpace(settings.UserId) ||
            string.IsNullOrWhiteSpace(settings.CertificateThumbprint) ||
            settings.UsesNationalId)
        {
            return;
        }

        idOf ??= thumbprint => CertificateResolver.ResolveByThumbprint(thumbprint).IdNumber;

        string? id;
        try
        {
            id = idOf(settings.CertificateThumbprint);
        }
        catch (Exception ex) when (
            ex is Core.Errors.CardUnavailableException or System.Security.Cryptography.CryptographicException)
        {
            // Card out, certificate expired: whatever comes next says so in its own words.
            // The settings screen calls this too, and must not fail because of it.
            return;
        }

        if (!CertificateResolver.IsValidIsraeliId(id)) return;

        settings.UserId = id!.PadLeft(9, '0');
        settings.Save();

        Core.Portal.PortalLog.Write("הגדרות: מספר הזהות נקרא מהתעודה שנבחרה ונשמר בהגדרות.");
    }

    public async ValueTask DisposeAsync()
    {
        DiagnosticRecording.Write("הקלטה", "התוכנה נסגרת. ההקלטה תימשך בהפעלה הבאה, עד שתופסק.");

        // The advertisement dies with the listener it advertises. A file left behind sends
        // the next consumer at a port this machine is no longer answering on.
        if (LocalApiUrl is not null) LocalApiDiscovery.Remove();

        // Before the server, whose job runner the monitor and the watch timer start passes on.
        if (Card is not null) await Card.DisposeAsync().ConfigureAwait(false);
        if (WatchTimer is not null) await WatchTimer.DisposeAsync().ConfigureAwait(false);

        if (_app is not null) await _app.DisposeAsync().ConfigureAwait(false);
    }
}
