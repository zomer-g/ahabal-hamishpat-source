using Ahabal.Core.Portal;
using Ahabal.Core.Security;
using Ahabal.Core.Storage;

namespace Ahabal.Server;

/// <summary>What the host can do with the card's session, for whoever watches the reader.</summary>
public interface ICardSession
{
    /// <summary>Every half that needs the card holds an unlocked session.</summary>
    bool IsUnlocked { get; }

    /// <summary>A warm-up is asking the card for its code right now.</summary>
    bool IsUnlocking { get; }

    /// <summary>Raises the PIN prompts. Called only because somebody pressed a button.</summary>
    Task UnlockAsync(CancellationToken cancellationToken);

    /// <summary>Drops what the session believes about the card, so its return asks again.</summary>
    void Forget();

    /// <summary>
    /// The court's own half — ממשק בתי תוכנה — is open, whatever became of the site's.
    /// </summary>
    /// <remarks>
    /// The half the cases' decisions, proceedings and documents come through. The site adds
    /// the case's name and its hearings; a site that would not open is no reason to sync none
    /// of the rest, and that is what treating the two as one switch used to do.
    /// </remarks>
    bool CourtUnlocked => IsUnlocked;

    /// <summary>What the last unlock left closed, half by half, in words. Null before any.</summary>
    CardUnlockReport? LastUnlock => null;
}

/// <summary>Why each half of the last unlock is closed. A null problem is a half that opened, or was not wanted.</summary>
/// <param name="FixInSettings">
/// The closed half needs something only the settings screen can supply — no certificate
/// chosen, or no ID number — so pressing "try again" would change nothing.
/// </param>
public sealed record CardUnlockReport(string? CourtProblem, string? SiteProblem, bool FixInSettings = false);

/// <summary>The card, as the strip and the unlock button see it.</summary>
/// <param name="Monitoring">False in demo mode and before the shell has started watching.</param>
/// <param name="CertificateOnCard">
/// A card is in a reader and the certificate chosen in settings is available from it. The one
/// state in which asking for the code can work.
/// </param>
/// <param name="NeedsUnlock">
/// The chosen card is in, its code has not been entered, and nothing is asking for it now.
/// </param>
/// <param name="Dismissed">"לא עכשיו" was pressed. Holds until the card is taken out.</param>
/// <param name="CheckedAt">When the readers were last asked. Null until the first look.</param>
public sealed record CardState(
    bool Monitoring,
    bool CertificateConfigured,
    bool CardInReader,
    bool CertificateOnCard,
    bool Unlocked,
    bool NeedsUnlock,
    bool Dismissed,
    bool Unlocking,
    DateTimeOffset? CheckedAt,
    string? ReaderProblem,
    string? UnlockProblem)
{
    /// <summary>
    /// The first code was taken and ממשק בתי תוכנה is open — the cases sync from it — while the
    /// site's half is still closed. The strip then asks only for the second code.
    /// </summary>
    public bool CourtUnlocked { get; init; }

    /// <summary>
    /// The last unlock stopped on something only the settings screen can supply. The strip
    /// then sends the lawyer there, rather than offering a "try again" that cannot work.
    /// </summary>
    public bool UnlockFixInSettings { get; init; }

    public static CardState NotMonitoring { get; } =
        new(false, false, false, false, false, false, false, false, null, null, null);
}

