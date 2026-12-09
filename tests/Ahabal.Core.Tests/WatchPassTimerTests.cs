using Ahabal.Server;

using Xunit;

namespace Ahabal.Core.Tests;

/// <summary>
/// The watched public cases are checked on their own schedule — whether or not a card exists.
/// </summary>
/// <remarks>
/// The schedule used to live inside the card monitor's minute. An installation working through
/// national identity runs no card monitor, and would have stopped checking every watched case
/// without a word. These pin the schedule as its own thing.
/// </remarks>
[Collection("PortalLogBound")]
public class WatchPassTimerTests
{
    private static readonly DateTimeOffset Now = new(2026, 9, 12, 13, 0, 0, TimeSpan.FromHours(3));

    [Fact]
    public void A_pass_that_is_due_is_started()
    {
        var started = 0;
        var timer = new WatchPassTimer(_ => true, () => started++);

        Assert.True(timer.Tick(Now));
        Assert.Equal(1, started);
    }

    [Fact]
    public void A_pass_that_is_not_due_is_not()
    {
        var started = 0;
        var timer = new WatchPassTimer(_ => false, () => started++);

        Assert.False(timer.Tick(Now));
        Assert.Equal(0, started);
    }

    [Fact]
    public void One_bad_look_does_not_end_the_watching()
    {
        var calls = 0;
        var timer = new WatchPassTimer(
            _ => true,
            () =>
            {
                calls++;
                if (calls == 1) throw new InvalidOperationException("the watch list could not be read");
            });

        Assert.False(timer.Tick(Now));
        Assert.True(timer.Tick(Now.AddMinutes(1)));
        Assert.Equal(2, calls);
    }

    [Fact]
    public void It_asks_about_the_moment_it_is_given()
    {
        DateTimeOffset? asked = null;
        var timer = new WatchPassTimer(now => { asked = now; return false; }, () => { });

        timer.Tick(Now.AddMinutes(7));
        Assert.Equal(Now.AddMinutes(7), asked);
    }
}
