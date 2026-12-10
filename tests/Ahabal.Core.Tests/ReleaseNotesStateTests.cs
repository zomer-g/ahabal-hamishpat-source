using Ahabal.Core.Updates;

using Xunit;

namespace Ahabal.Core.Tests;

/// <summary>
/// When "what changed in this version" is owed — once after an update, never on a fresh install.
/// </summary>
/// <remarks>
/// The awkward half is the state file written before the note existed: its seen-version is
/// null on every machine, whether that machine has just been updated or has just been
/// installed. The two have to be told apart by something else, and what tells them apart is
/// whether the apply step installed the version now running.
/// </remarks>
public class ReleaseNotesStateTests
{
    private const string Running = "0.3.2";

    [Fact]
    public void An_installation_the_update_channel_just_brought_here_is_owed_the_note()
    {
        var state = new UpdateState { AppliedVersion = Running, ReleaseNotesSeenVersion = null };

        Assert.True(UpdateService.ReleaseNotesPending(state, Running));
        Assert.False(UpdateService.ShouldSettleReleaseNotesSilently(state, Running));
    }

    [Fact]
    public void A_fresh_install_is_not_told_what_changed_since_a_version_it_never_had()
    {
        var state = new UpdateState { AppliedVersion = null, ReleaseNotesSeenVersion = null };

        Assert.False(UpdateService.ReleaseNotesPending(state, Running));
        Assert.True(UpdateService.ShouldSettleReleaseNotesSilently(state, Running));
    }

    [Fact]
    public void A_note_already_shown_for_this_version_is_not_shown_again()
    {
        var state = new UpdateState { AppliedVersion = Running, ReleaseNotesSeenVersion = Running };

        Assert.False(UpdateService.ReleaseNotesPending(state, Running));
        Assert.False(UpdateService.ShouldSettleReleaseNotesSilently(state, Running));
    }

    [Fact]
    public void A_machine_that_has_seen_an_older_note_is_owed_the_new_one_however_it_got_here()
    {
        // By the update channel or by an installer run by hand: either way, what the lawyer
        // saw last is an older version's note, and this one has not been said.
        var byHand = new UpdateState { AppliedVersion = "0.3.1", ReleaseNotesSeenVersion = "0.3.1" };

        Assert.True(UpdateService.ReleaseNotesPending(byHand, Running));
        Assert.False(UpdateService.ShouldSettleReleaseNotesSilently(byHand, Running));
    }
}
