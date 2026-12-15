using Ahabal.Core.Portal;
using Ahabal.Core.Storage;
using Ahabal.Server;

using Xunit;

namespace Ahabal.Core.Tests;

/// <summary>
/// Two background jobs, two slots.
/// </summary>
/// <remarks>
/// Written after a live first run in which not a single case was synced and nothing said so.
///
/// The pass over every case and the document sweep were both held in one field and guarded by
/// one "already running?" check, so whichever started first owned the slot — and the other
/// returned the running job as though it were its own. The wizard creates exactly that
/// collision: finishing the identity scan adds cases, which starts the sweep, and the next
/// screen asks for a sync of every case. The sync saw a job running, handed it back, and the
/// endpoint answered `started: true`.
///
/// The result was forty minutes of the sweep fetching documents for cases whose lists had
/// never been collected, ending "0 מסמכים נוספו", with every card reading "טרם עודכן" —
/// accurately, and with nothing anywhere to explain it. A success stamp over work that never
/// happened, which is the one failure this application exists to refuse.
/// </remarks>
[Collection(HostBound.Name)]
public sealed class SyncJobSlotTests : IDisposable
{
    private readonly string _root =
        Path.Combine(Path.GetTempPath(), "ahabal-slots", Guid.NewGuid().ToString("N"));