/// <summary>
/// Looks at the card reader once a minute, and says what that means for the sync.
/// </summary>
/// <remarks>
/// Asked for directly: "every minute, check whether the card is connected; if it is, tell me
/// I need to enter the code twice so the cases can sync; if it is not, sync only the public
/// cases I watch".
///
/// **What this never does is open a PIN dialog.** `docs/STATUS.md` §7 says a PIN is never
/// automatic, and a dialog raised by a timer is as automatic as it gets — it would appear over
/// whatever the lawyer is typing, at a moment chosen by the clock, and a legitimate prompt
/// that appears for no visible reason is how people learn to type their code into anything
/// that asks. So the minute's look only *announces*: a row in the strip, a Windows
/// notification once per insertion. The dialogs open when the lawyer presses the button that
/// asks for them, which calls <see cref="UnlockAsync"/>.
///
/// Three things follow the card coming and going:
///
/// - **Taken out**: the session is forgotten, so its return asks for the code before the first
///   handshake rather than in the middle of one (see CardSession for why that matters), and the
///   background passes that need the card are stopped. Left running they fail every case in a
///   few milliseconds — the launch on 10.9 marked all ten "נכשל" that way — and a list of ten
///   failures is a worse picture of the practice than a paused sync.
/// - **Put back**: announced once, not once a minute.
/// - **Either way**: the watched public cases go on being checked on their own interval. They
///   need no card at all, which is the whole reason they can.
/// </remarks>
public sealed class CardMonitor : IAsyncDisposable
{
    /// <summary>How often the readers are asked.</summary>
    public static readonly TimeSpan ReaderInterval = TimeSpan.FromMinutes(1);

    private readonly Func<CardReading> _readReaders;
    private readonly Func<string?> _chosenThumbprint;
    private readonly Func<string, bool> _certificateInStore;
    private readonly ICardSession _session;
    private readonly SyncJobs _jobs;
    private readonly TimeSpan _interval;

    private readonly Lock _gate = new();
    private readonly CancellationTokenSource _stop = new();
    private Task? _loop;

    private bool _wasInReader;
    private bool _wasUsable;
    private bool _announced;
    private bool _dismissed;
    private bool _unlocking;
    private string? _unlockProblem;
    private bool _fixInSettings;
    private (bool, int, string?, bool, bool, bool, bool, bool) _lastSeen;
    private CardState _state = CardState.NotMonitoring with { Monitoring = true };

    private static string Yes(bool value) => value ? "כן" : "לא";

    /// <remarks>
    /// The watched public cases are not scheduled from here any more. They need no card, and an
    /// installation working through national identity runs no card monitor — see
    /// <see cref="WatchPassTimer"/>.
    /// </remarks>
    public CardMonitor(
        Func<CardReading> readReaders,
        Func<string?> chosenThumbprint,
        Func<string, bool> certificateInStore,
        ICardSession session,
        SyncJobs jobs,
        TimeSpan? interval = null)
    {
        _readReaders = readReaders;
        _chosenThumbprint = chosenThumbprint;
        _certificateInStore = certificateInStore;
        _session = session;
        _jobs = jobs;
        _interval = interval ?? ReaderInterval;
    }

    /// <summary>
    /// Told, once per insertion, that the chosen card is in and its code is wanted.
    /// </summary>
    /// <remarks>
    /// A callback rather than a call, for the same reason as <c>SyncJobs.OnWatchArrivals</c>:
    /// this class runs where there may be no window, and a notification is the shell's to raise.
    /// </remarks>
    public Action? OnNeedsUnlock { get; set; }

    public CardState State
    {
        get
        {
            var asking = Safe(() => _session.IsUnlocking, false);

            lock (_gate)
            {
                var busy = _unlocking || asking;

                return _state with
                {
                    Unlocking = busy,
                    NeedsUnlock = _state.CertificateOnCard && !_state.Unlocked && !busy,
                    Dismissed = _dismissed,
                    UnlockProblem = _unlockProblem,
                    UnlockFixInSettings = _fixInSettings,
                };
            }
        }
    }

    public void Start()
    {
        lock (_gate)
        {
            if (_loop is not null) return;
            _loop = Task.Run(() => RunAsync(_stop.Token));
        }
    }

