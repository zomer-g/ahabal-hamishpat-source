using System.Collections.Concurrent;

using Ahabal.Core;
using Ahabal.Core.Errors;
using Ahabal.Core.Models;
using Ahabal.Core.Portal;
using Ahabal.Core.Public;
using Ahabal.Core.Storage;
using Ahabal.Core.Timeline;

namespace Ahabal.Server;

public sealed class SyncJob
{
    public required string Id { get; init; }
    public required string CaseStorageKey { get; init; }

    public string Stage { get; set; } = "ממתין";
    public int Completed { get; set; }
    public int Total { get; set; }
    public string? CurrentItem { get; set; }

    /// <summary>
    /// What the portal half is doing, reported separately.
    ///
    /// The two halves run at the same time, and one progress line written by both would
    /// flicker between them and mean nothing — a document count replaced by a screen name
    /// and back again, several times a second.
    /// </summary>
    public string? PortalStage { get; set; }

    /// <summary>
    /// The protocols, decisions and judgment were already read from נט המשפט in this sync,
    /// while the case was open for its pleas and motions — so the second opening that reads
    /// them for a case the API refused is not needed. Internal state, not reported.
    /// </summary>
    [System.Text.Json.Serialization.JsonIgnore]
    internal bool PortalOnlyFoldersRead { get; set; }

    /// <summary>
    /// Set when this job is fetching one document rather than syncing a case, and holds
    /// that document's portal key. Lets a second request for the same document join the
    /// fetch already running instead of queueing an identical one behind it.
    /// </summary>
    public string? DocumentKey { get; init; }

    /// <summary>
    /// Which kind of job this is: <c>case</c>, <c>document</c>, <c>allCases</c>,
    /// <c>sweep</c>, <c>watch</c> or <c>watchAll</c>.
    /// </summary>
    /// <remarks>
    /// Written down rather than inferred, because the two background jobs used to be told
    /// apart only by the Hebrew in <see cref="Stage"/> — and <see cref="Stage"/> is a
    /// sentence for a human that moves as the job progresses. The one strip has to name
    /// what is running, and "the pass over every case" and "the document sweep behind it"
    /// are different sentences with different counters.
    /// </remarks>
    public string Kind { get; init; } = "case";

    /// <summary>
    /// True for background work, which belongs to no one case and which nobody is waiting
    /// on. The strip reports it differently for that reason: a sweep that announced itself
    /// the way a sync does would look like work the user has to wait for.
    /// </summary>
    public bool IsSweep => Kind is "allCases" or "sweep" or "watchAll";

    /// <summary>
    /// <c>running</c>, <c>done</c>, <c>cancelled</c>, <c>failed</c> — or <c>paused</c>: never
    /// started, because נט המשפט cannot be reached right now the way this installation reaches
    /// it (the card is not in the reader). Not a failure of the case, and never recorded
    /// against it; <see cref="Error"/> carries the reason to show.
    /// </summary>
    public string Status { get; set; } = "running";
    public string? Error { get; set; }

    /// <summary>
    /// The case a background job is working on this moment, for the jobs that belong to none.
    /// </summary>
    /// <remarks>
    /// The document sweep walks every case, so its <see cref="CaseStorageKey"/> is empty — and
    /// the case list could therefore never say which case's documents were coming down. A case
    /// whose lists had landed read "עודכן" while its files were still on their way, which is
    /// how a lawyer opened a case marked updated and found nothing in it.
    /// </remarks>
    public string? CaseInProgress { get; set; }

    /// <summary>
    /// Something the user should know about a job that nonetheless succeeded.
    ///
    /// Separate from <see cref="Error"/> because the two mean opposite things to whoever
    /// reads them: an error is work that did not happen, a note is work that happened
    /// differently. A case נט המשפט refuses through the API but serves through the portal
    /// is the case in point — reporting it as a failure paints a working case red.
    /// </summary>
    public string? Note { get; set; }
    public DateTimeOffset StartedAt { get; init; } = DateTimeOffset.Now;
    public DateTimeOffset? FinishedAt { get; set; }

    public int Percent => Total == 0 ? 0 : (int)(100.0 * Completed / Total);
}

/// <summary>
/// What is running right now, in the words the strip shows.
/// </summary>
/// <param name="Kind">case · document · allCases · sweep.</param>
/// <param name="CaseDisplay">
/// The case this is about, when it is about one, as a lawyer writes it.
///
/// The two background jobs walk every case and belong to none, so what they name here is
/// whichever one they have reached — which is why the strip has to say that they are
/// background work. A line that read "תיק X" with no such framing would be taken as a
/// statement about the case on screen, and the case on screen is very likely a different
/// one.
/// </param>
public sealed record RunningSync(
    string JobId,
    string Kind,
    string? CaseStorageKey,
    string? CaseDisplay,
    string Stage,
    string? PortalStage,
    string? CurrentItem,
    int Completed,
    int Total);

/// <summary>The pass over every tracked case, while one is running: which case, of how many.</summary>
public sealed record PassProgress(int Completed, int Total, string? CurrentItem);

/// <summary>
/// The tracked list counted by how current it is.
/// </summary>
/// <remarks>
/// Three buckets and not two, because "nobody has asked yet" and "somebody asked and נט
/// המשפט would not say" are different facts about a case, and only one of them is worth
/// retrying. Collapsing them is how a refused case hides inside a count of stale ones.
///
/// A fourth bucket, <see cref="Off"/>, for the cases the lawyer — or the newest-20 limit —
/// switched automatic updating off for. They are counted apart and never in the other three:
/// a scan that added 188 cases and left 180 of them off used to read "188 תיקים טרם סונכרנו ·
/// סנכרנו הכול", which promised a sync of all of them that no button here would ever start.
/// The four add up to <see cref="Total"/>.
/// </remarks>
/// <param name="Incomplete">
/// Of <see cref="Synced"/>, the cases whose lists are in but some of whose documents are not yet
/// on this machine. A subset, not a fifth bucket: the four above still add up to the total.
/// "כל התיקים מעודכנים" over a list half of whose files are still on their way is the claim the
/// lawyer reported as false, and this is what lets the strip stop making it.
/// </param>
public sealed record CaseTotals(int Total, int Synced, int NeverSynced, int Failed, int Off, int Incomplete = 0);

/// <summary>
/// How much of a case is on this machine: the documents its stored lists name, and how many of
/// them have been downloaded.
/// </summary>
/// <remarks>
/// "עודכן" used to mean only that the lists had landed. The documents behind them come down
/// afterwards, one at a time, at about seventy seconds each — so a case added a minute ago read
/// "עודכן" while every file in it was still on נט המשפט. The lists and the files are two facts,
/// and the screens now say both.
///
/// Counted from disk only: the stored lists and the archive's own record of what it holds.
/// Nothing here reaches נט המשפט.
/// </remarks>
/// <param name="Known">Documents the stored lists name, from both sources.</param>
/// <param name="Local">Of those, how many are on this machine.</param>
/// <param name="Failed">Of the rest, how many were tried and could not be downloaded.</param>
/// <param name="PortalCollected">
/// Whether נט המשפט's own screens — hearings, pleas, motions — have been read for this case.
/// Null where they are not collected at all (switched off in settings).
/// </param>
public sealed record DocumentCoverage(int Known, int Local, int Failed, bool? PortalCollected)
{
    /// <summary>Documents named by the lists and not on this machine, failed ones included.</summary>
    public int Missing => Math.Max(Known - Local, 0);

    public bool Complete => Missing == 0 && PortalCollected != false;
}

/// <summary>
/// Everything the one status strip needs, in one answer.
/// </summary>
public sealed record SyncStatus(
    RunningSync? Running,
    PassProgress? Pass,
    IReadOnlyList<string> RunningCases,
    CaseTotals Cases,
    DateTimeOffset? LastFinishedAt,
    string? LastOutcome,
    string? LastProblem,
    IReadOnlyList<string>? DownloadingCases = null);

/// <summary>
/// Runs case syncs in the background and reports progress.
///
/// A sync is not a request-response affair: each document takes about 70 seconds, so a
/// case with twenty of them runs for twenty minutes. It has to survive the user
/// navigating away, report progress the whole time, and be cancellable — none of which a
/// blocking HTTP call can do.
///
/// One sync at a time, globally. Every call goes through a single smart card, and running
/// two syncs concurrently would only make them queue behind each other while doubling the
/// chances of a duplicate PIN prompt.
/// </summary>
/// <summary>What a finished watch check found, for whoever wants to say so out loud.</summary>
public sealed record WatchAlert(
    string StorageKey, string CaseNumber, string? CaseName, int Added);

/// <summary>A published decision somebody asked for, fetched later by a watch pass on its own.</summary>
public sealed record WatchDocumentAlert(
    string StorageKey, string CaseNumber, string? CaseName, string DecisionId, string Title);

