using System.Net;

using Ahabal.Core.Portal;
using Ahabal.Core.Storage;
using Ahabal.Core.Transport;
using Ahabal.Server;

using Xunit;

namespace Ahabal.Core.Tests;

/// <summary>
/// The two halves of a case sync, and the one lock they are run under.
/// </summary>
/// <remarks>
/// 18.10: a 503 from ממשק בתי תוכנה failed a sync 6 ms in and released the card lock while
/// the portal half went on driving the browser — and the sweep and a retried sync drove it
/// too. Whatever the API half does, the job must not end before the portal half has.
/// </remarks>
[Collection(HostBound.Name)]
public class SyncHalvesTests
{
    /// <summary>ממשק בתי תוכנה answering every call with 503.</summary>
    private sealed class UnavailableTransport : ISoapTransport
    {
        public Task<Stream> PostAsync(
            string service, string soapAction, ReadOnlyMemory<byte> body,
            CancellationToken cancellationToken = default) =>
            throw new HttpRequestException(
                "Response status code does not indicate success: 503 (Service Unavailable).",
                null, HttpStatusCode.ServiceUnavailable);
    }

    /// <summary>A portal whose every navigation takes a while, and that counts what is in flight.</summary>
    private sealed class SlowBrowser : RecordingBrowser
    {
        private int _inFlight;
        public int InFlight => Volatile.Read(ref _inFlight);
        public int Navigations;

        public override async Task<PortalPage> NavigateAsync(string url, CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref _inFlight);
            Interlocked.Increment(ref Navigations);
            try
            {
                await Task.Delay(400, cancellationToken);
                return await base.NavigateAsync(url, cancellationToken);
            }
            finally
            {
                Interlocked.Decrement(ref _inFlight);
            }
        }
    }

    [SkippableFact]
    public async Task A_failed_api_half_still_waits_for_the_portal_half_and_says_so_in_hebrew()
    {
        var store = new CaseStore();
        if (Core.Models.CaseKey.TryParseNew("14001-10-26", out var key, out _)) store.Add(key!);
        var tracked = store.All.First(c => c.Display.StartsWith("14001", StringComparison.Ordinal));

        var browser = new SlowBrowser();
        var jobs = new SyncJobs(
            () => new NetHamishpatClient(new UnavailableTransport(), new ClientOptions("000000000")),
            store,
            () => browser,
            (_, _) => Task.CompletedTask,
            new WatchStore(),
            () => Task.FromResult<IPortalBrowser?>(null));

        Skip.If(!Settings.Load().CollectFromPortal, "Portal collection is switched off in these settings.");

        var job = jobs.Start(tracked.StorageKey, force: true);

        // While the job runs, watch for the moment it stops claiming to — and check that
        // nothing is still driving the browser at that moment.
        var inFlightAtEnd = -1;
        var ended = await Task.Run(() => SpinWait.SpinUntil(() =>
        {
            if (job.Status == "running") return false;
            inFlightAtEnd = browser.InFlight;
            return true;
        }, TimeSpan.FromSeconds(60)));

        Assert.True(ended, "הסנכרון לא הסתיים.");
        Skip.If(browser.Navigations == 0, "The portal half did not navigate in this environment.");

        Assert.Equal(0, inFlightAtEnd);
        Assert.Equal("failed", job.Status);
        Assert.StartsWith("ממשק בתי תוכנה לא ענה כרגע (HTTP 503)", job.Error);
    }
}
