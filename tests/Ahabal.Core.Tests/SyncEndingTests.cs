using Ahabal.Server;

using Xunit;

namespace Ahabal.Core.Tests;

/// <summary>
/// What a finished sync is allowed to claim.
///
/// This rule has been broken twice, at two different layers, in the same way. First the
/// case itself was marked updated when both sources had refused it — a freshness stamp over
/// an empty case file. That was fixed, and then the *job* went on reporting "done" over the
/// same case, so the banner read "מעודכן מהשרת · הסנכרון הסתיים בשעה 08:08" above a case
/// whose own card said "לא ניתן לעדכן". Two layers, one screen, contradicting each other.
///
/// The distinction the middle rows protect is the one that makes this application worth
/// having: ממשק בתי תוכנה refusing a case is not a failure. Most of a practice is held under
/// an association, the API identifies by ת״ז alone and has no identity picker, and נט המשפט
/// serves those cases perfectly. Painting them red sends a lawyer looking for a fault that
/// is not there.
///
/// And a third outcome now: the API not asked at all, because this installation works through
/// national identity and has no card. That is neither a refusal nor a failure, and saying
/// "the API refused" about a case it never saw would be a sentence about nothing that happened.
/// </summary>
public class SyncEndingTests
{
    [Fact]
    public void Both_sources_answered_is_simply_done()
    {
        var (status, stage) = SyncJobs.CaseSyncEnding(ApiOutcome.Answered, delivered: true);

        Assert.Equal("done", status);
        Assert.Equal("הושלם", stage);
    }

    [Fact]
    public void A_case_only_the_portal_serves_is_done_and_says_which_source()
    {
        // The everyday case, not an edge one.
        var (status, stage) = SyncJobs.CaseSyncEnding(ApiOutcome.Refused, delivered: true);

        Assert.Equal("done", status);
        Assert.Contains("נט המשפט", stage);
    }

    [Fact]
    public void A_case_synced_without_a_card_is_done_and_says_so_rather_than_that_the_api_refused()
    {
        var (status, stage) = SyncJobs.CaseSyncEnding(ApiOutcome.NotUsed, delivered: true);

        Assert.Equal("done", status);
        Assert.Contains("נט המשפט", stage);
        Assert.Contains("הזדהות לאומית", stage);
    }

    [Theory]
    [InlineData(ApiOutcome.Answered)]
    [InlineData(ApiOutcome.Refused)]
    [InlineData(ApiOutcome.NotUsed)]
    public void A_case_nothing_delivered_never_reports_success(ApiOutcome api)
    {
        // The bug, in one line. "done" here is what puts "מעודכן מהשרת" above an empty case —
        // and it outranks whatever else was true of the run, a source that answered included.
        var (status, stage) = SyncJobs.CaseSyncEnding(api, delivered: false);

        Assert.NotEqual("done", status);
        Assert.Equal("לא ניתן לעדכן", stage);
    }
}