public sealed class SyncJobs(
    Func<NetHamishpatClient> clientFactory,
    CaseStore cases,
    Func<IPortalBrowser?> portalFactory,
    Func<Action<string>?, CancellationToken, Task> warmCard,
    WatchStore watched,
    Func<Task<IPortalBrowser?>> publicFactory)
{
    /// <summary>
    /// How long to leave the portal alone between collections.
    ///
    /// Not politeness — a measurement. Eight automated runs inside ninety minutes ended
    /// with nine consecutive navigations refused at the connection, while the same code
    /// had returned real data an hour earlier. The F5 in front of the portal rate-limits,
    /// and a sync that ran the collection on every case open would trip it and then look
    /// to the user like a portal that had stopped working.
    /// </summary>
    private static readonly TimeSpan PortalInterval = TimeSpan.FromMinutes(30);

    /// <summary>
    /// Whether the portal has been collected since this process started.
    ///
    /// What it returns is account-wide — every case the lawyer has, every hearing across
    /// all of them — so running it after each case sync repeats identical work per case
    /// and costs a PIN entry every time. Once per run is the correct frequency; the
    /// on-disk interval below then covers restarts.
    /// </summary>
    private bool _portalCollectedThisSession;

    /// <summary>
    /// When "התיקים שלי" was last collected and saved, by any case's sync.
    /// </summary>
    /// <remarks>
    /// What a pass over every case asks to know whether its first case already read the lists.
    /// Each case of the pass is forced, and force used to mean the account-wide lists too — so
    /// a pass over 14 cases read the same case list and hearings report 14 times, about four
    /// seconds a case (165 times between 20.11 and 15.12), and longer once the list is read
    /// whole rather than as the 17 rows in view.
    /// </remarks>
    private DateTimeOffset _listsCollectedAt = DateTimeOffset.MinValue;

    private readonly ConcurrentDictionary<string, SyncJob> _jobs = new();
    private readonly ConcurrentDictionary<string, CancellationTokenSource> _cancellations = new();
    private readonly SemaphoreSlim _oneAtATime = new(1, 1);

    /// <summary>
    /// How many jobs the user is actually waiting on.
    ///
    /// The background sweep watches this and stands aside while it is non-zero. Holding the
    /// card lock for the length of a sweep would make opening a case queue behind twenty
    /// document fetches — the screen would sit there saying "syncing" for half an hour, and
    /// the feature meant to make the archive fuller would have made the application feel
    /// broken. So the sweep takes the lock one document at a time and yields between them.
    /// </summary>
    private int _interactiveWaiting;

    /// <summary>The document sweep, while one is running. At most one exists at a time.</summary>
    private SyncJob? _sweep;

    /// <summary>
    /// The pass over every tracked case, while one is running.
    /// </summary>
    /// <remarks>
    /// A field of its own, and the reason is a bug that cost a first run entirely. Both this
    /// and the document sweep used to be held in <see cref="_sweep"/> and guarded by the same
    /// "one at a time" check — so whichever started first owned the slot, and the other
    /// silently became a no-op that returned the *running* job as if it were its own.
    ///
    /// The wizard makes exactly that collision: finishing the identity scan adds cases, which
    /// starts the document sweep, and the next screen asks for a sync of every case. The
    /// sync saw a sweep running, returned it, and answered `started: true`. No case was ever
    /// synced. The sweep then spent forty minutes fetching documents for cases whose lists
    /// had never been collected and finished "0 מסמכים נוספו", while every card read
    /// "טרם עודכן" — accurately, and with nothing anywhere to say why.
    ///
    /// They are not interchangeable: one collects the lists, the other fills in the files
    /// behind them. Two jobs, two slots.
    /// </remarks>
    private SyncJob? _allCases;

    public SyncJob? Get(string jobId) => _jobs.GetValueOrDefault(jobId);

    /// <summary>
    /// The case sync running for this case, if any.
    ///
    /// Document fetches are excluded deliberately: they carry the same case key, and
    /// treating one as the case's sync would have the case screen join a job that is
    /// fetching a single plea and then report the case as synced when it finished.
    /// </summary>
    public SyncJob? ActiveFor(string caseStorageKey) =>
        _jobs.Values.FirstOrDefault(j =>
            j.CaseStorageKey == caseStorageKey && j.DocumentKey is null && j.Status == "running");

    public IReadOnlyList<SyncJob> All => [.. _jobs.Values.OrderByDescending(j => j.StartedAt)];

    /// <summary>
    /// How informative a running job is about what is happening right now, lowest first.
    /// </summary>
    /// <remarks>
    /// A case sync outranks the pass that started it: during a pass both are running, and
    /// "רשימות 2 מתוך 3" says what the machine is doing this second while "4 מתוך 10 תיקים"
    /// says how far along the pass is. The strip shows the first and borrows the second
    /// from <see cref="SyncStatus.Pass"/>, so neither is lost.
    /// </remarks>
    private static int Rank(string kind) => kind switch
    {
        "case" => 0,
        "document" => 1,
        "watchDocument" => 2,
        "watch" => 3,
        "allCases" => 4,
        "sweep" => 5,
        _ => 6,
    };

    /// <summary>
    /// What is running, what is not yet current, and when the last sync finished — in one
    /// answer.
    /// </summary>
    /// <remarks>
    /// One endpoint rather than three, and that is the whole point of it. The strip, the
    /// case list and each case card used to read <c>/api/jobs</c>, <c>/api/jobs/sweep</c>
    /// and the case snapshot on three different timers, so at any moment two of them could
    /// be a poll apart. What that looked like in practice: the strip said "מעודכן מהשרת ·
    /// הסנכרון הסתיים בשעה 17:26" while every card beneath it — including the case the
    /// strip had just named — said "טרם עודכן". Two halves of one screen contradicting
    /// each other, and the reader acts on the one that tells them not to bother opening
    /// the case.
    ///
    /// Read from memory and from the tracked list; it never touches נט המשפט and never
    /// starts anything, so polling it costs nothing.
    /// </remarks>
    public SyncStatus Snapshot()
    {
        var running = _jobs.Values.Where(j => j.Status == "running").ToList();

        var primary = running
            .OrderBy(j => Rank(j.Kind))
            .ThenByDescending(j => j.StartedAt)
            .FirstOrDefault();

        var pass = running.FirstOrDefault(j => j.Kind == "allCases");

        // The last *sync* to end, not the last job. A document fetch or a sweep finishing
        // is not the answer to "when was everything last brought up to date", and dating
        // the line from one would move the timestamp without anything having been synced.
        //
        // A paused job is not one either: it never started, and "הסנכרון האחרון הסתיים" dated
        // from a refusal to reach for a card that is not there would be a sync that never ran.
        var last = _jobs.Values
            .Where(j => j.FinishedAt is not null && j.Status != "paused" && j.Kind is "case" or "allCases")
            .OrderByDescending(j => j.FinishedAt)
            .FirstOrDefault();

        var tracked = cases.All;
        var coverage = Coverage(tracked);

        return new SyncStatus(
            Running: primary is null ? null : new RunningSync(
                primary.Id,
                primary.Kind,
                primary.CaseStorageKey.Length > 0 ? primary.CaseStorageKey : null,
                DisplayOf(primary),
                primary.Stage,
                primary.PortalStage,
                primary.CurrentItem,
                primary.Completed,
                primary.Total),
            Pass: pass is null ? null : new PassProgress(pass.Completed, pass.Total, pass.CurrentItem),
            RunningCases:
            [
                .. running
                    .Where(j => j.CaseStorageKey.Length > 0)
                    .Select(j => j.CaseStorageKey)
                    .Distinct(),
            ],
            // A problem outranks a date, exactly as it does on the card. A case that synced
            // last week and was refused this morning is not one of the current ones.
            Cases: new CaseTotals(
                tracked.Count,
                tracked.Count(c => c.SyncEnabled && c.LastSyncProblem is null && c.LastSyncedAt is not null),
                tracked.Count(c => c.SyncEnabled && c.LastSyncProblem is null && c.LastSyncedAt is null),
                tracked.Count(c => c.SyncEnabled && c.LastSyncProblem is not null),
                tracked.Count(c => !c.SyncEnabled),
                tracked.Count(c =>
                    c.SyncEnabled && c.LastSyncProblem is null && c.LastSyncedAt is not null &&
                    coverage.TryGetValue(c.StorageKey, out var cover) && !cover.Complete)),
            LastFinishedAt: last?.FinishedAt,
            LastOutcome: last?.Status,
            LastProblem: last?.Error,
            DownloadingCases:
            [
                .. running
                    .Select(j => j.CaseInProgress)
                    .OfType<string>()
                    .Distinct(),
            ]);
    }

    // ---- how much of each case is on this machine ------------------------------------------

    /// <remarks>A null coverage is a case that could not be counted at that stamp — remembered, so
    /// a broken file is reported once rather than on every poll.</remarks>
    private readonly ConcurrentDictionary<string, (CoverageStamp Stamp, DocumentCoverage? Coverage)> _coverage = new();

    /// <summary>When everything a case's coverage is counted from was last written.</summary>
    private readonly record struct CoverageStamp(
        DateTime Manifest, DateTime Lists, DateTime Portal, bool PortalWanted, bool ApiInUse);

    /// <summary>
    /// How much of each case is on this machine, by storage key. Disk only.
    /// </summary>
    /// <remarks>
    /// Polled by the status strip every few seconds, so a case is recounted only when one of the
    /// files it is counted from has been written since — a stat per file, not a decryption.
    /// The account-wide portal store is read at most once per call, and only when some case
    /// needs it.
    /// </remarks>
    public IReadOnlyDictionary<string, DocumentCoverage> Coverage(IEnumerable<TrackedCase> tracked)
    {
        var result = new Dictionary<string, DocumentCoverage>();
        var portalWanted = PortalWanted;
        var portalAt = PortalStore.WrittenAt();
        PortalSnapshot? portal = null;

        foreach (var c in tracked)
        {
            CoverageStamp stamp;

            try
            {
                var (manifestAt, listsAt) = CaseArchive.WrittenAt(c.StorageKey);
                stamp = new CoverageStamp(manifestAt, listsAt, portalAt, portalWanted, ApiInUse);
            }
            catch (Exception)
            {
                // A key that is not a path cannot be counted, and is said as its lists say it.
                continue;
            }

            if (_coverage.TryGetValue(c.StorageKey, out var cached) && cached.Stamp == stamp)
            {
                if (cached.Coverage is { } known) result[c.StorageKey] = known;
                continue;
            }

            DocumentCoverage? counted = null;

            try
            {
                portal ??= PortalStore.Load();
                counted = CountCoverage(c, portal, portalWanted);
                result[c.StorageKey] = counted;
            }
            catch (Exception ex)
            {
                // Left out rather than guessed, and never allowed to take the status strip down
                // with it. A case with no coverage says only what its lists say, which is what
                // every case said before this existed — never "complete".
                PortalLog.Write($"כיסוי מסמכים: תיק {c.Display} — לא נקרא: {ex.GetType().Name}: {ex.Message}");
            }

            _coverage[c.StorageKey] = (stamp, counted);
        }

        return result;
    }

    private DocumentCoverage CountCoverage(TrackedCase tracked, PortalSnapshot portal, bool portalWanted)
    {
        var manifest = CaseArchive.Load(tracked.StorageKey, tracked.Display);

        var known = 0;
        var local = 0;
        var failed = 0;

        // ---- ממשק בתי תוכנה: the documents its three lists name -----------------------------
        if (ApiInUse && CaseArchive.LoadSnapshot(tracked.StorageKey) is { } lists)
        {
            var named = lists.Decisions.Select(d => d.DocumentId)
                .Concat(lists.Processes.Select(p => p.DocumentId))
                .Concat(lists.Protocols.Select(p => p.DocumentId))
                .OfType<long>()
                .ToHashSet();

            var held = manifest.Documents
                .Where(d => d.LastError is null && named.Contains(d.DocumentId))
                .Select(d => d.DocumentId)
                .ToHashSet();

            known += named.Count;
            local += held.Count;
            failed += manifest.Documents
                .Where(d => d.LastError is not null && named.Contains(d.DocumentId) && !held.Contains(d.DocumentId))
                .Select(d => d.DocumentId)
                .Distinct()
                .Count();
        }

        // ---- נט המשפט: the documents its folder screens list -----------------------------------
        bool? portalCollected = null;

        if (portalWanted)
        {
            portalCollected = false;

            if (portal.CaseDetails.TryGetValue(PortalCaseCollector.CoreNumber(tracked.Display), out var detail))
            {
                // Read, or read before and kept: a detail whose last read failed still counts
                // if an earlier one brought something back.
                portalCollected = detail.Problem is null
                    || detail.Pleas is not null || detail.Motions is not null || detail.Sittings.Count > 0;

                var keys = new HashSet<string>(StringComparer.Ordinal);

                foreach (var (folder, table) in PortalFolders(detail))
                {
                    foreach (var request in DocumentRequests(tracked, table, folder, portal)) keys.Add(request.Key);
                }

                var heldKeys = manifest.PortalDocuments
                    .Where(d => d.LastError is null && keys.Contains(d.Key))
                    .Select(d => d.Key)
                    .ToHashSet(StringComparer.Ordinal);

                known += keys.Count;
                local += heldKeys.Count;
                failed += manifest.PortalDocuments
                    .Where(d => d.LastError is not null && keys.Contains(d.Key) && !heldKeys.Contains(d.Key))
                    .Select(d => d.Key)
                    .Distinct(StringComparer.Ordinal)
                    .Count();
            }
        }

        return new DocumentCoverage(known, local, failed, portalCollected);
    }

    /// <summary>The case number a job is about, as a lawyer writes it.</summary>
    private string? DisplayOf(SyncJob job) =>
        job.CaseStorageKey.Length == 0
            ? job.CurrentItem
            // A watched case is not a tracked one. Looking only in the tracked list left a public
            // decision being fetched with no case beside it, under a strip that read "מסנכרן"
            // and nothing else — the report was "לא ברור מה הוא מסנכרן".
            : cases.Find(job.CaseStorageKey)?.Display ?? watched.Find(job.CaseStorageKey)?.Display;

    public SyncJob Start(string caseStorageKey, bool force = false)
    {
        // Every caller of this is somebody asking for this case — opening it, pressing update,
        // adding it — so its documents go to the front of the sweep's queue too. The priority
        // button alone used to do that, and the queue lives in memory: on 21.10 the application
        // was restarted, the case was opened again, and the new sweep went back to the store's
        // order and spent its time on another case's twenty decisions.
        QueuePriority(caseStorageKey);

        // Asking twice for the same case should join the running sync, not start a second.
        var existing = ActiveFor(caseStorageKey);
        if (existing is not null) return existing;

        // Before the card is reached for, not after. Opening a case starts this, and so does
        // adding one — and with the card out the sync's first step asked Windows for the card's
        // key, which Windows answers with a PIN or "insert your card" prompt. It came up every
        // time a case was opened on a machine whose card was not plugged in. Now the case is
        // left as it is on disk and the job says why; the card's return syncs it.
        if (PausedIfUnreachable(caseStorageKey, "case") is { } paused) return paused;

        var job = new SyncJob { Id = Guid.NewGuid().ToString("N")[..12], CaseStorageKey = caseStorageKey };
        _jobs[job.Id] = job;

        var cancellation = new CancellationTokenSource();
        _cancellations[job.Id] = cancellation;

        Interlocked.Increment(ref _interactiveWaiting);
        _ = Task.Run(() => RunAsync(job, force, cancellation.Token));
        return job;
    }

    /// <summary>
    /// A job that never ran, because the card it needs is not in the reader — or null, and the
    /// caller goes ahead.
    /// </summary>
    /// <remarks>
    /// Card installations only. A national-identity one has no card to be missing, and its own
    /// gate — the session — already pauses a sync that meets an expired sign-in, in its own words.
    ///
    /// Registered like any job, so the screen that asked can read it back and say why; finished
    /// the moment it is made, and recorded against nothing. An absent card says nothing about
    /// the case, and marking the case "נכשל" for it would paint a practice red because a card is
    /// in a drawer.
    /// </remarks>
    private SyncJob? PausedIfUnreachable(string caseStorageKey, string kind, string? documentKey = null)
    {
        if (!ApiInUse || CourtReachable?.Invoke() != false) return null;

        var now = DateTimeOffset.Now;
        var job = new SyncJob
        {
            Id = Guid.NewGuid().ToString("N")[..12],
            CaseStorageKey = caseStorageKey,
            Kind = kind,
            DocumentKey = documentKey,
            Status = "paused",
            Stage = "לא מסתנכרן כרגע",
            Error = UnreachableReason,
            StartedAt = now,
            FinishedAt = now,
        };

        _jobs[job.Id] = job;

        PortalLog.Write(
            $"{(kind == "document" ? "מסמך" : "סנכרון")}: תיק {cases.Find(caseStorageKey)?.Display ?? caseStorageKey} " +
            $"לא התחיל — {UnreachableReason} לא התבקש קוד.");

        return job;
    }

    /// <summary>
    /// The נט המשפט identity a tracked case belongs to, falling back to the pinned one.
    ///
    /// A case added from a portal list carries the identity it was listed under; one typed
    /// in by hand carries none, and is looked for as whoever is pinned — which is what
    /// happened for every case before identities were understood.
    /// </summary>
    private string? IdentityFor(string caseStorageKey) =>
        cases.Find(caseStorageKey)?.PortalIdentity ?? Settings.Load().PortalIdentity;

    /// <summary>A document fetch already running for this exact document, if there is one.</summary>
    public SyncJob? ActiveForDocument(string caseStorageKey, string key) =>
        _jobs.Values.FirstOrDefault(j =>
            j.CaseStorageKey == caseStorageKey && j.DocumentKey == key && j.Status == "running");

    /// <summary>
    /// Fetches one document from the portal, in the background.
    /// </summary>
    /// <remarks>
    /// A job rather than a request, for the same reason a sync is one: the route runs the
    /// whole navigation — home, the case list, the case, the folder screen, the row — and
    /// then pulls the pages four at a time. It also has to queue behind a sync, because
    /// there is one browser and one card.
    /// </remarks>
    public SyncJob StartDocumentFetch(
        string caseStorageKey, string caseDisplay, string caseNumber,
        PortalCaseCollector.Folder folder, PortalPostback open, string key, string? title)
    {
        // Asking twice for the same document joins the running fetch. Two of them would
        // queue behind each other and fetch the same pages twice.
        var existing = ActiveForDocument(caseStorageKey, key);
        if (existing is not null) return existing;

        // A document from נט המשפט goes through the card like a sync does.
        if (PausedIfUnreachable(caseStorageKey, "document", key) is { } paused) return paused;

        var job = new SyncJob
        {
            Id = Guid.NewGuid().ToString("N")[..12],
            CaseStorageKey = caseStorageKey,
            Kind = "document",
            DocumentKey = key,
            Stage = "ממתין",
        };

        _jobs[job.Id] = job;

        var cancellation = new CancellationTokenSource();
        _cancellations[job.Id] = cancellation;

        Interlocked.Increment(ref _interactiveWaiting);

        _ = Task.Run(() => RunDocumentFetchAsync(
            job, caseDisplay, caseNumber, folder, open, key, title, cancellation.Token));

        return job;
    }

    private async Task RunDocumentFetchAsync(
        SyncJob job, string caseDisplay, string caseNumber,
        PortalCaseCollector.Folder folder, PortalPostback open, string key, string? title,
        CancellationToken cancellationToken)
    {
        var source = SourceLabel(folder);

        // Queued behind a sync rather than run alongside it. One browser, one card.
        job.Stage = "ממתין לתורו";
        if (!await TakeTheCardAsync(job, cancellationToken).ConfigureAwait(false)) return;

        try
        {
            var portal = portalFactory();

            if (portal is null || !portal.IsReady)
            {
                throw new PortalUnavailableException(
                    "הדפדפן הפנימי אינו מוכן. בדקו שנבחרה תעודה במסך ההגדרות.");
            }

            if (!PortalWanted)
            {
                throw new PortalUnavailableException(
                    "איסוף מנט המשפט מכובה בהגדרות, ולכן לא ניתן להוריד מסמכים ממנו.");
            }

            job.Stage = "פותח את המסמך בנט המשפט";
            job.Total = 0;

            var progress = new Progress<(int Done, int Total)>(p =>
            {
                job.Stage = "מוריד עמודים";
                job.Completed = p.Done;
                job.Total = p.Total;
                job.CurrentItem = title;
            });

            var result = await new PortalCaseCollector(portal)
                { Identity = IdentityFor(job.CaseStorageKey) }
                .FetchDocumentAsync(caseNumber, folder, open, progress, cancellationToken)
                .ConfigureAwait(false);

            if (result.Problem is not null)
            {
                // Recorded against the document, so the screen can say why rather than
                // offering the same button again with nothing to explain the last attempt.
                CaseArchive.RecordPortalDocumentFailure(
                    job.CaseStorageKey, caseDisplay, key, title, source, result.Problem);

                throw new PortalUnavailableException(result.Problem);
            }

            job.Stage = "מרכיב את המסמך";

            var path = CaseArchive.SavePortalDocument(
                job.CaseStorageKey, caseDisplay, key, title, source,
                result.DocumentNumber, result.Pages);

            PortalLog.Write(
                $"מסמך {key}: נשמר ב-{path} ({result.Pages.Count} עמודים).");

            if (cases.Find(job.CaseStorageKey) is { } owner) WriteReadableCopy(owner);

            job.Status = "done";
            job.Stage = "הושלם";
            job.Completed = result.Pages.Count;
            job.Total = result.Pages.Count;
        }
        catch (OperationCanceledException)
        {
            job.Status = "cancelled";
            job.Stage = "בוטל";
        }
        catch (Exception ex)
        {
            CaseArchive.RecordPortalDocumentFailure(
                job.CaseStorageKey, caseDisplay, key, title, source, ex.Message);

            job.Status = "failed";
            job.Stage = "נכשל";
            job.Error = ex.Message;
            PortalLog.Write($"מסמך {key}: נכשל — {ex.Message}");
        }
        finally
        {
            job.FinishedAt = DateTimeOffset.Now;
            _cancellations.TryRemove(job.Id, out _);
            _oneAtATime.Release();
            Interlocked.Decrement(ref _interactiveWaiting);
        }
    }

    /// <summary>
    /// Waits for the card lock on behalf of an interactive job, and ends the job cleanly if it
    /// is cancelled while still waiting.
    /// </summary>
    /// <remarks>
    /// The wait used to sit before the job's own try, so a job cancelled in the queue left by
    /// the exception and skipped its finally: the job stayed "running" for ever, and the count
    /// of interactive work never came down — which the sweep and the public watch both wait on.
    /// </remarks>
    /// <returns>True when the lock is held; false when the job has been ended as cancelled.</returns>
    private async Task<bool> TakeTheCardAsync(SyncJob job, CancellationToken cancellationToken)
    {
        try
        {
            await _oneAtATime.WaitAsync(cancellationToken).ConfigureAwait(false);
            return true;
        }
        catch (OperationCanceledException)
        {
            job.Status = "cancelled";
            job.Stage = "בוטל";
            job.FinishedAt = DateTimeOffset.Now;
            _cancellations.TryRemove(job.Id, out _);
            Interlocked.Decrement(ref _interactiveWaiting);
            PortalLog.Write($"סנכרון {job.Id}: בוטל לפני שהגיע תורו.");
            return false;
        }
    }

    public bool Cancel(string jobId)
    {
        if (!_cancellations.TryGetValue(jobId, out var cancellation)) return false;
        cancellation.Cancel();
        return true;
    }

    /// <summary>
    /// Collects from the portal what the API cannot give, if it can be reached.
    /// </summary>
    /// <returns>
    /// Whether this case's own detail was collected. The account-wide lists are not the
    /// question: a sync that refreshed the case list and failed to open the case has
    /// brought nothing back *about that case*, and saying otherwise is how a freshness
    /// stamp ends up over an empty case file.
    /// </returns>
    /// <summary>
    /// Whether a case's sync can leave the account-wide lists — "התיקים שלי" and "הדיונים שלי" —
    /// as they are.
    /// </summary>
    /// <remarks>
    /// Collected earlier in the same pass beats everything, force included: force is about the
    /// case in front of the user, and the lists are identical whichever case prompted them.
    /// Otherwise a forced sync reads them, and an unforced one reads them once per process or
    /// once per <see cref="PortalInterval"/>.
    /// </remarks>
    internal static bool AccountWideIsFresh(
        bool listsFresh, bool force, bool collectedThisSession, TimeSpan sinceLastCollected) =>
        listsFresh || (!force && (collectedThisSession || sinceLastCollected < PortalInterval));

    /// <param name="listsFresh">
    /// The account-wide lists were collected earlier in the same pass, so even a forced sync
    /// leaves them alone. Force is about this case; the lists are the same for every case.
    /// </param>
    /// <param name="api">
    /// The API half, running alongside, or null when the portal is the only source. Asked,
    /// with the case still open, whether it refused the case — see ReadPortalOnlyFoldersAsync.
    /// </param>
    private async Task<bool> CollectFromPortalAsync(
        SyncJob job, string caseDisplay, bool force, CancellationToken cancellationToken,
        bool listsFresh, Task? api)
    {
        // Every exit from here is recorded.
        //
        // These returns used to be silent, and the result was a sync that announced it had
        // finished over a case screen with nothing on it and no reason given — the exact
        // failure this layer exists to prevent, committed by the layer itself. A skip is
        // a fact about the data on screen and belongs in the snapshot beside it.
        var snapshot = PortalStore.Load();

        PortalLog.Write($"סנכרון {job.Id}: איסוף מנט המשפט עבור תיק {caseDisplay} מתחיל (force={force}).");

        void Skip(string because)
        {
            PortalLog.Write($"סנכרון {job.Id}: דילוג — {because}");
            snapshot.Notice = because;
            PortalStore.Save(snapshot);
        }

        var portal = portalFactory();

        if (portal is null || !portal.IsReady)
        {
            Skip("הדפדפן הפנימי לא היה מוכן, ולכן לא נאסף מידע מנט המשפט. " +
                 "בדקו שנבחרה תעודה במסך ההגדרות.");
            return false;
        }

        // Declining is a real answer: the second PIN prompt is a genuine cost, and a
        // lawyer who does not want it should not have to meet it on every sync.
        if (!PortalWanted)
        {
            Skip("איסוף מנט המשפט מכובה בהגדרות, ולכן דיונים, כתבי טענות ובקשות אינם מתעדכנים.");
            return false;
        }


        // The account-wide lists are the same whichever case prompted them, so they are
        // collected once per run and then left alone. The case detail below is not: it is
        // about the case in front of the user and is collected every time.
        var accountWideIsFresh = AccountWideIsFresh(
            listsFresh, force, _portalCollectedThisSession, DateTimeOffset.Now - LastCollected(snapshot));

        // Named so the prompt is expected. An unexplained second PIN request reads as a
        // malfunction, and a lawyer who cancels it out of caution loses the collection.
        job.PortalStage = "אוסף מנט המשפט";
        _portalCollectedThisSession = true;

        try
        {
            var identity = Settings.Load().PortalIdentity;
            var collector = new PortalCollector(portal) { Identity = identity };

            if (!accountWideIsFresh)
            {
                job.PortalStage = "אוסף מנט המשפט: התיקים שלי";
                var cases = await collector.CollectMyCasesAsync(cancellationToken).ConfigureAwait(false);
                var casesOutcome = PortalStore.MergeCases(snapshot, cases, identity);

                // A list that did not arrive is not "collected": the next case of the pass
                // tries again rather than inheriting the failure.
                if (casesOutcome != PortalSaveOutcome.NotCollected) _listsCollectedAt = DateTimeOffset.Now;
                PortalLog.Write(
                    $"סנכרון {job.Id}: התיקים שלי — {casesOutcome}, {cases.Rows.Count} שורות" +
                    (cases.Problem is not null ? $"; {cases.Problem}" : string.Empty));

                job.PortalStage = "אוסף מנט המשפט: הדיונים שלי";
                var hearings = await collector.CollectMyHearingsAsync(cancellationToken).ConfigureAwait(false);
                var hearingsOutcome = PortalStore.MergeHearings(snapshot, hearings, identity);
                PortalLog.Write(
                    $"סנכרון {job.Id}: הדיונים שלי — {hearingsOutcome}, {hearings.Rows.Count} שורות" +
                    (hearings.Problem is not null ? $"; {hearings.Problem}" : string.Empty));
            }
            else
            {
                PortalLog.Write($"סנכרון {job.Id}: הרשימות חוצות התיקים טריות — לא נאספו שוב.");
            }

            // The case being synced, in detail: its hearings, pleas and motions. All three
            // are refused by the API — MeetingSI, PleasListSI and CaseSubmissionSI answer
            // 2627 — and all three are what a lawyer opens a case to read.
            //
            // Per case rather than once per session, unlike the two above: those are
            // account-wide and identical whichever case prompted them, while this is about
            // the case in front of the user.
            job.PortalStage = $"אוסף מנט המשפט: דיונים, כתבי טענות ובקשות בתיק {caseDisplay}";
            // The case's own identity, not the pinned one. A case belongs to whichever
            // identity can see it, and the two are only the same when the lawyer has one.
            var caseCollector = new PortalCaseCollector(portal)
                { Identity = IdentityFor(job.CaseStorageKey) ?? identity };
            var detail = await caseCollector
                .CollectAsync(caseDisplay, cancellationToken)
                .ConfigureAwait(false);
            var detailOutcome = PortalStore.MergeCaseDetail(snapshot, detail);

            PortalLog.Write(
                $"סנכרון {job.Id}: פרטי התיק {caseDisplay} — {detailOutcome}; " +
                $"דיונים {detail.Sittings.Count}, " +
                $"כתבי טענות {Describe(detail.Pleas)}, בקשות {Describe(detail.Motions)}" +
                (detail.Problem is not null ? $"; בעיה: {detail.Problem}" : string.Empty));

            // Written whatever the outcome, because the snapshot also carries the notice
            // explaining a collection that did not work — and that notice is what stops
            // stale data from being shown as current.
            PortalStore.Save(snapshot);
            PortalLog.Write($"סנכרון {job.Id}: portal.json נשמר.");

            // The case is open. If the API has refused it by now — 158 syncs of 169 between
            // 20.11 and 15.12 — read its protocols, decisions and judgment here, instead of
            // opening it a second time for them once the sync is over. That second opening
            // searched the case list, clicked the case and re-verified it, about three seconds a
            // case. Not yet known means it stays for the second opening, as before.
            if (detail.Problem is null
                && await ApiRefusedAsync(api, ApiAnswerWait, cancellationToken).ConfigureAwait(false))
            {
                job.PortalStage = $"אוסף פרוטוקולים מנט המשפט בתיק {caseDisplay}";

                try
                {
                    await ReadPortalOnlyFoldersAsync(job, caseDisplay, caseCollector, cancellationToken)
                        .ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    // Not a failure of the case: what was read above is saved. Left unread, the
                    // second opening tries again.
                    PortalLog.Write($"פרוטוקולים: תיק {caseDisplay} — חריגה: {ex.Message}");
                }
            }

            // The case itself, not the account-wide lists beside it.
            return detail.Problem is null;
        }
        catch (OperationCanceledException)
        {
            PortalLog.Write($"סנכרון {job.Id}: האיסוף מנט המשפט בוטל.");
            throw;
        }
        catch (Exception ex)
        {
            // The archive is already written. Losing the portal half must not turn a
            // successful sync into a failed one — but it must not pass for one either.
            snapshot.Notice = $"הסנכרון מנט המשפט לא הושלם: {ex.Message}";
            PortalStore.Save(snapshot);
            PortalLog.Write($"סנכרון {job.Id}: חריגה — {ex.GetType().Name}: {ex.Message}");

            // Carried on the job as well, so the sync that reports "done" can say what it
            // did not manage rather than reporting completion over a gap.
            job.Error = snapshot.Notice;
            return false;
        }
    }

    /// <summary>
    /// Rewrites the case's plain index — תיק.md and case.json — beside its documents.
    /// </summary>
    /// <remarks>
    /// Only for a case that has documents on this machine: the index describes a local copy,
    /// and a folder holding nothing but an index would be a copy of the metadata that nobody
    /// chose to keep. Never fails what called it — it is an export, and a sync that worked
    /// did not stop working because the index could not be written.
    /// </remarks>
    /// <summary>Writes every case's plain index. Disk only; nothing reaches נט המשפט.</summary>
    public void WriteReadableCopies()
    {
        foreach (var tracked in cases.All) WriteReadableCopy(tracked);
    }

    private void WriteReadableCopy(TrackedCase tracked)
    {
        try
        {
            if (!Directory.Exists(CaseArchive.DocumentsDirectoryFor(tracked.StorageKey))) return;

            var portal = PortalStore.Load();
            var key = PortalCaseCollector.CoreNumber(tracked.Display);
            var detail = portal.CaseDetails.GetValueOrDefault(key);
            var row = portal.Cases.FirstOrDefault(c => PortalCaseCollector.CoreNumber(c.CaseNumber) == key);
            var manifest = CaseArchive.Load(tracked.StorageKey, tracked.Display);

            var timeline = CaseTimeline.Build(
                tracked.Display, CaseArchive.LoadSnapshot(tracked.StorageKey), detail, manifest);

            CaseReadableCopy.Write(
                tracked.StorageKey,
                new CaseReadableCopy.CaseHeader(
                    tracked.Display, tracked.Nickname, row?.CaseName, row?.Court, row?.Status,
                    row?.Subject, tracked.PortalIdentityLabel, row?.CollectedAt, manifest.ApiProblem),
                timeline,
                detail?.Sittings ?? [],
                manifest,
                DateTimeOffset.Now);
        }
        catch (Exception ex)
        {
            PortalLog.Write($"תיק {tracked.Display}: {CaseReadableCopy.MarkdownName} לא נכתב — {ex.Message}");
        }
    }

    /// <summary>One table, in a log line: how many rows, or why none.</summary>
    private static string Describe(PortalTable? table) =>
        table is null ? "לא נאספו"
        : table.Problem is not null && table.Rows.Count == 0 ? $"בעיה ({table.Problem})"
        : $"{table.Rows.Count} שורות";

    /// <summary>
    /// Fetches a case's protocols from נט המשפט, for a case the API will not serve.
    /// </summary>
    /// <remarks>
    /// A separate pass rather than part of the main collection, because it is only ever
    /// needed for the minority of cases the API refuses — and that is not known until the
    /// API has answered, which happens alongside the collection rather than before it.
    ///
    /// It never fails the sync. The case already has everything the portal gave on the
    /// first pass; this adds one more list or reports why it could not.
    /// </remarks>
    private async Task CollectPortalProtocolsAsync(
        SyncJob job, TrackedCase tracked, CancellationToken cancellationToken)
    {
        // Already read while the case was open for its pleas and motions.
        if (job.PortalOnlyFoldersRead) return;

        var portal = portalFactory();
        if (portal is null || !portal.IsReady) return;
        if (!PortalWanted) return;

        job.PortalStage = $"אוסף פרוטוקולים מנט המשפט בתיק {tracked.Display}";

        try
        {
            var collector = new PortalCaseCollector(portal) { Identity = tracked.PortalIdentity };

            // The case has to be open for its folder screens to mean anything, and the
            // first pass has finished by now — the session may be anywhere.
            var opened = await collector.OpenCaseAsync(tracked.Display, cancellationToken)
                .ConfigureAwait(false);

            if (opened is not null)
            {
                PortalLog.Write($"פרוטוקולים: תיק {tracked.Display} לא נפתח — {opened}");
                return;
            }

            await ReadPortalOnlyFoldersAsync(job, tracked.Display, collector, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            PortalLog.Write($"פרוטוקולים: תיק {tracked.Display} — חריגה: {ex.Message}");
        }
        finally
        {
            job.PortalStage = null;
        }
    }

    /// <summary>
    /// Reads the protocols, decisions and judgment of a case that is already open in the portal.
    /// </summary>
    /// <remarks>
    /// The API is their source; these are read from נט המשפט only when it will not serve the
    /// case, or is not in use. Called from two places: while the case is still open for its
    /// pleas and motions, when the API has already said no by then — and otherwise from a
    /// second opening once it has.
    /// </remarks>
    private async Task ReadPortalOnlyFoldersAsync(
        SyncJob job, string caseDisplay, PortalCaseCollector collector, CancellationToken cancellationToken)
    {
        var protocols = await collector
            .CollectFolderAsync(PortalCaseCollector.Folder.Protocols, cancellationToken)
            .ConfigureAwait(false);

        // The decisions and the judgment, for the same reason and in the same pass: the API
        // is their source, and for this case it said no. Before 21.10 they were not read
        // from here at all, so a case the API refuses — most of a practice — had no
        // decision that was not given on a motion, and no judgment. 56001-12-22 showed
        // motions up to December and nothing of the judgment of 8.5.2026.
        job.PortalStage = $"אוסף החלטות ופסקי דין מנט המשפט בתיק {caseDisplay}";

        var decisions = await collector
            .CollectFolderAsync(PortalCaseCollector.Folder.Decisions, cancellationToken)
            .ConfigureAwait(false);

        var verdicts = await collector
            .CollectFolderAsync(PortalCaseCollector.Folder.Verdicts, cancellationToken)
            .ConfigureAwait(false);

        var snapshot = PortalStore.Load();
        var key = PortalCaseCollector.CoreNumber(caseDisplay);

        if (snapshot.CaseDetails.TryGetValue(key, out var detail))
        {
            // A failed read leaves whatever the last good one produced, exactly as
            // everywhere else here.
            if (protocols.Rows.Count > 0 || detail.Protocols is null)
                detail.Protocols = protocols;

            if (decisions.Rows.Count > 0 || detail.Decisions is null)
                detail.Decisions = decisions;

            if (verdicts.Rows.Count > 0 || detail.Verdicts is null)
                detail.Verdicts = verdicts;

            PortalStore.Save(snapshot);
        }

        job.PortalOnlyFoldersRead = true;

        PortalLog.Write(
            $"פרוטוקולים: תיק {caseDisplay} — {protocols.Rows.Count} שורות" +
            (protocols.Problem is not null ? $"; {protocols.Problem}" : ""));

        PortalLog.Write(
            $"החלטות ופסקי דין: תיק {caseDisplay} — החלטות {Describe(decisions)}, פסקי דין {Describe(verdicts)}.");
    }

    /// <summary>
    /// Whether the API half has already refused the case, waiting a short while for it to say.
    /// </summary>
    /// <remarks>
    /// Null API means the portal is the only source, so the answer is yes. A refusal is quick —
    /// one SOAP round trip — while a case the API serves goes on to download its documents, so
    /// a short wait catches nearly every refusal and costs a case the API serves only that wait.
    /// An answer that is still pending is "not known", and the second opening stays as it was.
    /// </remarks>
    internal static async Task<bool> ApiRefusedAsync(Task? api, TimeSpan wait, CancellationToken cancellationToken)
    {
        if (api is null) return true;

        if (!api.IsCompleted)
            await Task.WhenAny(api, Task.Delay(wait, cancellationToken)).ConfigureAwait(false);

        return api.IsFaulted
            && api.Exception?.InnerExceptions.Any(e => e is NetHamishpatException) == true;
    }

    /// <summary>How long the portal half waits, with the case open, to learn whether the API refused it.</summary>
    private static readonly TimeSpan ApiAnswerWait = TimeSpan.FromSeconds(3);

    /// <summary>
    /// Gets both PIN prompts answered before the parallel work begins.
    /// </summary>
    /// <remarks>
    /// This used to warm only the portal. The other handshake — this process's, for ממשק
    /// בתי תוכנה — was left to happen wherever it fell, which was inside the first SOAP
    /// call, on the far side of an identity scan that runs for a minute and a half. So the
    /// lawyer answered one prompt, watched a screen say the step had succeeded, and was
    /// asked again by a dialog with no visible cause.
    ///
    /// Both are raised together now, by the host, which is the only place that holds both
    /// the SOAP client and the browser. Failure is not reported here: whichever half needs
    /// the card will say so properly, with the reason, and announcing it twice is noise.
    /// </remarks>
    private async Task WarmCardAsync(SyncJob job, CancellationToken cancellationToken)
    {
        job.PortalStage = "מזדהה מול נט המשפט";

        try
        {
            await warmCard(
                stage => job.PortalStage = stage,
                cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            PortalLog.Write($"סנכרון {job.Id}: חימום הכרטיס נכשל — {ex.Message}");
        }
        finally
        {
            job.PortalStage = null;
        }
    }

    /// <summary>When the account-wide lists were last collected.</summary>
    private static DateTimeOffset LastCollected(PortalSnapshot snapshot) =>
        new[] { snapshot.CasesCollectedAt, snapshot.HearingsCollectedAt }
            .Where(t => t is not null)
            .Select(t => t!.Value)
            .DefaultIfEmpty(DateTimeOffset.MinValue)
            .Max();

    private async Task RunAsync(
        SyncJob job, bool force, CancellationToken cancellationToken, bool listsFresh = false)
    {
        if (!await TakeTheCardAsync(job, cancellationToken).ConfigureAwait(false)) return;
        try
        {
            var tracked = cases.Find(job.CaseStorageKey)
                ?? throw new InvalidOperationException("התיק אינו ברשימת המעקב.");

            var caseKey = CaseStore.ToCaseKey(tracked)
                ?? throw new InvalidOperationException("פרטי התיק השמורים אינם שלמים.");

            var progress = new Progress<SyncProgress>(p =>
            {
                job.Stage = p.Stage;
                job.Completed = p.Completed;
                job.Total = p.Total;
                job.CurrentItem = p.CurrentItem;
            });

            // Both handshakes first, one after the other, and only then both halves at
            // once.
            //
            // The card is a single serial device: two TLS handshakes against it at the
            // same moment contend, and can leave two PIN dialogs stacked on each other or
            // fail one outright. But it is needed only for the first handshake of each
            // side — after that the session carries itself, which is why one PIN entry
            // already covers a collection of dozens of navigations.
            //
            // So the card-bound part is serialised and the rest is not. It also puts both
            // prompts at the very start, together, rather than interrupting the user again
            // partway through a sync they thought was unattended.
            //
            // Neither in a national-identity installation: no card to warm, and no ממשק בתי
            // תוכנה to ask. The client factory throws there on purpose, and the portal is the
            // whole of the sync.
            Task? api = null;

            if (ApiInUse)
            {
                await WarmCardAsync(job, cancellationToken).ConfigureAwait(false);

                api = CaseArchive.SyncAsync(
                    clientFactory(), caseKey, tracked.StorageKey, tracked.Display,
                    progress, force, cancellationToken,
                    // Stamped when the lists land, not when the last document does. See the
                    // note at the call site in CaseArchive.
                    onListsStored: () => cases.MarkSynced(job.CaseStorageKey));
            }

            // What the API has no operation for — the case list with its names, hearings,
            // pleas and motions. It never fails the job: an unreachable portal is a
            // smaller result, not a failed sync.
            var portal = CollectFromPortalAsync(job, tracked.Display, force, cancellationToken, listsFresh, api);

            // The portal half only ever adds; the API half is allowed to say no.
            //
            // Any answer נט המשפט gives is an answer, not a fault. The certificate
            // authenticated, the request arrived, and the server replied "not for you" —
            // which for most of a practice is simply true, because ממשק בתי תוכנה identifies
            // by ת״ז alone and has no identity picker, so every case held under an
            // association or a firm comes back refused.
            //
            // Only 5893 used to be caught here, and every other refusal — "התיק חסוי
            // למשתמש" among them — escaped, failed the job, and skipped MarkSynced. The
            // portal had meanwhile fetched that case's pleas, motions and documents, so the
            // case really had been updated and the list went on saying "טרם עודכן" about it
            // for ever, however many times it was opened. That is the bug this catch is.
            //
            // A card that is missing or locked throws CardUnavailableException, which does
            // not derive from this and still fails the job as it should.
            NetHamishpatException? refused = null;

            // Set when the case ends the sync with nothing from either source. The case's
            // own record already says so; this is what stops the *job* from reporting
            // success over it — see where the status is set below.
            string? nothingDelivered = null;

            // Anything else the API half throws — a 503, a missing card, a cancellation — is
            // held here and raised only after the portal half has finished.
            Exception? apiFault = null;

            try
            {
                // Already stamped by onListsStored above, the moment the lists were written.
                // Marking again here would move the stamp to whenever the last document
                // finished downloading, which is not what "עודכן" means.
                if (api is not null) await api.ConfigureAwait(false);
            }
            catch (NetHamishpatException ex)
            {
                refused = ex;
            }
            catch (Exception ex)
            {
                apiFault = ex;
            }

            // Always waited for, whatever the API half did.
            //
            // It used to be waited for only when the API half answered or refused. Anything
            // else left this method at once — and its finally released the card lock while the
            // portal half went on driving the browser. Seen live on 18.10: a 503 from ממשק בתי
            // תוכנה failed a sync 6 ms in, the sweep took the lock that same millisecond, the
            // lawyer pressed "נסה לסנכרן שוב", and three collections drove one browser at once —
            // "הלחיצה על 'כתבי טענות' הובילה לדף הבית", "בורר הזהויות אינו נושא יעד postback",
            // a page titled "שגיאה". Every one of them recorded a problem that was really the
            // others navigating under it.
            var portalCollected = await portal.ConfigureAwait(false);

            if (apiFault is not null)
            {
                // A server that did not answer is said in Hebrew, with what was kept — not as
                // "Response status code does not indicate success: 503 (Service Unavailable)."
                if (apiFault is HttpRequestException { StatusCode: { } status })
                {
                    throw new PortalUnavailableException(
                        $"ממשק בתי תוכנה לא ענה כרגע (HTTP {(int)status}). " +
                        (portalCollected
                            ? "דיונים, כתבי טענות ובקשות נאספו מנט המשפט ונשמרו. "
                            : string.Empty) +
                        "נסו לסנכרן שוב בעוד כמה דקות.", apiFault);
                }

                // A page in place of the service: the same account, in its own words.
                if (apiFault is ApiNotAnsweringException notAnswering)
                {
                    PortalLog.Write(
                        $"תיק {tracked.Display}: הממשק החזיר דף שאינו תשובת SOAP" +
                        (notAnswering.PageTitle is { } t ? $" — \"{t}\"" : string.Empty) + ".");

                    throw new PortalUnavailableException(
                        notAnswering.Message + " " +
                        (portalCollected
                            ? "דיונים, כתבי טענות ובקשות נאספו מנט המשפט ונשמרו. "
                            : string.Empty) +
                        "נסו לסנכרן שוב מאוחר יותר.", apiFault);
                }

                System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(apiFault).Throw();
            }

            if (PausedForSignIn(job, tracked)) return;

            if (api is null)
            {
                // The portal is the only source, so protocols come from it every time rather
                // than only for a case the API refused.
                await CollectPortalProtocolsAsync(job, tracked, cancellationToken).ConfigureAwait(false);

                if (PausedForSignIn(job, tracked)) return;

                CaseArchive.RecordApiProblem(job.CaseStorageKey, tracked.Display, ApiNotUsedNote);

                if (portalCollected)
                {
                    cases.MarkSynced(job.CaseStorageKey);
                }
                else
                {
                    var portalProblem = PortalStore.Load().CaseDetails
                        .GetValueOrDefault(PortalCaseCollector.CoreNumber(tracked.Display))?.Problem;

                    // One source, so one sentence — not "both sources refused", which would
                    // name a source this installation never asked.
                    nothingDelivered =
                        $"נט המשפט לא מסר את התיק. {portalProblem ?? "לא נאסף ממנו דבר."}";

                    cases.MarkSyncFailed(job.CaseStorageKey, nothingDelivered);

                    PortalLog.Write(
                        $"תיק {tracked.Display}: נט המשפט לא מסר את התיק — {portalProblem ?? "לא נאסף"}.");
                }
            }
            else if (refused is not null)
            {
                var identity = Settings.Load().UserId;

                // Names the identity the request actually carried. The header sends
                // UserType "תז" with this id and nothing else — there is no identity
                // picker in the API the way there is in the portal — so "configure it to
                // ask as me" is already true, and the answer is still no.
                //
                // The server's own wording is carried through for anything that is not the
                // one code we have confirmed live: a message we have not seen before is
                // still נט המשפט's own Hebrew, and inventing a summary for it would be
                // guessing at what it means.
                job.Note = refused is CaseNotPermittedException
                    ? $"ממשק בתי תוכנה אינו מרשה גישה לתיק זה (שגיאה {refused.MessageId}). " +
                      $"הבקשה נשלחה בזהות ת\"ז {identity}, ואין בממשק בורר זהויות — " +
                      "התשובה היא שהמשתמש אינו רשום כמייצג בתיק. " +
                      "החלטות, הליכים ופרוטוקולים לא ייאספו ממנו; דיונים, כתבי טענות ובקשות " +
                      "נאספים מנט המשפט עצמו."
                    : $"ממשק בתי תוכנה לא מסר את התיק הזה (שגיאה {refused.MessageId}): " +
                      // The server's own sentence rarely ends in a full stop, and ours
                      // begins immediately after it — without this the two run together
                      // into "התיק חסוי למשתמש החלטות, הליכים…".
                      $"{(refused.MessageDesc ?? refused.Message).TrimEnd('.', ' ')}. " +
                      "החלטות, הליכים ופרוטוקולים לא ייאספו ממנו; דיונים, כתבי טענות ובקשות " +
                      "נאספים מנט המשפט עצמו.";

                PortalLog.Write(
                    $"תיק {tracked.Display}: הממשק סירב ({refused.MessageId}: " +
                    $"{refused.MessageDesc}). נאסף מהפורטל בלבד.");

                // Protocols are the one thing both sources hold, and normally the API's
                // are better — real PDFs with a text layer instead of pictures of pages.
                // With the API refusing the case outright, the portal is the only source
                // there is, so they are fetched from there too. Only here: doing it always
                // would spend a folder screen per case on a list already held in a better
                // form.
                await CollectPortalProtocolsAsync(job, tracked, cancellationToken).ConfigureAwait(false);

                // Recorded against the case, so the tabs the API would have filled can say
                // why they are empty instead of reporting a case that was never synced.
                CaseArchive.RecordApiProblem(job.CaseStorageKey, tracked.Display, job.Note);

                // Marked updated only if the *other* source actually brought this case back.
                //
                // The refusal alone is not the question. A case ממשק בתי תוכנה refuses and
                // נט המשפט serves has genuinely been updated — the portal is its source, and
                // its pleas, motions and documents are on the disk. A case both of them
                // refused has been attempted and nothing more, and dating it would print
                // "עודכן היום" over a case file with nothing in it. That is the failure this
                // whole layer exists to prevent, wearing a success badge.
                if (portalCollected)
                {
                    cases.MarkSynced(job.CaseStorageKey);
                }
                else
                {
                    var portalProblem = PortalStore.Load().CaseDetails
                        .GetValueOrDefault(PortalCaseCollector.CoreNumber(tracked.Display))?.Problem;

                    nothingDelivered =
                        $"שני המקורות לא מסרו את התיק. {SourceSummary(refused, portalProblem)}";

                    cases.MarkSyncFailed(job.CaseStorageKey, nothingDelivered);

                    PortalLog.Write(
                        $"תיק {tracked.Display}: שני המקורות סירבו — " +
                        $"הממשק {refused.MessageId}; נט המשפט: {portalProblem ?? "לא נאסף"}.");
                }
            }
            else
            {
                CaseArchive.RecordApiProblem(job.CaseStorageKey, tracked.Display, null);
            }

            // What this sync brought in, worked out from the disk it has just written. No
            // second call to נט המשפט and no second PIN: the sync already fetched
            // everything, and this only notices what was not there before.
            RecordChanges(tracked);
            WriteReadableCopy(tracked);

            (job.Status, job.Stage) = CaseSyncEnding(
                api is null ? ApiOutcome.NotUsed
                : refused is null ? ApiOutcome.Answered
                : ApiOutcome.Refused,
                nothingDelivered is null);

            if (nothingDelivered is not null)
            {
                job.Error = nothingDelivered;

                // The note explains one source; the error names both. Left in place they
                // would be shown together, one saying the sync worked.
                job.Note = null;
            }

            job.PortalStage = null;

            PortalLog.Write(
                $"סנכרון {job.Id}: תיק {tracked.Display} {(nothingDelivered is null ? "הסתיים" : "לא עודכן")} — " +
                (api is null ? "הממשק אינו בשימוש (הזדהות לאומית)"
                    : refused is null ? "הממשק ענה"
                    : $"הממשק סירב ({refused.MessageId})") +
                $"; נט המשפט {(portalCollected ? "נאסף" : "לא נאסף")}.");
        }
        catch (OperationCanceledException)
        {
            // Whatever was downloaded before the cancellation is kept.
            job.Status = "cancelled";
            job.Stage = "בוטל";
            PortalLog.Write($"סנכרון {job.Id}: בוטל.");
        }
        catch (Exception ex)
        {
            job.Status = "failed";
            job.Stage = "נכשל";
            job.Error = ex.Message;

            // Every ending is recorded, and this one most of all. A sync that died here
            // wrote nothing at all to the log — not the case, not the reason, not even that
            // it had ended — so a case that stayed empty was indistinguishable from a case
            // still working, for as long as anyone cared to wait. Three separate
            // investigations in this file have now begun with "the log does not say".
            PortalLog.Write(
                $"סנכרון {job.Id}: תיק {job.CaseStorageKey} נכשל — " +
                $"{ex.GetType().Name}: {ex.Message}");
        }
        finally
        {
            job.FinishedAt = DateTimeOffset.Now;
            _cancellations.TryRemove(job.Id, out _);
            _oneAtATime.Release();
            Interlocked.Decrement(ref _interactiveWaiting);

            // Whatever this sync managed, the archive is now closer to complete than it
            // was, and the sweep picks up the documents it did not reach. Started even
            // after a failed sync: the portal half writes its own results and a failed API
            // half does not mean there is nothing to fetch.
            StartBackgroundSweep();
        }
    }

    // ---- watching cases nobody here is party to ------------------------------------------

    /// <summary>
    /// Told when a check finds something, so the shell can raise a notification.
    /// </summary>
    /// <remarks>
    /// A callback rather than a call, because this class must not know what a toast is — it
    /// runs headless in the collect and report modes, where there is no window to notify into.
    /// </remarks>
    public Func<WatchAlert, Task>? OnWatchArrivals { get; set; }

    /// <summary>Told when a watch pass fetched, by itself, a document an earlier press could not.</summary>
    public Func<WatchDocumentAlert, Task>? OnWatchDocument { get; set; }

    /// <summary>
    /// Where a finished check writes what it found, so it can be read again after the Windows
    /// notification is gone. Null in a runner nobody reads — the headless modes and the tests.
    /// </summary>
    public NotificationStore? Notifications { get; set; }

    /// <summary>
    /// Whether the chosen card is in the reader, as the card monitor last saw it.
    /// </summary>
    /// <remarks>
    /// Consulted before the background passes that need the card, and nowhere else. Without it
    /// a pass started with the card out walked every case and marked each one "נכשל" within a
    /// few milliseconds — the launch on 10.9 did exactly that to all ten — which is a picture of
    /// a broken practice painted by an empty reader. Null means nobody is watching the reader,
    /// and then nothing is refused.
    /// </remarks>
    public Func<bool>? CourtReachable { get; set; }

    /// <summary>
    /// Why <see cref="CourtReachable"/> refused, in words that fit the way this installation
    /// reaches נט המשפט. Null means the card's wording — the only way in there used to be.
    /// </summary>
    /// <remarks>
    /// "The card is not in the reader" said to a lawyer who chose to work without a card is not a
    /// reason, it is a puzzle.
    /// </remarks>
    public Func<string>? CourtUnreachableReason { get; set; }

    private string UnreachableReason =>
        CourtUnreachableReason?.Invoke() ?? "הכרטיס שהתעודה שלו נבחרה אינו בקורא.";

    /// <summary>
    /// Whether this installation asks ממשק בתי תוכנה at all. False for national identity, which
    /// has no card: the portal is then the whole sync — protocols and documents included, as
    /// pictures of pages — and the API half is not refused, it is not attempted.
    /// </summary>
    /// <remarks>
    /// Set once, by the host, from the mode the process started in. Read from the saved settings
    /// instead, a mode switched before the restart would send a card-free engine to the API.
    /// </remarks>
    public bool ApiInUse { get; set; } = true;

    /// <summary>
    /// Whether to collect from נט המשפט. A setting for card installations, which have another
    /// source; not a choice for a national-identity one, where switching it off would leave
    /// nothing to sync from.
    /// </summary>
    private bool PortalWanted => !ApiInUse || Settings.Load().CollectFromPortal;

    /// <summary>What an archived portal document is filed under, by the folder screen it came from.</summary>
    private static string SourceLabel(PortalCaseCollector.Folder folder) => folder switch
    {
        PortalCaseCollector.Folder.Pleas => "כתבי טענות",
        PortalCaseCollector.Folder.Protocols => "פרוטוקולים",
        PortalCaseCollector.Folder.Decisions => "החלטות",
        PortalCaseCollector.Folder.Verdicts => "פסקי דין",
        _ => "בקשות והחלטות",
    };

    /// <summary>
    /// Ends a case's sync because the national-identity session ended partway through it.
    /// </summary>
    /// <returns>True when it did, and the caller must stop.</returns>
    /// <remarks>
    /// Not recorded against the case. An expired sign-in says nothing about the case, and marking
    /// it "נכשל" would put ten failures on a practice that is fine, one per case the pass reached.
    /// </remarks>
    private bool PausedForSignIn(SyncJob job, TrackedCase tracked)
    {
        if (portalFactory() is not { SignInRequired: true }) return false;

        job.Status = "failed";
        job.Stage = "נדרשת כניסה מחדש";
        job.Error = UnreachableReason;
        job.Note = null;
        job.PortalStage = null;

        PortalLog.Write($"סנכרון {job.Id}: תיק {tracked.Display} נעצר — הכניסה לנט המשפט פגה. התיק לא סומן כנכשל.");
        return true;
    }

    /// <summary>What the tabs ממשק בתי תוכנה would fill say, in an installation that does not ask it.</summary>
    private const string ApiNotUsedNote =
        "במצב הזדהות לאומית אין גישה לממשק בתי תוכנה. החלטות מסווגות (סוג וחותם) והליכים אינם " +
        "נאספים; ההחלטות מופיעות בין הבקשות וההחלטות, והפרוטוקולים והמסמכים נשמרים מנט המשפט " +
        "כתמונות של עמודים, בלי שכבת טקסט.";

    /// <summary>When a pass over the watch list last began, whether a person or the clock started it.</summary>
    private DateTimeOffset? _lastWatchPassStartedAt;

    /// <summary>
    /// Stops the background work that needs the card, because the card has gone.
    /// </summary>
    /// <remarks>
    /// Only the passes nobody is waiting on. A case the lawyer asked for is left to fail in its
    /// own words — "הכרטיס אינו זמין" beside the case they are looking at is more use than a
    /// sync that quietly became "בוטל".
    /// </remarks>
    /// <returns>How many were stopped.</returns>
    public int CancelCourtWork()
    {
        var stopped = 0;

        foreach (var job in _jobs.Values.Where(j => j.Status == "running" && j.Kind is "allCases" or "sweep"))
        {
            if (Cancel(job.Id)) stopped++;
        }

        return stopped;
    }

    /// <summary>
    /// Whether the clock should start a pass over the watch list now.
    /// </summary>
    /// <remarks>
    /// Due when some enabled case has not been read inside the interval — and not sooner than an
    /// interval after the last pass began. The second half is what stops a case the site will not
    /// serve from being retried every minute: a failed read never sets
    /// <see cref="WatchedCase.LastCheckedAt"/>, so by the first rule alone it would be due on
    /// every tick for ever.
    /// </remarks>
    public bool IsWatchPassDue(TimeSpan interval, DateTimeOffset now)
    {
        lock (_watchGate)
        {
            if (_watchAll is { Status: "running" }) return false;
            if (_lastWatchPassStartedAt is { } started && now - started < interval) return false;
        }

        return watched.All.Any(c =>
            c.Enabled && (c.LastCheckedAt is null || now - c.LastCheckedAt.Value >= interval));
    }

    /// <summary>
    /// How long to leave the public site alone between cases.
    /// </summary>
    /// <remarks>
    /// The same four seconds the document sweep uses. Its rate limit has not been measured —
    /// see docs/PUBLIC-SITE-MAP.md §4 — and the honest default while that is true is to assume
    /// there is one, because the alternative is discovering it by being refused for an hour.
    /// </remarks>
    private static readonly TimeSpan BetweenWatched = TimeSpan.FromSeconds(4);

    /// <summary>
    /// Its own lock, and deliberately not the card's.
    /// </summary>
    /// <remarks>
    /// <see cref="_oneAtATime"/> exists because everything else goes through one smart card.
    /// A public check goes through none: a second browser, no certificate, no PIN. Queueing it
    /// behind a sync would make a check that costs nothing wait out twenty document downloads
    /// for no reason at all.
    ///
    /// It still serialises against itself, and it still yields to whatever the user is waiting
    /// on — two watch passes at once would race the same site, and neither the site nor the
    /// screen gains anything from that.
    /// </remarks>
    private readonly SemaphoreSlim _oneWatchAtATime = new(1, 1);

    /// <summary>The pass over the whole watch list, while one is running.</summary>
    private SyncJob? _watchAll;

    private readonly Lock _watchGate = new();

    /// <summary>The watch check running for this case, if any.</summary>
    public SyncJob? ActiveWatch(string storageKey) =>
        _jobs.Values.FirstOrDefault(j =>
            j.Kind == "watch" && j.CaseStorageKey == storageKey && j.Status == "running");

    /// <summary>Checks one watched case now, because somebody asked.</summary>
    public SyncJob StartWatchCheck(string storageKey)
    {
        var existing = ActiveWatch(storageKey);
        if (existing is not null) return existing;

        var job = new SyncJob
        {
            Id = Guid.NewGuid().ToString("N")[..12],
            CaseStorageKey = storageKey,
            Kind = "watch",
            Stage = "ממתין",
        };

        _jobs[job.Id] = job;

        var cancellation = new CancellationTokenSource();
        _cancellations[job.Id] = cancellation;

        // Counted as interactive: somebody pressed a button and is looking at the screen.
        Interlocked.Increment(ref _interactiveWaiting);

        _ = Task.Run(async () =>
        {
            try
            {
                await RunWatchAsync(job, storageKey, cancellation.Token).ConfigureAwait(false);
            }
            finally
            {
                Interlocked.Decrement(ref _interactiveWaiting);
            }
        });

        return job;
    }

    /// <summary>
    /// Walks the whole watch list, in the background.
    /// </summary>
    /// <param name="force">
    /// Run it whether or not the interval has elapsed. True when a person pressed the button;
    /// the interval describes what happens when nobody does.
    /// </param>
    public SyncJob? StartWatchPass(bool force = false)
    {
        var list = watched.All.Where(c => c.Enabled || force).ToList();
        if (list.Count == 0) return null;

        SyncJob job;

        lock (_watchGate)
        {
            if (_watchAll is { Status: "running" }) return _watchAll;

            job = new SyncJob
            {
                Id = Guid.NewGuid().ToString("N")[..12],
                CaseStorageKey = string.Empty,
                Kind = "watchAll",
                Stage = "בודק תיקים במעקב",
                Total = list.Count,
            };

            _watchAll = job;
            _lastWatchPassStartedAt = DateTimeOffset.Now;
        }

        _jobs[job.Id] = job;

        var cancellation = new CancellationTokenSource();
        _cancellations[job.Id] = cancellation;

        _ = Task.Run(() => RunWatchPassAsync(job, list, cancellation.Token));
        return job;
    }

    private async Task RunWatchPassAsync(
        SyncJob job, List<WatchedCase> list, CancellationToken cancellationToken)
    {
        try
        {
            PortalLog.Write($"מעקב ציבורי {job.Id}: מתחיל על {list.Count} תיקים.");

            foreach (var watchedCase in list)
            {
                cancellationToken.ThrowIfCancellationRequested();

                job.CurrentItem = watchedCase.Display;
                job.Stage = $"בודק תיק {watchedCase.Display} באתר הציבורי";

                // Paced, and never in front of the user. The site's rate limit is unmeasured,
                // and this is the one part of the application that asks for many things in a
                // row with nobody waiting.
                await YieldToInteractiveAsync(BetweenWatched, cancellationToken).ConfigureAwait(false);

                await CheckOneAsync(watchedCase, cancellationToken).ConfigureAwait(false);
                await RetryOneDocumentAsync(watchedCase, job, cancellationToken).ConfigureAwait(false);

                job.Completed++;
            }

            job.Status = "done";
            job.Stage = "בדיקת התיקים במעקב הסתיימה";
        }
        catch (OperationCanceledException)
        {
            job.Status = "cancelled";
            job.Stage = "בדיקת התיקים במעקב בוטלה";
        }
        catch (Exception ex)
        {
            job.Status = "failed";
            job.Stage = "בדיקת התיקים במעקב נעצרה";
            job.Error = ex.Message;
            PortalLog.Write($"מעקב ציבורי {job.Id}: חריגה — {ex.GetType().Name}: {ex.Message}");
        }
        finally
        {
            job.CurrentItem = null;
            job.FinishedAt = DateTimeOffset.Now;
            _cancellations.TryRemove(job.Id, out _);
            PortalLog.Write(
                $"מעקב ציבורי {job.Id}: {job.Status} — {job.Completed}/{job.Total} תיקים.");
        }
    }

    private async Task RunWatchAsync(
        SyncJob job, string storageKey, CancellationToken cancellationToken)
    {
        var watchedCase = watched.Find(storageKey);

        if (watchedCase is null)
        {
            job.Status = "failed";
            job.Stage = "נכשל";
            job.Error = "התיק אינו ברשימת המעקב הציבורי.";
            job.FinishedAt = DateTimeOffset.Now;
            return;
        }

        try
        {
            job.Stage = $"בודק תיק {watchedCase.Display} באתר הציבורי";
            var added = await CheckOneAsync(watchedCase, cancellationToken).ConfigureAwait(false);

            job.Status = watched.Find(storageKey)?.LastProblem is null ? "done" : "failed";
            job.Stage = job.Status == "done"
                ? added > 0 ? $"נמצאו {added} החלטות חדשות" : "הושלם"
                : "לא ניתן לבדוק";
            job.Error = watched.Find(storageKey)?.LastProblem;
        }
        catch (OperationCanceledException)
        {
            job.Status = "cancelled";
            job.Stage = "בוטל";
        }
        finally
        {
            job.FinishedAt = DateTimeOffset.Now;
            _cancellations.TryRemove(job.Id, out _);
        }
    }

    /// <summary>A fetch already running for this exact published decision, if there is one.</summary>
    public SyncJob? ActiveWatchDocument(string storageKey, string decisionId) =>
        _jobs.Values.FirstOrDefault(j =>
            j.Kind == "watchDocument"
            && j.CaseStorageKey == storageKey
            && j.DocumentKey == decisionId
            && j.Status == "running");

    /// <summary>
    /// Fetches one published decision to this machine, in the background.
    /// </summary>
    /// <remarks>
    /// A job rather than a request, for the same reason the portal's document fetch is one:
    /// the route re-runs the case search, clicks the row, opens the viewer and pulls the pages
    /// four at a time. It takes tens of seconds, and no HTTP request should be held open for
    /// it.
    /// </remarks>
    public SyncJob StartWatchDocument(string storageKey, string decisionId, string? title)
    {
        // Asking twice for the same document joins the fetch already running. Two of them
        // would walk the same route twice and pull the same pages twice.
        var existing = ActiveWatchDocument(storageKey, decisionId);
        if (existing is not null) return existing;

        var job = new SyncJob
        {
            Id = Guid.NewGuid().ToString("N")[..12],
            CaseStorageKey = storageKey,
            Kind = "watchDocument",
            DocumentKey = decisionId,
            Stage = "ממתין",
            CurrentItem = title,
        };

        _jobs[job.Id] = job;

        var cancellation = new CancellationTokenSource();
        _cancellations[job.Id] = cancellation;
        Interlocked.Increment(ref _interactiveWaiting);

        _ = Task.Run(async () =>
        {
            try
            {
                await RunWatchDocumentAsync(job, storageKey, decisionId, title, cancellation.Token)
                    .ConfigureAwait(false);
            }
            finally
            {
                Interlocked.Decrement(ref _interactiveWaiting);
            }
        });

        return job;
    }

    private async Task RunWatchDocumentAsync(
        SyncJob job, string storageKey, string decisionId, string? title,
        CancellationToken cancellationToken, bool automatic = false)
    {
        var watchedCase = watched.Find(storageKey);
        var held = PublicStore.Load(storageKey, watchedCase?.Display ?? storageKey);
        var decision = held.Decisions.FirstOrDefault(d => d.Id == decisionId);

        void Failed(string problem)
        {
            PublicStore.RecordDocument(storageKey, decisionId, null, problem, automatic);
            job.Status = "failed";
            job.Stage = "נכשל";
            job.Error = problem;
            PortalLog.Write($"מסמך ציבורי {decisionId}{(automatic ? " (ניסיון חוזר אוטומטי)" : string.Empty)}: {problem}");
        }

        await _oneWatchAtATime.WaitAsync(cancellationToken).ConfigureAwait(false);

        try
        {
            if (watchedCase is null || decision is null)
            {
                Failed("ההחלטה אינה מופיעה עוד ברשימה השמורה של התיק.");
                return;
            }

            if (decision.Open is null)
            {
                // Said plainly rather than shown as a failure. The published row simply did
                // not offer a document, which is a fact about the publication.
                Failed("לא צורף מסמך להחלטה הזו באתר הציבורי.");
                return;
            }

            var browser = await publicFactory().ConfigureAwait(false);

            if (browser is null || !browser.IsReady)
            {
                Failed("הדפדפן לאתר הציבורי אינו זמין.");
                return;
            }

            job.Stage = $"פותח את המסמך בתיק {watchedCase.Display}";

            var progress = new Progress<(int Done, int Total)>(p =>
            {
                job.Stage = "מוריד עמודים";
                job.Completed = p.Done;
                job.Total = p.Total;
            });

            var result = await new PublicDecisionCollector(browser)
                .FetchDocumentAsync(watchedCase.Display, decision.Open, progress, cancellationToken)
                .ConfigureAwait(false);

            // Recorded whatever it produced. Fetching a document is a look at the site, and
            // the obligation is to record the contact rather than the ones that worked.
            PublicAccessLog.Record(
                watchedCase.Display,
                // An attempt nobody pressed for says so, in the one record that has to answer
                // "what did this program do by itself".
                (result.Problem, automatic) switch
                {
                    (null, false) => $"מסמך נמשך ({result.Pages.Count} עמודים)",
                    (null, true) => $"מסמך נמשך בניסיון חוזר אוטומטי ({result.Pages.Count} עמודים)",
                    (_, false) => $"מסמך: {result.Problem}",
                    (_, true) => $"מסמך, ניסיון חוזר אוטומטי: {result.Problem}",
                },
                result.Pages.Count);

            if (result.Problem is not null)
            {
                Failed(result.Problem);
                return;
            }

            job.Stage = "מרכיב את המסמך";

            var file = PublicDocuments.Save(
                storageKey, decisionId, title ?? PublicDocuments.TitleFor(decision), result.Pages);

            PublicStore.RecordDocument(storageKey, decisionId, file, null, automatic);

            job.Status = "done";
            job.Stage = "הושלם";
            job.Completed = result.Pages.Count;
            job.Total = result.Pages.Count;

            PortalLog.Write(
                $"מסמך ציבורי {decisionId} (תיק {watchedCase.Display}): " +
                $"נשמר, {file.Pages} עמודים.");
        }
        catch (OperationCanceledException)
        {
            job.Status = "cancelled";
            job.Stage = "בוטל";
        }
        catch (Exception ex)
        {
            Failed(ex.Message);
        }
        finally
        {
            job.FinishedAt = DateTimeOffset.Now;
            _cancellations.TryRemove(job.Id, out _);
            _oneWatchAtATime.Release();
        }
    }

    /// <summary>
    /// Tries once more, by itself, a document an earlier press could not fetch.
    /// </summary>
    /// <remarks>
    /// The public site answers "מסמך אינו זמין כעת." on and off: on 13.9.2026 the same decision
    /// was delivered at 12:25 and refused at 21:18, by the same route. Leaving the retry to the
    /// lawyer meant remembering a case they are not even a party to.
    ///
    /// **Narrow on purpose.** Only a document somebody pressed for (<see cref="PublicStore.AwaitsRetry"/>),
    /// one per case per pass, only after this pass read the case's list cleanly, and never past
    /// <see cref="PublicStore.MaxAutoRetries"/>. It runs the button's own route, so it leaves the
    /// button's own line in <c>public\access.log</c> — marked as automatic, because that file is
    /// the answer to "what did this program do by itself".
    /// </remarks>
    private async Task RetryOneDocumentAsync(
        WatchedCase watchedCase, SyncJob pass, CancellationToken cancellationToken)
    {
        // A pass that could not read the case's own list is not the moment to open one of its
        // documents: the fetch starts by reading that list again.
        if (watched.Find(watchedCase.StorageKey) is not { LastProblem: null }) return;

        var held = PublicStore.Load(watchedCase.StorageKey, watchedCase.Display);
        if (PublicStore.NextRetry(held) is not { } decision) return;

        await YieldToInteractiveAsync(BetweenWatched, cancellationToken).ConfigureAwait(false);

        var title = PublicDocuments.TitleFor(decision);
        pass.Stage = $"מנסה שוב להוריד החלטה בתיק {watchedCase.Display} מהאתר הציבורי";

        PortalLog.Write(
            $"מעקב ציבורי: תיק {watchedCase.Display} — ניסיון חוזר אוטומטי " +
            $"{decision.AutoRetries + 1} מתוך {PublicStore.MaxAutoRetries} להחלטה {decision.Id}.");

        var attempt = new SyncJob
        {
            Id = Guid.NewGuid().ToString("N")[..12],
            CaseStorageKey = watchedCase.StorageKey,
            Kind = "watchDocument",
            DocumentKey = decision.Id,
            Stage = "ממתין",
            CurrentItem = title,
        };

        await RunWatchDocumentAsync(
                attempt, watchedCase.StorageKey, decision.Id, title, cancellationToken, automatic: true)
            .ConfigureAwait(false);

        // The fetch turns a cancellation into a status; the pass has to stop on it all the same.
        cancellationToken.ThrowIfCancellationRequested();

        if (attempt.Status != "done") return;

        var caseName = held.CaseName ?? watchedCase.Nickname;

        // Kept as well as announced, like a new decision: the balloon is gone in ten seconds.
        if (Notifications is { } notifications)
        {
            try
            {
                notifications.Add(new AppNotification
                {
                    Id = Guid.NewGuid().ToString("N")[..12],
                    Kind = "watchDocument",
                    Title = "ההחלטה שביקשתם הורדה",
                    CaseDisplay = watchedCase.Display,
                    CaseName = caseName,
                    Route = "/watched/" + Uri.EscapeDataString(watchedCase.StorageKey) +
                            "/decisions/" + Uri.EscapeDataString(decision.Id),
                    Items = [title],
                    Count = 1,
                });
            }
            catch (Exception ex)
            {
                PortalLog.Write($"מעקב ציבורי: ההתראה לא נשמרה — {ex.Message}");
            }
        }

        if (OnWatchDocument is { } notify)
        {
            try
            {
                await notify(new WatchDocumentAlert(
                    watchedCase.StorageKey, watchedCase.Display, caseName, decision.Id, title))
                    .ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                PortalLog.Write($"מעקב ציבורי: ההתראה נכשלה — {ex.Message}");
            }
        }
    }

    /// <summary>
    /// Looks at one watched case, and records what came of it.
    /// </summary>
    /// <returns>How many decisions were new. Zero for a first read, which announces nothing.</returns>
    /// <remarks>
    /// Never throws for a reason that belongs to one case. A pass over twenty of them must not
    /// end at the third because the site had a bad minute on it — that is the failure that
    /// left a startup sync stopped at 5 of 10 with nothing to say about the other five.
    /// </remarks>
    private async Task<int> CheckOneAsync(WatchedCase watchedCase, CancellationToken cancellationToken)
    {
        await _oneWatchAtATime.WaitAsync(cancellationToken).ConfigureAwait(false);

        try
        {
            var browser = await publicFactory().ConfigureAwait(false);

            if (browser is null || !browser.IsReady)
            {
                const string problem = "הדפדפן לאתר הציבורי אינו זמין.";
                watched.MarkFailed(watchedCase.StorageKey, problem);
                PublicAccessLog.Record(watchedCase.Display, problem);
                return 0;
            }

            var result = await new PublicDecisionCollector(browser)
                .CollectAsync(watchedCase.Display, cancellationToken)
                .ConfigureAwait(false);

            // Written before anything else is decided. The obligation is to record the
            // contact, not to record the ones that worked.
            PublicAccessLog.Record(
                watchedCase.Display,
                result.Problem ?? "נקרא",
                result.Decisions?.Rows.Count ?? 0);

            // Every ending recorded, which is a standing rule here and was missing from this
            // path. §0.1 of docs/STATUS.md is the whole argument for it: a sync whose endings
            // went unlogged left three separate investigations starting from "the log does not
            // say". This one says what came back and where it was written down.
            PortalLog.Write(
                $"מעקב ציבורי: תיק {watchedCase.Display} — " +
                $"{result.Decisions?.Rows.Count ?? 0} החלטות; " +
                $"{(result.Problem is null ? "נקרא" : result.Problem)}; " +
                $"יומן: {PublicAccessLog.FilePath}");

            if (result.Problem is not null && (result.Decisions?.Rows.Count ?? 0) == 0)
            {
                // No freshness stamp. A case the site would not serve has not been checked,
                // whatever the clock says.
                watched.MarkFailed(watchedCase.StorageKey, result.Problem);
                return 0;
            }

            var arrivals = PublicStore.Record(watchedCase.StorageKey, result, result.CollectedAt);

            watched.MarkChecked(
                watchedCase.StorageKey,
                result.CollectedAt,
                result.Decisions?.Rows.Count ?? 0,
                result.CaseName,
                result.Court);

            // Every ending recorded, which this path was missing. Three separate
            // investigations in this file have begun with "the log does not say", and a check
            // that runs on a timer is the one most likely to need explaining afterwards.
            PortalLog.Write(
                $"מעקב ציבורי: תיק {watchedCase.Display} — נבדק, " +
                $"{result.Decisions?.Rows.Count ?? 0} החלטות" +
                (arrivals.Baseline
                    ? "; קריאה ראשונה, נקבע בסיס ולא הוכרז דבר."
                    : arrivals.Added.Count > 0
                        ? $"; {arrivals.Added.Count} חדשות."
                        : "; אין חדשות.") +
                (result.Problem is not null ? $" בעיה: {result.Problem}" : string.Empty));

            // Kept as well as announced. The balloon below is gone in ten seconds and the Action
            // Centre is cleared by anyone tidying their screen; the panel inside the application
            // is the copy still there when the lawyer is back from court. Written first, so a
            // shell that cannot draw a balloon still leaves the record.
            if (arrivals.Added.Count > 0 && Notifications is { } notifications)
            {
                try
                {
                    notifications.Add(new AppNotification
                    {
                        Id = Guid.NewGuid().ToString("N")[..12],
                        Kind = "watchDecisions",
                        Title = arrivals.Added.Count == 1
                            ? "החלטה חדשה בתיק במעקב"
                            : $"{arrivals.Added.Count} החלטות חדשות בתיק במעקב",
                        CaseDisplay = watchedCase.Display,
                        CaseName = arrivals.CaseName ?? watchedCase.Nickname,
                        Route = "/watched/" + Uri.EscapeDataString(watchedCase.StorageKey),
                        Items =
                        [
                            .. arrivals.Added
                                .Select(Describe)
                                .Where(line => line.Length > 0)
                                .Take(NotificationStore.ItemsPerNotification),
                        ],
                        Count = arrivals.Added.Count,
                    });
                }
                catch (Exception ex)
                {
                    PortalLog.Write($"מעקב ציבורי: ההתראה לא נשמרה — {ex.Message}");
                }
            }

            if (arrivals.Added.Count > 0 && OnWatchArrivals is { } notify)
            {
                try
                {
                    await notify(new WatchAlert(
                        watchedCase.StorageKey,
                        watchedCase.Display,
                        arrivals.CaseName ?? watchedCase.Nickname,
                        arrivals.Added.Count)).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    // A notification that fails must not lose the check that produced it.
                    PortalLog.Write($"מעקב ציבורי: ההתראה נכשלה — {ex.Message}");
                }
            }

            return arrivals.Added.Count;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            watched.MarkFailed(watchedCase.StorageKey, ex.Message);
            PublicAccessLog.Record(watchedCase.Display, $"חריגה: {ex.Message}");
            PortalLog.Write($"מעקב ציבורי: תיק {watchedCase.Display} — חריגה: {ex.Message}");
            return 0;
        }
        finally
        {
            _oneWatchAtATime.Release();
        }
    }

    /// <summary>
    /// One published decision as a line of text, the way its row read on the site.
    /// </summary>
    /// <remarks>
    /// The public results carry no field that is reliably "the title" — see PublicStore — so
    /// this takes the row's first few non-empty cells in the order the site drew them.
    /// </remarks>
    private static string Describe(PublicDecision decision)
    {
        var line = string.Join(" · ", decision.Fields.Values
            .Select(v => v.Trim())
            .Where(v => v.Length > 0)
            .Take(3));

        return line.Length > 140 ? line[..140].TrimEnd() + "…" : line;
    }

    // ---- the quiet sweep ---------------------------------------------------------------

    /// <summary>How long to wait between documents, so the portal is not raced.</summary>
    /// <remarks>
    /// The rate limit is measured, not guessed: eight automated runs inside ninety minutes
    /// ended with nine consecutive navigations refused at the connection. A sweep is the
    /// most likely thing in this application to trip it, because it is the only part that
    /// asks for many things in a row without a person waiting.
    /// </remarks>
    private static readonly TimeSpan BetweenDocuments = TimeSpan.FromSeconds(4);

    /// <summary>
    /// Fills in the rest of the archive after a sync, without anyone waiting.
    /// </summary>
    /// <remarks>
    /// Two sources, in order of quality. The API's documents come first because they are
    /// the real filed PDFs and carry a text layer; the portal's follow, because they arrive
    /// as page images and are only ever pictures of a document. Where both could supply the
    /// same thing the better one is already on disk by the time the portal is asked.
    ///
    /// Everything here is skippable and nothing here is load-bearing. It yields to any job
    /// the user is waiting on, takes the card lock one document at a time rather than
    /// holding it for the whole run, and records failures against the document rather than
    /// stopping.
    /// </remarks>
    /// <summary>
    /// Syncs every tracked case, once, at startup.
    /// </summary>
    /// <remarks>
    /// The sweep already knows how to fill in what is missing without anyone waiting, and
    /// it already yields to the user and paces the portal. What it does not do by itself is
    /// discover work: it fetches documents the stored lists already name, and it only runs
    /// after a sync has happened. This makes the lists themselves fresh first, so that a
    /// case filed against the lawyer overnight is on the machine before it is opened.
    ///
    /// Deliberately not the same thing as opening every case. It runs behind whatever the
    /// user does, one case at a time, and any of it can fail without the others noticing.
    /// </remarks>
    /// <param name="force">
    /// Run it whether or not the startup setting is on.
    ///
    /// True when a person has just asked for it — the first-run wizard's "update everything
    /// now" — where the setting describes what happens on *future* launches and says
    /// nothing about the button they pressed a second ago.
    /// </param>
    public SyncJob? StartStartupSync(bool force = false)
    {
        if (!force && !Settings.Load().SyncOnStartup) return null;

        // Before anything else, including the button. A pass with the card out fails every case
        // it reaches, and records each failure against a case that is fine.
        if (CourtReachable?.Invoke() == false)
        {
            PortalLog.Write(
                $"סנכרון כל התיקים: לא התחיל — {UnreachableReason} " +
                "נבדקים רק התיקים הציבוריים במעקב.");
            return null;
        }

        // Cases the lawyer has switched off are not counted either: a progress bar whose
        // total includes work that will be skipped reports a run that never finishes.
        var tracked = cases.All.Where(c => c.SyncEnabled).ToList();
        if (tracked.Count == 0) return null;

        SyncJob job;

        lock (_sweepGate)
        {
            // Joins a pass already running rather than queueing a second one behind the same
            // card. It must be *this* job it joins: returning the document sweep instead is
            // what made this call a no-op that reported success.
            if (_allCases is { Status: "running" }) return _allCases;

            job = new SyncJob
            {
                Id = Guid.NewGuid().ToString("N")[..12],
                CaseStorageKey = string.Empty,
                Kind = "allCases",
                Stage = "מסנכרן את התיקים במעקב",
                Total = tracked.Count,
            };

            _allCases = job;
        }

        // The document sweep is the second half of the same lifecycle — files for lists this
        // pass is about to collect — so it stands aside rather than competing for the card.
        // It restarts itself when this finishes, which is the order the work belongs in:
        // a sweep that runs first spends its time fetching documents for cases nobody has
        // read the lists of yet.
        CancelBackgroundSweep();

        _jobs[job.Id] = job;

        var cancellation = new CancellationTokenSource();
        _cancellations[job.Id] = cancellation;

        _ = Task.Run(() => RunStartupSyncAsync(job, cancellation.Token));
        return job;
    }

    private async Task RunStartupSyncAsync(SyncJob job, CancellationToken cancellationToken)
    {
        try
        {
            PortalLog.Write($"סנכרון פתיחה {job.Id}: מתחיל על {job.Total} תיקים.");

            // Let the window finish coming up before touching the card. The first handshake
            // raises a PIN prompt, and one that appears while the application is still
            // painting looks like it came from nowhere.
            await Task.Delay(TimeSpan.FromSeconds(3), cancellationToken).ConfigureAwait(false);

            // Grouped by identity, and that is not cosmetic. Switching identity costs a
            // postback and a page load, and the portal reverts to it on every case open —
            // so walking the cases in the order they were added would switch back and
            // forth once per case. Grouped, each identity is entered once.
            var byIdentity = cases.All
                .Where(c => c.SyncEnabled)
                .GroupBy(c => c.PortalIdentity)
                .OrderBy(g => g.Key ?? string.Empty);

            // The account-wide lists, once per pass: by whichever case first manages to read
            // them, and by nobody after. See _listsCollectedAt.
            var passStarted = DateTimeOffset.Now;

            foreach (var tracked in byIdentity.SelectMany(g => g))
            {
                cancellationToken.ThrowIfCancellationRequested();

                job.CurrentItem = tracked.Display;
                job.Stage = tracked.PortalIdentityLabel is { } who
                    ? $"מסנכרן תיק {tracked.Display} — {who}"
                    : $"מסנכרן תיק {tracked.Display}";

                // Through the ordinary per-case sync, not through the sweep's helpers.
                //
                // It used to call SweepApiAsync and SweepPortalAsync directly, and they
                // fetch — but they do not record an outcome. MarkSynced and MarkSyncFailed
                // live in RunAsync and nowhere else, so a pass over ten cases downloaded
                // their lists and their documents and then left every one of them saying
                // "טרם עודכן", with no problem recorded against any of them either. The
                // progress counter went up; the case store never heard about it.
                //
                // That is the same failure §0.1 of docs/STATUS.md records being fixed once
                // already — for the single-case path. This path never got it, because it was
                // a second implementation of the same work.
                //
                // It also contains a failure to one case. RunAsync catches everything and
                // records it against the case it belongs to, so a case נט המשפט refuses no
                // longer ends the pass — which is how a run stopped at 5 of 10 with nothing
                // to say for the other five.
                await SyncOneAsync(tracked, cancellationToken, listsFresh: _listsCollectedAt >= passStarted)
                    .ConfigureAwait(false);

                job.Completed++;
            }

            job.Status = "done";
            job.Stage = "סנכרון הפתיחה הסתיים";
        }
        catch (OperationCanceledException)
        {
            job.Status = "cancelled";
            job.Stage = "סנכרון הפתיחה בוטל";
        }
        catch (Exception ex)
        {
            job.Status = "failed";
            job.Stage = "סנכרון הפתיחה נעצר";
            job.Error = ex.Message;
            PortalLog.Write($"סנכרון פתיחה {job.Id}: חריגה — {ex.GetType().Name}: {ex.Message}");
        }
        finally
        {
            job.FinishedAt = DateTimeOffset.Now;
            _cancellations.TryRemove(job.Id, out _);
            PortalLog.Write($"סנכרון פתיחה {job.Id}: {job.Status} — {job.Completed}/{job.Total} תיקים.");

            // The sweep this pass held back. Each case's sync asks for one as it ends, and is
            // refused while the pass is running — so the pass has to ask once more itself,
            // or nobody does. Nobody did, from 15.9 to 17.10: five passes, no sweep after any
            // of them, and every document read from the portal stayed off the disk until it
            // was opened by hand. Not after a cancel, which is the lawyer taking the card back.
            if (job.Status != "cancelled") StartBackgroundSweep();
        }
    }

    private readonly Lock _sweepGate = new();

    // ---- one case first ------------------------------------------------------------------

    /// <summary>Cases the lawyer asked for ahead of everything else, oldest request first.</summary>
    private readonly List<string> _priority = [];
    private readonly Lock _priorityGate = new();

    /// <summary>
    /// Updates one case now, and then fetches its documents and attachments before any other
    /// case's.
    /// </summary>
    /// <remarks>
    /// Two halves, and both jump the queue. The sync is an ordinary interactive one, which the
    /// sweep already stands aside for. What it did not do before is the documents: those were
    /// the sweep's, case after case in the store's order, so a case asked for at 01:09 waited
    /// behind fifteen documents of someone else's (17.10). Now the case goes to the front of
    /// the sweep's own queue — taken next even by a sweep that is half way through another
    /// case, which gives its folder up and comes back to it afterwards.
    ///
    /// Obeyed for a case whose automatic updating is off: it is an instruction, not a pass.
    /// </remarks>
    public SyncJob StartPriority(string caseStorageKey)
    {
        QueuePriority(caseStorageKey);

        PortalLog.Write(
            $"קדימות: תיק {cases.Find(caseStorageKey)?.Display ?? caseStorageKey} — יעודכן לפני כל השאר" +
            (Settings.Load().FetchDocumentsInBackground
                ? ", ומסמכיו יורדו לפני מסמכי שאר התיקים."
                : ". הורדת מסמכים ברקע כבויה בהגדרות, ולכן מסמכיו יורדו רק כשייפתחו."));

        // The sync. Its own ending starts the sweep, or finds the one running, and either takes
        // this case next.
        return Start(caseStorageKey, force: true);
    }

    /// <summary>The cases a sweep goes through, in the case list's own order.</summary>
    internal static List<TrackedCase> SweepOrder(IEnumerable<TrackedCase> all) =>
        [.. all
            .Where(c => c.SyncEnabled)
            .OrderByDescending(c => c.Favorite)
            .ThenByDescending(c => c.Year is int y && y < 100 ? 2000 + y : c.Year ?? 0)
            .ThenByDescending(c => c.Month ?? 0)
            .ThenByDescending(c => c.Number ?? 0)];

    /// <summary>Puts a case at the front of the sweep's queue. The latest request goes first.</summary>
    internal void QueuePriority(string caseStorageKey)
    {
        lock (_priorityGate)
        {
            _priority.Remove(caseStorageKey);
            _priority.Insert(0, caseStorageKey);
        }
    }

    /// <summary>Whether a case other than this one is waiting to go first.</summary>
    internal bool PriorityWaitingOtherThan(string caseStorageKey)
    {
        lock (_priorityGate) return _priority.Count > 0 && _priority[0] != caseStorageKey;
    }

    /// <summary>The next case the sweep should do: one asked for first, then the store's order.</summary>
    internal TrackedCase? NextForSweep(List<TrackedCase> remaining, out bool priority)
    {
        lock (_priorityGate)
        {
            while (_priority.Count > 0)
            {
                var key = _priority[0];
                _priority.RemoveAt(0);

                if (cases.Find(key) is { } asked)
                {
                    priority = true;
                    return asked;
                }
            }
        }

        priority = false;
        return remaining.Count > 0 ? remaining[0] : null;
    }

    public SyncJob? StartBackgroundSweep()
    {
        if (!Settings.Load().FetchDocumentsInBackground) return null;

        // Both halves of the sweep go through the card — the API's documents and the portal's.
        if (CourtReachable?.Invoke() == false)
        {
            PortalLog.Write($"השלמה ברקע: לא התחילה — {UnreachableReason}");
            return null;
        }

        SyncJob job;

        // One at a time. Every sync finishing would otherwise start another sweep over the
        // same work, and they would queue behind each other on the card. Guarded rather
        // than checked, because the check and the assignment are two steps and syncs
        // finishing close together would both pass the check.
        lock (_sweepGate)
        {
            if (_sweep is { Status: "running" }) return _sweep;

            // A pass over every case is already fetching lists, and it starts a sweep of its
            // own when it finishes. Starting one now would put two portal drivers on the same
            // card, each waiting out the other's document.
            if (_allCases is { Status: "running" }) return null;

            job = new SyncJob
            {
                Id = Guid.NewGuid().ToString("N")[..12],
                CaseStorageKey = string.Empty,
                Kind = "sweep",
                Stage = "משלים מסמכים ברקע",
            };

            _sweep = job;
        }

        _jobs[job.Id] = job;

        var cancellation = new CancellationTokenSource();
        _cancellations[job.Id] = cancellation;

        _ = Task.Run(() => RunSweepAsync(job, cancellation.Token));
        return job;
    }

    /// <summary>
    /// Runs one case of the pass as an ordinary sync, so it is recorded like one.
    /// </summary>
    /// <remarks>
    /// A real job of its own, registered like any other. That is not bookkeeping: the case
    /// list watches running jobs to know which card to mark as fetching, and a pass whose
    /// cases were invisible to it could only ever say "טרם עודכן" until the whole thing
    /// ended.
    ///
    /// The token is linked rather than passed through, so cancelling the pass stops the case
    /// in flight — while a case that cancels itself, as one that loses the portal does, is
    /// contained by RunAsync and does not end the pass.
    /// </remarks>
    private async Task SyncOneAsync(TrackedCase tracked, CancellationToken passToken, bool listsFresh = false)
    {
        var job = new SyncJob
        {
            Id = Guid.NewGuid().ToString("N")[..12],
            CaseStorageKey = tracked.StorageKey,
        };

        _jobs[job.Id] = job;

        var cancellation = CancellationTokenSource.CreateLinkedTokenSource(passToken);
        _cancellations[job.Id] = cancellation;

        // Matched by the decrement in RunAsync's own finally. Without it the counter drifts
        // negative and the document sweep stops standing aside for interactive work.
        Interlocked.Increment(ref _interactiveWaiting);

        // RunAsync catches everything it can fail on and records the outcome against the
        // case, so there is deliberately no catch here: anything that got past it is a bug
        // in this class, and swallowing it a second time would hide it.
        await RunAsync(job, force: true, cancellation.Token, listsFresh).ConfigureAwait(false);
    }

    /// <summary>
    /// Stops the document sweep, if one is running, so a case pass can have the card.
    /// </summary>
    /// <remarks>
    /// Cancelling rather than waiting: a sweep holds the card for about seventy seconds per
    /// document and may have twenty of them left, and a case pass queued behind that is a
    /// first run that appears to do nothing for half an hour. Nothing is lost — the sweep
    /// keeps what it already fetched and is started again when the pass ends.
    /// </remarks>
    /// <summary>
    /// Holds the portal for work that walks several screens and must not be interleaved — a scan of
    /// every identity. Every sync and document fetch waits until the returned handle is disposed.
    /// </summary>
    /// <remarks>
    /// The browser serialises single navigations, not flows. A scan switches identity, reads that
    /// identity's list, and switches again; a sync running beside it does the same for its own
    /// case. Seen live on 13.9: the sync switched the identity under the scan, the scan could not
    /// select the next identity — "לא ניתן היה לבחור את הזהות" — and the sync, reading its list
    /// mid-switch, saved it as empty. A background sweep is cancelled outright; it starts again
    /// after the next sync.
    /// </remarks>
    public async Task<IAsyncDisposable> EnterExclusivePortalAsync(CancellationToken cancellationToken)
    {
        Interlocked.Increment(ref _interactiveWaiting);
        CancelBackgroundSweep();

        try
        {
            await _oneAtATime.WaitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            Interlocked.Decrement(ref _interactiveWaiting);
            throw;
        }

        return new ExclusivePortal(this);
    }

    private sealed class ExclusivePortal(SyncJobs owner) : IAsyncDisposable
    {
        private int _released;

        public ValueTask DisposeAsync()
        {
            if (Interlocked.Exchange(ref _released, 1) == 0)
            {
                owner._oneAtATime.Release();
                Interlocked.Decrement(ref owner._interactiveWaiting);
            }

            return ValueTask.CompletedTask;
        }
    }

    private void CancelBackgroundSweep()
    {
        SyncJob? running;
        lock (_sweepGate) running = _sweep is { Status: "running" } ? _sweep : null;

        if (running is null) return;

        PortalLog.Write($"השלמה ברקע {running.Id}: נעצרת כדי לפנות את הכרטיס לסנכרון התיקים.");
        Cancel(running.Id);
    }

    /// <summary>Waits while the user is waiting on something, and paces the portal.</summary>
    private async Task YieldToInteractiveAsync(TimeSpan pace, CancellationToken cancellationToken)
    {
        await Task.Delay(pace, cancellationToken).ConfigureAwait(false);

        while (Volatile.Read(ref _interactiveWaiting) > 0)
        {
            await Task.Delay(TimeSpan.FromSeconds(2), cancellationToken).ConfigureAwait(false);
        }
    }

    private async Task RunSweepAsync(SyncJob job, CancellationToken cancellationToken)
    {
        var fetched = 0;
        var failed = 0;

        try
        {
            PortalLog.Write($"השלמה ברקע {job.Id}: מתחילה.");

            // Let the sync that triggered this settle, and let its own portal collection
            // be written, before reading what is missing.
            await YieldToInteractiveAsync(TimeSpan.FromSeconds(5), cancellationToken).ConfigureAwait(false);

            // A case whose automatic updating is off is skipped entirely. The sweep is the
            // one part of this application that reaches נט המשפט without anyone asking, so
            // it is the part the switch has to govern first.
            //
            // A case asked for ahead of the rest is taken first, whenever it is asked for (see
            // StartPriority). A case given up half way for one stays in the list and is
            // finished afterwards.
            //
            // Otherwise in the list's own order — favourites first, then newest — not in the
            // order the cases were added, which a scan makes oldest first. The cases a lawyer
            // looks at are the ones at the top of their list.
            var remaining = SweepOrder(cases.All);

            while (NextForSweep(remaining, out var priority) is { } tracked)
            {
                cancellationToken.ThrowIfCancellationRequested();

                var first = priority ? "בקדימות: " : string.Empty;
                if (priority) PortalLog.Write($"השלמה ברקע: תיק {tracked.Display} — בקדימות, לפני שאר התיקים.");

                // ---- the API's documents, which are the real files ----------------------
                job.Stage = $"{first}משלים מסמכים מהממשק — תיק {tracked.Display}";
                job.CurrentItem = tracked.Display;
                job.CaseInProgress = tracked.StorageKey;

                if (ApiInUse) await SweepApiAsync(tracked, cancellationToken).ConfigureAwait(false);

                // ---- then the portal's, which are pictures of documents -----------------
                job.Stage = $"{first}משלים מסמכים מנט המשפט — תיק {tracked.Display}";

                var (done, problems, interrupted) = await SweepPortalAsync(job, tracked, cancellationToken)
                    .ConfigureAwait(false);

                fetched += done;
                failed += problems;

                if (interrupted)
                {
                    PortalLog.Write($"השלמה ברקע: תיק {tracked.Display} — עובר לתיק שהתבקש בקדימות, ויחזור לכאן אחריו.");
                    continue;
                }

                remaining.RemoveAll(c => c.StorageKey == tracked.StorageKey);
                if (done + problems > 0) WriteReadableCopy(tracked);
            }

            job.Status = "done";
            job.Stage = "ההשלמה ברקע הסתיימה";
        }
        catch (OperationCanceledException)
        {
            job.Status = "cancelled";
            job.Stage = "ההשלמה ברקע בוטלה";
        }
        catch (Exception ex)
        {
            // A sweep is an extra, and its failure is never the user's problem to solve.
            // Recorded, not raised.
            job.Status = "failed";
            job.Stage = "ההשלמה ברקע נעצרה";
            job.Error = ex.Message;
            PortalLog.Write($"השלמה ברקע {job.Id}: חריגה — {ex.GetType().Name}: {ex.Message}");
        }
        finally
        {
            job.Completed = fetched;
            job.CaseInProgress = null;
            job.FinishedAt = DateTimeOffset.Now;
            _cancellations.TryRemove(job.Id, out _);
            PortalLog.Write(
                $"השלמה ברקע {job.Id}: {job.Status} — {fetched} מסמכים נוספו, {failed} נכשלו.");
        }
    }

    /// <summary>
    /// Runs the API archive for one case, which downloads whatever it does not already hold.
    /// </summary>
    /// <remarks>
    /// Incremental by construction: court documents do not change once filed, so a case
    /// whose documents are all on disk costs three list calls and no downloads. The lock is
    /// taken for the case rather than per document, because this half is one operation as
    /// far as the archive is concerned.
    /// </remarks>
    /// <param name="refreshLists">
    /// Fetch the case's lists even when nothing is known to be missing.
    ///
    /// False for the sweep that follows a sync, which is filling in documents the lists
    /// already name and would otherwise spend three list calls per case discovering
    /// nothing. True at startup, where refreshing the lists is the entire point — a
    /// decision filed overnight is not in the stored list to be found.
    /// </param>
    private async Task SweepApiAsync(
        TrackedCase tracked, CancellationToken cancellationToken, bool refreshLists = false)
    {
        var caseKey = CaseStore.ToCaseKey(tracked);
        if (caseKey is null) return;

        if (!refreshLists && !NeedsApiSweep(tracked)) return;

        await YieldToInteractiveAsync(BetweenDocuments, cancellationToken).ConfigureAwait(false);
        await _oneAtATime.WaitAsync(cancellationToken).ConfigureAwait(false);

        try
        {
            await CaseArchive.SyncAsync(
                clientFactory(), caseKey, tracked.StorageKey, tracked.Display,
                progress: null, force: false, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (NetHamishpatException ex)
        {
            // The code, not only the sentence. An unrecognised refusal reads as a generic
            // failure without it, and there is then nothing to look up or to add to the
            // catalogue — which is exactly how "התיק חסוי למשתמש" went unidentified while
            // it was quietly failing a sync per case per sweep.
            PortalLog.Write(
                $"השלמה ברקע: תיק {tracked.Display} — הממשק סירב " +
                $"({ex.MessageId}: {ex.MessageDesc ?? ex.Message})");

            // Recorded against the case, so the sweep stops asking a question נט המשפט has
            // already answered, and so the case screen can say why its API-fed lists are
            // empty rather than reporting a case that was never fetched.
            CaseArchive.RecordApiProblem(
                tracked.StorageKey, tracked.Display,
                $"ממשק בתי תוכנה לא מסר את התיק הזה (שגיאה {ex.MessageId}): " +
                $"{(ex.MessageDesc ?? ex.Message).TrimEnd('.', ' ')}.");

            // Deliberately not marked as updated. The sweep fills documents into a case the
            // lists already describe; a refusal here means it fetched nothing, and dating
            // the case for it would be claiming freshness for work that did not happen.
        }
        catch (Exception ex)
        {
            PortalLog.Write($"השלמה ברקע: תיק {tracked.Display} — הממשק נכשל: {ex.Message}");
        }
        finally
        {
            _oneAtATime.Release();
        }
    }

    /// <summary>
    /// Whether this case has anything for the API half of the sweep to do.
    /// </summary>
    /// <remarks>
    /// Asked before syncing rather than after, because the sync is not free: it fetches
    /// three lists whatever else it finds, at roughly twenty-five seconds each, through the
    /// one smart card everything else is queued behind. Running it for every tracked case
    /// every time a sync finished would spend half an hour re-listing cases whose documents
    /// are all already on disk.
    ///
    /// So the question asked here is narrow and answered from disk: does the stored list
    /// name a document the archive does not hold? A case never synced at all answers yes —
    /// it has no list to check, and leaving it out would mean a case added to the tracked
    /// list never filled by itself.
    ///
    /// What this deliberately does not do is look for documents filed since the last sync.
    /// Finding those means fetching the lists, which is the cost being avoided, and it is
    /// what opening the case already does.
    /// </remarks>
    private static bool NeedsApiSweep(TrackedCase tracked)
    {
        var manifest = CaseArchive.Load(tracked.StorageKey, tracked.Display);

        // נט המשפט has already answered "not this case". Asking again costs three list
        // calls through the one smart card and comes back with the same refusal, and with
        // most of a practice held under an association or a firm that is most of the cases
        // — so a sweep spent ten minutes re-collecting refusals before it reached the
        // portal work anyone was waiting for. An explicit sync, and the startup pass,
        // still retry: this only governs the background filler.
        if (manifest.ApiProblem is not null) return false;

        var snapshot = CaseArchive.LoadSnapshot(tracked.StorageKey);
        if (snapshot is null) return true;

        var held = manifest.Documents
            .Where(d => d.LastError is null)
            .Select(d => d.DocumentId)
            .ToHashSet();

        var missing = snapshot.Decisions.Select(d => d.DocumentId)
            .Concat(snapshot.Processes.Select(p => p.DocumentId))
            .Concat(snapshot.Protocols.Select(p => p.DocumentId))
            .OfType<long>()
            .Any(id => !held.Contains(id));

        // A document whose attachments were never asked for — every document archived before
        // attachments were collected. One whose request already failed is left to the next
        // explicit sync: the failure is usually the Bridge service, and a background pass that
        // retried it would re-list the case every time a sync finished.
        return missing || manifest.Documents.Any(d =>
            CaseArchive.NeedsAttachments(d) && d.AttachmentsError is null);
    }

    /// <summary>Fetches every portal document of one case that is not already on disk.</summary>
    /// <returns>
    /// What was fetched and failed, and whether the case was given up half way for one asked
    /// for ahead of it — in which case the sweep comes back to it.
    /// </returns>
    private async Task<(int Fetched, int Failed, bool Interrupted)> SweepPortalAsync(
        SyncJob job, TrackedCase tracked, CancellationToken cancellationToken)
    {
        if (!PortalWanted) return (0, 0, false);

        var portal = portalFactory();
        if (portal is null || !portal.IsReady) return (0, 0, false);

        var snapshot = PortalStore.Load();
        var key = PortalCaseCollector.CoreNumber(tracked.Display);
        if (!snapshot.CaseDetails.TryGetValue(key, out var detail)) return (0, 0, false);

        var fetched = 0;
        var failed = 0;

        foreach (var (folder, table) in PortalFolders(detail))
        {
            cancellationToken.ThrowIfCancellationRequested();

            var source = SourceLabel(folder);

            // Tried once per pass. A document that failed is retried by the next sweep, not by
            // this one coming back to the folder after standing aside — or a document the
            // viewer answers 500 for would be asked for again every time someone pressed sync.
            var attempted = new HashSet<string>(StringComparer.Ordinal);
            var resumed = false;

            while (true)
            {
                var wanted = PendingDocuments(tracked, table, folder)
                    .Where(r => !attempted.Contains(r.Key))
                    .ToList();

                if (wanted.Count == 0) break;

                PortalLog.Write(
                    $"השלמה ברקע: תיק {tracked.Display}, {source} — {wanted.Count} מסמכים חסרים" +
                    (resumed ? " (ממשיכה אחרי שפינתה את הכרטיס)." : "."));

                // Waited for *before* the lock, never under it. See below.
                await YieldToInteractiveAsync(BetweenDocuments, cancellationToken).ConfigureAwait(false);
                await _oneAtATime.WaitAsync(cancellationToken).ConfigureAwait(false);

                // Cancelled by this sweep itself when someone is waiting for the card.
                using var standAside = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                var stoodAside = false;

                try
                {
                    job.Total = wanted.Count;
                    job.Completed = 0;

                    // The lock is taken for the folder rather than per document. Re-entering the
                    // folder is what makes the next row's button exist, so a run interrupted
                    // between two documents would have to walk the whole route again.
                    var problem = await new PortalCaseCollector(portal)
                        { Identity = tracked.PortalIdentity }
                        .FetchDocumentsAsync(
                        tracked.Display, folder, wanted,
                        async (request, result, token) =>
                        {
                            attempted.Add(request.Key);

                            if (result.Problem is null)
                            {
                                CaseArchive.SavePortalDocument(
                                    tracked.StorageKey, tracked.Display, request.Key,
                                    request.Title, source, result.DocumentNumber, result.Pages);

                                fetched++;
                            }
                            else
                            {
                                CaseArchive.RecordPortalDocumentFailure(
                                    tracked.StorageKey, tracked.Display, request.Key,
                                    request.Title, source, result.Problem);

                                failed++;
                            }

                            job.Completed++;
                            job.CurrentItem = request.Title;

                            // Paced — and if anyone is waiting, the folder is given up here and
                            // resumed after them.
                            //
                            // It used to wait for them right here, holding the card lock while it
                            // did, and what they were waiting for was that lock. Seen live on
                            // 17.10: an attachment opened from the case screen during the sweep
                            // queued behind the sweep, the sweep waited for it to finish, and
                            // both — and the public watch behind them — waited for ever with
                            // "עצור סנכרון" on the screen and nothing in the log. A sync pressed
                            // during a sweep did the same.
                            await Task.Delay(BetweenDocuments, token).ConfigureAwait(false);

                            if (Volatile.Read(ref _interactiveWaiting) > 0)
                            {
                                stoodAside = true;
                                standAside.Cancel();
                            }
                        },
                        progress: null,
                        standAside.Token).ConfigureAwait(false);

                    if (problem is not null)
                    {
                        PortalLog.Write(
                            $"השלמה ברקע: תיק {tracked.Display}, {source} — נעצר: {problem}");
                    }
                }
                catch (OperationCanceledException) when (stoodAside && !cancellationToken.IsCancellationRequested)
                {
                    PortalLog.Write(
                        $"השלמה ברקע: תיק {tracked.Display}, {source} — מפנה את הכרטיס לפעולה שממתינה.");
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    PortalLog.Write($"השלמה ברקע: תיק {tracked.Display}, {source} — חריגה: {ex.Message}");
                }
                finally
                {
                    _oneAtATime.Release();
                }

                if (!stoodAside) break;

                // Stood aside for a case asked for first: that case goes next, not this folder.
                if (PriorityWaitingOtherThan(tracked.StorageKey)) return (fetched, failed, true);

                resumed = true;
            }

            if (PriorityWaitingOtherThan(tracked.StorageKey)) return (fetched, failed, true);
        }

        return (fetched, failed, false);
    }

    /// <summary>
    /// The documents of one list that are not already in the archive.
    /// </summary>
    /// <remarks>
    /// A document that failed last time is retried — the usual reason is a screen that did
    /// not load, which is not a permanent state. One already on disk never is: court
    /// documents do not change once filed, and re-fetching one costs a full navigation and
    /// counts against the portal's rate limit for nothing.
    /// </remarks>
    /// <summary>The folder screens whose documents the sweep fetches, in the order it fetches them.</summary>
    private static (PortalCaseCollector.Folder Folder, PortalTable? Table)[] PortalFolders(PortalCaseDetail detail) =>
    [
        (PortalCaseCollector.Folder.Pleas, detail.Pleas),
        (PortalCaseCollector.Folder.Motions, detail.Motions),
        // Filled only when the portal was the protocols' source — every case in a
        // national-identity installation, and a case the API refused in a card
        // one. Their files were never fetched before, in either.
        (PortalCaseCollector.Folder.Protocols, detail.Protocols),
        // The same: only for a case the API refused. Judgments first — a case
        // asked for usually is asked for because of one.
        (PortalCaseCollector.Folder.Verdicts, detail.Verdicts),
        (PortalCaseCollector.Folder.Decisions, detail.Decisions),
    ];

    private static List<PortalCaseCollector.DocumentRequest> PendingDocuments(
        TrackedCase tracked, PortalTable? table, PortalCaseCollector.Folder folder) =>
        [
            .. DocumentRequests(tracked, table, folder, PortalStore.Load())
                .Where(r => !CaseArchive.TryFindPortalDocument(tracked.StorageKey, r.Key, out _, out _)),
        ];

    /// <summary>
    /// Every document a folder screen lists for this case — held or not. What the sweep fetches
    /// is the part of this not yet on disk; what the case list counts is all of it.
    /// </summary>
    private static List<PortalCaseCollector.DocumentRequest> DocumentRequests(
        TrackedCase tracked, PortalTable? table, PortalCaseCollector.Folder folder, PortalSnapshot portal)
    {
        if (table is null) return [];

        var wanted = new List<PortalCaseCollector.DocumentRequest>();

        // A decision given on a motion is fetched once, from the motion — not again here
        // under a second key and a second file name.
        var underMotions = folder == PortalCaseCollector.Folder.Decisions
            ? PortalDecisions.AlsoUnderMotions(table, portal.CaseDetails
                .GetValueOrDefault(PortalCaseCollector.CoreNumber(tracked.Display))?.Motions)
            : [];

        foreach (var row in table.Rows)
        {
            var open = row.Actions.Values.FirstOrDefault(a => a.Target == DocumentButton);
            if (open is null || string.IsNullOrWhiteSpace(open.Argument)) continue;
            if (underMotions.Contains(open.Argument)) continue;

            wanted.Add(new PortalCaseCollector.DocumentRequest(
                open.Argument, open, PortalMapper.RowTitle(row)));
        }

        // The rows' attachments, after every row's own document: a sweep interrupted half way
        // should have spent its time on the documents first. Each one's postback is the one
        // the screen's own eye button sends, and it is checked against the screen's allow-list
        // all the same — what the store says is data, not permission.
        foreach (var row in table.Rows)
        {
            if (row.Attachments is not { Count: > 0 } attachments) continue;

            var parent = PortalMapper.RowTitle(row);

            foreach (var attachment in attachments)
            {
                if (attachment.Open is not { } open) continue;
                if (!PortalAttachments.IsDocumentButton(folder, open.Target)) continue;

                wanted.Add(new PortalCaseCollector.DocumentRequest(
                    open.Argument, open, AttachmentTitle(attachment, parent)));
            }
        }

        return wanted;
    }

    /// <summary>How an attachment is named on disk and in the log: by what it is attached to.</summary>
    internal static string AttachmentTitle(PortalAttachment attachment, string? parent) =>
        (attachment.Label ?? $"נספח {attachment.Number}") +
        (attachment.Description is { } d ? $" ({d})" : string.Empty) +
        (parent is not null ? $" של {parent}" : string.Empty);

    /// <summary>
    /// The one control this application will press on a portal folder screen.
    ///
    /// The rows also carry buttons for viewing history, parties and details. A sweep runs
    /// unattended against a live court system, so what it may click is a list of one.
    /// </summary>
    private const string DocumentButton = CaseTimeline.DocumentButton;

    /// <summary>
    /// How a finished case sync reports itself.
    /// </summary>
    /// <remarks>
    /// A sync that ran to the end and brought nothing back is not a sync that worked.
    /// Reported as done, it painted "מעודכן מהשרת · הסנכרון הסתיים בשעה 08:08" across the
    /// top of an empty case — the freshness claim this whole layer exists to withhold,
    /// printed by the layer above the one that withheld it. The case's own card read
    /// "לא ניתן לעדכן" at the same moment, so the two contradicted each other on one screen
    /// and the banner was the one a reader sees first.
    ///
    /// Note the middle row of the table: ממשק בתי תוכנה refusing a case is **not** a failed
    /// sync. Most of a practice is held under an association, the API identifies by ת״ז
    /// alone, and נט המשפט serves those cases perfectly well — painting them red is what
    /// sent a live user looking for a fault that was not there.
    /// </remarks>
    /// <param name="api">
    /// What ממשק בתי תוכנה did: answered, refused, or was not asked because this installation
    /// works through national identity. The last is said as what it is — a case the API never
    /// saw is not a case it refused.
    /// </param>
    /// <param name="delivered">Whether either source actually returned this case.</param>
    internal static (string Status, string Stage) CaseSyncEnding(ApiOutcome api, bool delivered) =>
        !delivered ? ("failed", "לא ניתן לעדכן")
        : api switch
        {
            ApiOutcome.Answered => ("done", "הושלם"),
            ApiOutcome.NotUsed => ("done", "הושלם — מנט המשפט (הזדהות לאומית)"),
            _ => ("done", "הושלם — מנט המשפט בלבד"),
        };

    /// <summary>Both refusals in one sentence, so a card can say why without a screen.</summary>
    private static string SourceSummary(NetHamishpatException refused, string? portalProblem) =>
        $"ממשק בתי תוכנה: {(refused.MessageDesc ?? refused.Message).TrimEnd('.', ' ')} " +
        $"(שגיאה {refused.MessageId}). " +
        $"אתר נט המשפט: {(portalProblem ?? "התיק לא נאסף").TrimEnd('.', ' ')}.";

    /// <summary>
    /// Notices what a finished sync brought in, by reading the disk it has just written.
    /// </summary>
    /// <remarks>
    /// Never allowed to fail a sync. The documents are already downloaded and the lists are
    /// already stored by the time this runs; noticing that three of them are new is a
    /// convenience on top of work that has already succeeded, and a convenience that could
    /// report the whole sync as failed would be worse than not having it.
    /// </remarks>
    private static void RecordChanges(TrackedCase tracked)
    {
        try
        {
            var timeline = CaseTimeline.Build(
                tracked.Display,
                CaseArchive.LoadSnapshot(tracked.StorageKey),
                PortalStore.Load().CaseDetails
                    .GetValueOrDefault(PortalCaseCollector.CoreNumber(tracked.Display)),
                CaseArchive.Load(tracked.StorageKey, tracked.Display));

            var arrivals = CaseChangeLog.Record(tracked.StorageKey, timeline, DateTimeOffset.Now);

            if (arrivals.Count > 0)
            {
                PortalLog.Write(
                    $"תיק {tracked.Display}: {arrivals.Count} פריטים חדשים מאז הפעם הקודמת — " +
                    string.Join(" · ", arrivals.Take(5).Select(a => $"{a.KindLabel}: {a.Title}")));
            }
        }
        catch (Exception ex)
        {
            PortalLog.Write($"תיק {tracked.Display}: רישום השינויים נכשל — {ex.Message}");
        }
    }
}