    private async Task RunAsync(CancellationToken cancellationToken)
    {
        try
        {
            // A moment for the window to finish coming up. A notification about the card that
            // arrives while the application is still painting reads as coming from nowhere.
            await Task.Delay(TimeSpan.FromSeconds(3), cancellationToken).ConfigureAwait(false);

            using var timer = new PeriodicTimer(_interval);

            do
            {
                try
                {
                    Tick(DateTimeOffset.Now);
                }
                catch (Exception ex)
                {
                    // One bad look must not end the watching. The next minute asks again.
                    PortalLog.Write($"כרטיס: הבדיקה נכשלה — {ex.GetType().Name}: {ex.Message}");
                }
            }
            while (await timer.WaitForNextTickAsync(cancellationToken).ConfigureAwait(false));
        }
        catch (OperationCanceledException)
        {
        }
    }

    /// <summary>
    /// One look at the readers, and whatever follows from what it saw.
    /// </summary>
    /// <remarks>
    /// Public so the unlock endpoint can look again before it decides, rather than refusing a
    /// card that went in thirty seconds ago because the last look predates it. Only changes are
    /// written to portal.log — a line a minute would bury the ones that explain something.
    /// </remarks>
    public void Tick(DateTimeOffset now)
    {
        var reading = Safe(_readReaders, new CardReading(false, 0, "לא ניתן היה לשאול את קורא הכרטיסים."));
        var thumbprint = Safe(_chosenThumbprint, null);
        var configured = !string.IsNullOrWhiteSpace(thumbprint);
        var usable = configured && reading.CardInReader && Safe(() => _certificateInStore(thumbprint!), false);
        var unlocked = usable && Safe(() => _session.IsUnlocked, false);
        var courtUnlocked = usable && Safe(() => _session.CourtUnlocked, false);
        var asking = Safe(() => _session.IsUnlocking, false);

        var forget = false;
        Action? announce = null;

        lock (_gate)
        {
            var firstLook = _state.CheckedAt is null;

            if (firstLook || reading.CardInReader != _wasInReader)
            {
                PortalLog.Write(reading.CardInReader
                    ? "כרטיס: יש כרטיס בקורא."
                    : "כרטיס: אין כרטיס בקורא" + (reading.Problem is null ? "." : $" — {reading.Problem}") +
                      " נבדקים רק התיקים הציבוריים במעקב.");
            }

            if (configured && reading.CardInReader && !usable && (firstLook || _wasUsable || !_wasInReader))
            {
                PortalLog.Write(
                    "כרטיס: בקורא יש כרטיס, אך התעודה שנבחרה בהגדרות אינה זמינה ממנו. לא תוצג בקשה להזין קוד.");
            }

            if (_wasUsable && !usable)
            {
                forget = true;
                _announced = false;
                _dismissed = false;
                _unlockProblem = null;
            }

            _wasInReader = reading.CardInReader;
            _wasUsable = usable;

            var busy = _unlocking || asking;

            if (usable && !unlocked && !busy && !_dismissed && !_announced)
            {
                _announced = true;
                announce = OnNeedsUnlock;

                PortalLog.Write(
                    "כרטיס: התעודה שנבחרה זמינה והקוד טרם הוזן — מוצגת בקשה להזין אותו. " +
                    "חלון הקוד ייפתח רק בלחיצה.");
            }

            _state = new CardState(
                Monitoring: true,
                CertificateConfigured: configured,
                CardInReader: reading.CardInReader,
                CertificateOnCard: usable,
                Unlocked: unlocked,
                NeedsUnlock: usable && !unlocked && !busy,
                Dismissed: _dismissed,
                Unlocking: busy,
                CheckedAt: now,
                ReaderProblem: reading.Problem,
                UnlockProblem: _unlockProblem)
            {
                CourtUnlocked = courtUnlocked,
            };

            // Every change, for a diagnostic recording — not every look. This runs before every
            // call that reaches for the card, and a line per call would bury the one that matters:
            // the moment the reader, the certificate or the session stopped agreeing.
            var seen = (reading.CardInReader, reading.Readers, reading.Problem, configured, usable, unlocked, courtUnlocked, busy);
            if (firstLook || seen != _lastSeen)
            {
                _lastSeen = seen;
                DiagnosticRecording.Write(
                    "כרטיס",
                    $"קורא: {(reading.CardInReader ? "יש כרטיס" : "אין כרטיס")} · קוראים: {reading.Readers}" +
                    (reading.Problem is null ? "" : $" · {reading.Problem}") +
                    $" · תעודה נבחרה: {Yes(configured)} · התעודה זמינה מהכרטיס: {Yes(usable)}" +
                    $" · ממשק בתי תוכנה פתוח: {Yes(courtUnlocked)} · שני החלקים פתוחים: {Yes(unlocked)}" +
                    $" · מבקש קוד עכשיו: {Yes(busy)}");
            }
        }

        if (forget)
        {
            try
            {
                _session.Forget();
            }
            catch (Exception ex)
            {
                PortalLog.Write($"כרטיס: שכחת הסשן נכשלה — {ex.Message}");
            }

            var stopped = _jobs.CancelCourtWork();

            PortalLog.Write(
                "כרטיס: התעודה שנבחרה אינה זמינה עוד — הסשן נשכח, והקוד יתבקש שוב כשהכרטיס יחזור" +
                (stopped > 0 ? $"; {stopped} משימות רקע שדרשו את הכרטיס נעצרו." : "."));
        }

        if (announce is not null)
        {
            try
            {
                announce();
            }
            catch (Exception ex)
            {
                PortalLog.Write($"כרטיס: ההתראה לא הוצגה — {ex.Message}");
            }
        }
    }

