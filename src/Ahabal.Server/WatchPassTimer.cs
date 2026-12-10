using Ahabal.Core.Portal;

namespace Ahabal.Server;

/// <summary>
/// Starts a pass over the watched public cases whenever one is due — with or without a card.
/// </summary>
/// <remarks>
/// It used to live inside <see cref="CardMonitor"/>'s minute, which was an accident of where it
/// was written rather than anything it needs: the watched cases are read from the public site
/// with no identity at all. An installation that works through national identity does not run
/// the card monitor, and would have silently stopped checking every watched case.
///
/// The look is once a minute; a pass starts only when <see cref="PublicInterval"/> has passed
/// since the last one. The public site's rate limit has never been measured, and the site
/// publishes decisions 48 hours after signing in any case — so a pass every half hour misses
/// nothing a pass every minute would catch.
/// </remarks>
public sealed class WatchPassTimer : IAsyncDisposable
{
    /// <summary>How often a pass over the watched cases may start.</summary>
    public static readonly TimeSpan PublicInterval = TimeSpan.FromMinutes(30);

    /// <summary>How often it looks.</summary>
    public static readonly TimeSpan TickInterval = TimeSpan.FromMinutes(1);

    private readonly Func<DateTimeOffset, bool> _due;
    private readonly Action _start;
    private readonly TimeSpan _tick;
    private readonly CancellationTokenSource _stop = new();
    private readonly Lock _gate = new();
    private Task? _loop;

    /// <param name="due">Whether a pass should start now.</param>
    /// <param name="start">Starts one.</param>
    /// <param name="tick">How often to look; the tests pass their own.</param>
    public WatchPassTimer(Func<DateTimeOffset, bool> due, Action start, TimeSpan? tick = null)
    {
        _due = due;
        _start = start;
        _tick = tick ?? TickInterval;
    }

    /// <summary>The timer the host runs, wired to the job runner's own schedule.</summary>
    public static WatchPassTimer For(SyncJobs jobs) => new(
        now => jobs.IsWatchPassDue(PublicInterval, now),
        () => jobs.StartWatchPass());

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
            // A moment for the window to come up first. A pass that begins while the application
            // is still painting puts a banner over a screen nobody has seen yet.
            await Task.Delay(TimeSpan.FromSeconds(3), cancellationToken).ConfigureAwait(false);

            using var timer = new PeriodicTimer(_tick);

            do
            {
                Tick(DateTimeOffset.Now);
            }
            while (await timer.WaitForNextTickAsync(cancellationToken).ConfigureAwait(false));
        }
        catch (OperationCanceledException)
        {
        }
    }

    /// <summary>One look. Returns whether a pass was started. Never throws.</summary>
    /// <remarks>
    /// One bad look must not end the watching; the next minute asks again.
    /// </remarks>
    public bool Tick(DateTimeOffset now)
    {
        try
        {
            if (!_due(now)) return false;

            _start();
            return true;
        }
        catch (Exception ex)
        {
            PortalLog.Write($"מעקב ציבורי: הבדיקה המתוזמנת לא התחילה — {ex.Message}");
            return false;
        }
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
}
