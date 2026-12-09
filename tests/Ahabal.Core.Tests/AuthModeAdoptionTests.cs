using Ahabal.Core.Storage;
using Ahabal.Server;

using Xunit;

namespace Ahabal.Core.Tests;

/// <summary>
/// Choosing a mode in the wizard takes effect in the same run whenever it still can.
/// </summary>
/// <remarks>
/// A first run has no mode and no engine. Fixing the engine at launch made choosing national
/// identity there a dead end — the next step opens a sign-in window with a browser that would
/// only exist after a restart nobody was told about.
/// </remarks>
// A host reads its starting mode from the settings on disk, which other host tests write.
[Collection("HostBound")]
public class AuthModeAdoptionTests
{
    [Fact]
    public async Task A_run_with_no_engine_yet_takes_the_chosen_mode_at_once()
    {
        var host = new AhabalHost();

        Assert.True(await host.TryAdoptAuthModeAsync(AuthModes.NationalId));
        Assert.Equal(AuthModes.NationalId, host.RunningAuthMode);
    }

    [Fact]
    public async Task A_card_engine_already_running_does_not_become_a_national_identity_one()
    {
        var host = new AhabalHost { Portal = new RecordingBrowser() };

        Assert.False(await host.TryAdoptAuthModeAsync(AuthModes.NationalId));
        Assert.NotEqual(AuthModes.NationalId, host.RunningAuthMode);
    }

    [Fact]
    public async Task Choosing_the_card_over_a_card_engine_needs_no_restart()
    {
        var host = new AhabalHost { Portal = new RecordingBrowser() };

        Assert.True(await host.TryAdoptAuthModeAsync(AuthModes.Card));
    }

    [Fact]
    public async Task A_national_identity_engine_does_not_become_a_card_one()
    {
        var host = new AhabalHost { Portal = new NationalIdBrowser() };

        Assert.False(await host.TryAdoptAuthModeAsync(AuthModes.Card));
    }
}