    /// <summary>
    /// Looks at the reader now, rather than trusting the last minute's look, and says whether
    /// the chosen card is in.
    /// </summary>
    /// <remarks>
    /// Asked by everything that is about to reach for the card — a sync, a document, the SOAP
    /// client — before it does. The minute's look alone left two gaps, and a PIN dialog came
    /// through both with no card anywhere near the machine: before the first look nothing was
    /// refused at all ("unknown refuses nothing"), and opening or adding a case was never
    /// checked against the reader in the first place. With the card out Windows answers a
    /// request for its key with its own "insert your smart card" prompt, which is the
    /// unrequested prompt this class exists not to raise.
    ///
    /// The look itself cannot prompt — it is the same two questions <see cref="Tick"/> asks,
    /// of the smart-card service and of the certificate store, never of the card.
    /// </remarks>
    public bool LookNow()
    {
        Tick(DateTimeOffset.Now);
        return State.CertificateOnCard;
    }

    /// <summary>Why the card cannot be used right now, in words for the lawyer. Null when it can.</summary>
    public string? UnavailableReason => State switch
    {
        { CertificateOnCard: true } => null,
        { CertificateConfigured: false } => "טרם נבחרה תעודה. בחרו אותה במסך ההגדרות.",
        { CardInReader: true } =>
            "בקורא יש כרטיס, אך התעודה שנבחרה בהגדרות אינה זמינה ממנו — התיקים אינם מסתנכרנים כרגע.",
        _ => "הכרטיס החכם אינו מחובר — התיקים אינם מסתנכרנים כרגע. הם יסונכרנו אחרי שיוכנס והקוד יוזן.",
    };