    public SyncJobSlotTests()
    {
        Directory.CreateDirectory(_root);

        // Two tracked cases, so a pass over "every case" has something to walk.
        var cases = new CaseStore();
        foreach (var display in new[] { "12345-05-26", "67890-03-26" })
        {
            if (Core.Models.CaseKey.TryParseNew(display, out var key, out _)) cases.Add(key!);
        }
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    private static SyncJobs Jobs() => new(
        () => throw new InvalidOperationException("no client in this test"),
        new CaseStore(),
        () => null,
        (_, _) => Task.CompletedTask,
        new WatchStore(),
        () => Task.FromResult<IPortalBrowser?>(null));

    // Skippable, because it depends on background fetching being switched on — Skip.If
    // throws, and a plain [Fact] would report that as a failure rather than a skip.
    [SkippableFact]
    public void A_document_sweep_does_not_swallow_a_request_to_sync_every_case()
    {
        // The exact sequence the wizard produces, and the whole reason this file exists.
        var jobs = Jobs();

        var sweep = jobs.StartBackgroundSweep();
        Skip.If(sweep is null, "Background fetching is switched off in these settings.");

        var all = jobs.StartStartupSync(force: true);

        Assert.NotNull(all);
        Assert.NotSame(sweep, all);
        Assert.Contains("התיקים", all.Stage);
    }

    [Fact]
    public void Asking_twice_joins_the_pass_already_running_rather_than_starting_a_second()
    {
        // The half the shared slot got right, and which has to survive splitting it: two
        // passes over the same cases would queue behind each other on one smart card.
        var jobs = Jobs();

        var first = jobs.StartStartupSync(force: true);
        var second = jobs.StartStartupSync(force: true);

        Assert.NotNull(first);
        Assert.Same(first, second);
    }

    [Fact]
    public void A_pass_over_every_case_keeps_the_sweep_from_starting_underneath_it()
    {
        // Not a preference about tidiness: both drive the portal through one card lock, and
        // a sweep started mid-pass makes every remaining case wait out a document at a time.
        // The pass starts a sweep itself when it ends, which is the order the work belongs in.
        var jobs = Jobs();

        Assert.NotNull(jobs.StartStartupSync(force: true));
        Assert.Null(jobs.StartBackgroundSweep());
    }

    [SkippableFact]
    public void A_pass_that_ends_starts_the_sweep_it_held_back()
    {
        // The other half of the test above. Every case inside the pass asks for a sweep and
        // is refused, so the pass asking once more at its end is the only route by which the
        // sweep runs at all after it. It did not ask, and for a month of passes the portal's
        // documents were never fetched in the background.
        Skip.If(!Settings.Load().FetchDocumentsInBackground, "Background fetching is switched off in these settings.");

        var jobs = Jobs();
        var all = jobs.StartStartupSync(force: true);
        Assert.NotNull(all);

        var started = SpinWait.SpinUntil(
            () => all.Status != "running" && jobs.All.Any(j => j.Kind == "sweep"),
            TimeSpan.FromSeconds(60));

        Assert.True(started, $"המעבר הסתיים ({all.Status}) בלי להתחיל השלמה ברקע.");
    }

    [SkippableFact]
    public async Task A_job_cancelled_while_waiting_for_the_card_ends_and_stops_counting_as_waiting()
    {
        // 17.10: the wait for the card sat before the job's try, so a job cancelled in the
        // queue never reached its finally. It stayed "running", and the count of interactive
        // work the sweep and the public watch stand aside for never came down.
        var jobs = Jobs();
        var held = await jobs.EnterExclusivePortalAsync(CancellationToken.None);

        var fetch = jobs.StartDocumentFetch(
            "12345-05-2026", "12345-05-26", "12345-05-26", PortalCaseCollector.Folder.Motions,
            new PortalPostback("_ctl0:btnDocument", "1"), "1", "בקשה");

        Assert.True(jobs.Cancel(fetch.Id));
        Assert.True(
            SpinWait.SpinUntil(() => fetch.Status == "cancelled", TimeSpan.FromSeconds(5)),
            $"המשימה נשארה במצב {fetch.Status} אחרי ביטול בתור.");

        await held.DisposeAsync();

        // With the count back at zero, the sweep's own wait for interactive work returns: a
        // sweep started now gets past it and finishes rather than waiting for ever.
        var sweep = jobs.StartBackgroundSweep();
        Skip.If(sweep is null, "Background fetching is switched off in these settings.");
        Assert.True(
            SpinWait.SpinUntil(() => sweep.Status != "running", TimeSpan.FromSeconds(30)),
            "ההשלמה ברקע ממתינה לפעולה שכבר בוטלה.");
    }

    [SkippableFact]
    public void A_case_asked_for_first_is_taken_before_the_rest_and_only_once()
    {
        // 17.10: a case asked for at 01:09 waited behind fifteen documents of another case,
        // because the sweep went through the store's order and nothing else.
        var jobs = Jobs();
        var store = new CaseStore();
        var remaining = store.All.ToList();
        Skip.If(remaining.Count < 2, "Fewer than two tracked cases in this data root.");

        var last = remaining[^1];
        jobs.QueuePriority(last.StorageKey);

        Assert.True(jobs.PriorityWaitingOtherThan(remaining[0].StorageKey));
        Assert.False(jobs.PriorityWaitingOtherThan(last.StorageKey));

        var next = jobs.NextForSweep(remaining, out var priority);
        Assert.Equal(last.StorageKey, next!.StorageKey);
        Assert.True(priority);

        // Taken, so the store's order resumes.
        var after = jobs.NextForSweep(remaining, out priority);
        Assert.Equal(remaining[0].StorageKey, after!.StorageKey);
        Assert.False(priority);
    }

    [Fact]
    public void The_sweep_goes_through_cases_in_the_lists_order_not_the_order_they_were_added()
    {
        // 21.10: after a restart the sweep started from the store's order — oldest added first
        // — and spent its time on another case while the one being looked at waited.
        TrackedCase Case(string display, int number, int month, int year, bool favorite = false, bool on = true) =>
            new() { StorageKey = display, Display = display, Number = number, Month = month, Year = year, Favorite = favorite, SyncEnabled = on };

        var added = new[]
        {
            Case("100-01-22", 100, 1, 22),
            Case("200-05-26", 200, 5, 26),
            Case("300-12-22", 300, 12, 22, favorite: true),
            Case("400-06-26", 400, 6, 2026),
            Case("500-07-26", 500, 7, 26, on: false),
        };

        Assert.Equal(
            ["300-12-22", "400-06-26", "200-05-26", "100-01-22"],
            SyncJobs.SweepOrder(added).Select(c => c.Display));
    }

    [SkippableFact]
    public void A_favourite_is_kept_and_changes_nothing_about_updating()
    {
        var store = new CaseStore();
        var tracked = store.All.FirstOrDefault();
        Skip.If(tracked is null, "No tracked cases in this data root.");

        var enabled = tracked.SyncEnabled;
        try
        {
            Assert.True(store.SetFavorite(tracked.StorageKey, true));

            var reread = new CaseStore().Find(tracked.StorageKey)!;
            Assert.True(reread.Favorite);
            Assert.Equal(enabled, reread.SyncEnabled);
        }
        finally
        {
            store.SetFavorite(tracked.StorageKey, false);
        }

        Assert.False(store.SetFavorite("no-such-case", true));
    }

    [Fact]
    public void A_pass_registers_a_job_per_case_so_the_list_can_see_them()
    {
        // Two things depend on this, and both failed silently before. The case list marks a
        // card as fetching from the running jobs, so cases inside a pass were invisible to
        // it; and outcomes are recorded by the per-case sync, so a pass that never created
        // one never recorded anything — ten cases fetched, ten cards reading "טרם עודכן",
        // and no problem written against any of them.
        var jobs = Jobs();
        var tracked = new CaseStore().All;
        Skip.If(tracked.Count == 0, "No tracked cases in this data root.");

        Assert.NotNull(jobs.StartStartupSync(force: true));

        // The pass runs on its own thread and takes the card lock per case; the first job
        // appears as soon as it reaches the first case.
        var appeared = SpinWait.SpinUntil(
            () => jobs.All.Any(j => !j.IsSweep && j.CaseStorageKey.Length > 0),
            TimeSpan.FromSeconds(10));

        Assert.True(appeared, "המעבר לא רשם משימה לאף תיק.");
    }

    [Fact]
    public void A_pass_reads_the_account_wide_lists_once_and_not_once_per_case()
    {
        // 20.11–15.12: every case of a pass is forced, and force used to re-read the case list
        // and the hearings report for each one — 165 times, about four seconds a case.
        var longAgo = TimeSpan.FromDays(1);

        // The pass's first case: nothing read yet, forced — read them.
        Assert.False(SyncJobs.AccountWideIsFresh(listsFresh: false, force: true, false, longAgo));

        // Every case after it: already read in this pass — forced or not, leave them.
        Assert.True(SyncJobs.AccountWideIsFresh(listsFresh: true, force: true, true, TimeSpan.Zero));

        // A single case the lawyer asked for outside a pass is still forced through.
        Assert.False(SyncJobs.AccountWideIsFresh(listsFresh: false, force: true, true, TimeSpan.Zero));

        // And an unforced sync keeps the old rule: once per process or per half hour.
        Assert.True(SyncJobs.AccountWideIsFresh(false, false, collectedThisSession: true, longAgo));
        Assert.True(SyncJobs.AccountWideIsFresh(false, false, false, TimeSpan.FromMinutes(5)));
        Assert.False(SyncJobs.AccountWideIsFresh(false, false, false, longAgo));
    }

    [Fact]
    public async Task A_case_the_API_refused_is_finished_while_it_is_still_open()
    {
        // 20.11–15.12: the API refused 158 of 169 syncs, and each of those cases was opened a
        // second time, after the sync, only to read its protocols, decisions and judgment.
        var wait = TimeSpan.FromMilliseconds(200);

        // Refused already: read them now.
        var refused = Task.FromException(new Core.Errors.CaseNotPermittedException("5893", "המשתמש אינו מורשה לתיק"));
        Assert.True(await SyncJobs.ApiRefusedAsync(refused, wait, default));

        // Refused a moment later, within the wait: still read now.
        var late = Task.Run(async () =>
        {
            await Task.Delay(50);
            throw new Core.Errors.CaseNotPermittedException("5893", null);
        });
        Assert.True(await SyncJobs.ApiRefusedAsync(late, wait, default));

        // No API in use: the portal is the only source, read them now.
        Assert.True(await SyncJobs.ApiRefusedAsync(null, wait, default));

        // Served: the API has them, in a better form.
        Assert.False(await SyncJobs.ApiRefusedAsync(Task.CompletedTask, wait, default));

        // Still downloading after the wait: not known, so the second opening decides later.
        var slow = new TaskCompletionSource();
        Assert.False(await SyncJobs.ApiRefusedAsync(slow.Task, wait, default));

        // A card that failed is not a refusal of the case.
        var card = Task.FromException(new Core.Errors.CardUnavailableException("הכרטיס הוצא"));
        Assert.False(await SyncJobs.ApiRefusedAsync(card, wait, default));
    }

    [Fact]
    public void The_screens_can_still_find_whichever_is_running()
    {
        // The banner and the case cards read "the background job" by its IsSweep flag rather
        // than by which field holds it, so splitting the fields must not hide either from
        // them — a pass nobody can see is the stale-list bug by another route.
        var jobs = Jobs();

        var all = jobs.StartStartupSync(force: true);
        Assert.NotNull(all);

        Assert.Contains(jobs.All, j => j.IsSweep && j.Status == "running" && j.Id == all.Id);
    }
}