    /// <summary>
    /// Asks for the code — both prompts — and, once the card is open, syncs every case.
    /// </summary>
    /// <remarks>
    /// The only path from this class to a PIN dialog, and it is reached only from a button.
    /// Returns when the prompts have been answered or abandoned; the sync it starts runs on.
    /// </remarks>
    public async Task<CardState> UnlockAsync(CancellationToken cancellationToken = default)
    {
        bool already;

        lock (_gate)
        {
            already = _unlocking;

            if (!already)
            {
                _unlocking = true;
                _unlockProblem = null;
            }
        }

        if (already) return State;

        PortalLog.Write("כרטיס: התבקשה פתיחת הכרטיס — מבקש את הקוד, פעמיים.");

        string? problem = null;
        var fixInSettings = false;

        try
        {
            await _session.UnlockAsync(cancellationToken).ConfigureAwait(false);

            var report = Safe(() => _session.LastUnlock, null);

            if (Safe(() => _session.IsUnlocked, false))
            {
                var pass = _jobs.StartStartupSync(force: true);

                PortalLog.Write(pass is null
                    ? "כרטיס: נפתח, אך לא התחיל סנכרון — אין תיקים שהעדכון האוטומטי שלהם מופעל."
                    : $"כרטיס: נפתח — מתחיל סנכרון של {pass.Total} תיקים.");
            }
            else if (Safe(() => _session.CourtUnlocked, false))
            {
                // The court's half opened and the site's did not. This used to sync nothing at
                // all, and say only that the card had not opened — while the lawyer had typed the
                // code into the one dialog that appeared and watched the same strip come back.
                // The decisions, proceedings and documents come from the half that is open, so
                // they are synced now; the strip says which half is still closed, and why, and its
                // button asks only for that one.
                var pass = _jobs.StartStartupSync(force: true);

                problem =
                    "הקוד הראשון התקבל, והתיקים מסתנכרנים מממשק בתי תוכנה. אתר נט המשפט לא נפתח" +
                    (report?.SiteProblem is { } site ? $": {site}" : ".") +
                    " שם התיק והדיונים יתעדכנו אחרי שייפתח — אפשר לנסות שוב.";

                PortalLog.Write(pass is null
                    ? "כרטיס: ממשק בתי תוכנה נפתח, אתר נט המשפט לא — ואין תיקים שהעדכון האוטומטי שלהם מופעל."
                    : $"כרטיס: ממשק בתי תוכנה נפתח, אתר נט המשפט לא — מתחיל סנכרון של {pass.Total} תיקים מהממשק.");
            }
            else
            {
                // What actually stopped it, when the session knows. The one sentence that used to
                // stand here guessed at a dialog closed without typing — and was shown, unchanged,
                // to a lawyer who had typed the code and whose card had refused for a reason
                // written only in a log they never open.
                fixInSettings = report?.FixInSettings == true;
                problem = report?.CourtProblem is { } court
                    ? fixInSettings
                        ? $"ממשק בתי תוכנה לא נפתח: {court}"
                        : $"ממשק בתי תוכנה לא נפתח: {court} אפשר לנסות שוב."
                    : "הכרטיס לא נפתח — ייתכן שחלון הקוד נסגר בלי להזין, או שבקורא כרטיס אחר. אפשר לנסות שוב.";
            }
        }
        catch (OperationCanceledException)
        {
            problem = "הבקשה בוטלה לפני שהכרטיס נפתח.";
        }
        catch (Exception ex)
        {
            problem = $"הכרטיס לא נפתח: {ex.Message}";
        }
        finally
        {
            lock (_gate)
            {
                _unlocking = false;
                _unlockProblem = problem;
                _fixInSettings = fixInSettings;
            }
        }

        if (problem is not null) PortalLog.Write($"כרטיס: {problem}");

        Tick(DateTimeOffset.Now);
        return State;
    }

    /// <summary>"לא עכשיו". Holds until the card is taken out and put back.</summary>
    public CardState Dismiss()
    {
        lock (_gate) _dismissed = true;

        PortalLog.Write("כרטיס: \"לא עכשיו\" — הבקשה להזין קוד תחזור אחרי שהכרטיס יוצא ויוכנס שוב.");
        return State;
    }

    public async ValueTask DisposeAsync()
    {
        await _stop.CancelAsync().ConfigureAwait(false);

        if (_loop is not null)
        {
            try
            {
                await _loop.ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
            }
        }

        _stop.Dispose();
    }

    private static T Safe<T>(Func<T> read, T fallback)
    {
        try
        {
            return read();
        }
        catch (Exception)
        {
            return fallback;
        }
    }
}
