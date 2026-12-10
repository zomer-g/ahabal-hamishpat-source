using Ahabal.Core.Portal;
using Ahabal.Core.Storage;

using Xunit;

namespace Ahabal.Core.Tests;

/// <summary>
/// The diagnostic recording a lawyer switches on in settings and sends to support.
/// </summary>
/// <remarks>
/// Written against what it must never do: write while it is off, and outlive what the screen
/// promises — that it stops on its own. And against what it is for: the portal trail, the one
/// that explains a sync, goes in with everything else.
///
/// Host-bound: the recording is one static, and <see cref="LocalApiTests"/> drives it through
/// the real endpoints. Side by side, the two would stop each other's recordings.
/// </remarks>
[Collection(HostBound.Name)]
public sealed class DiagnosticRecordingTests : IDisposable
{
    public DiagnosticRecordingTests()
    {
        DiagnosticRecording.Stop();
        DiagnosticRecording.ResetForTests();
    }

    public void Dispose()
    {
        DiagnosticRecording.Stop();
        DiagnosticRecording.ResetForTests();
    }

    [Fact]
    public void Off_it_writes_nothing()
    {
        var before = DiagnosticRecording.Files().Count;

        DiagnosticRecording.Write("כרטיס", "שורה שאסור שתיכתב");

        Assert.False(DiagnosticRecording.IsRecording);
        Assert.Equal(before, DiagnosticRecording.Files().Count);
    }

    [Fact]
    public void A_recording_holds_its_header_the_portal_trail_and_its_own_lines_and_ends_when_stopped()
    {
        var info = DiagnosticRecording.Start(["גרסה: בדיקה"]);

        DiagnosticRecording.Write("קוד", "נפתח חלון קוד.");
        PortalLog.Write("סנכרון abc: מתחיל.");

        var file = DiagnosticRecording.Stop();
        DiagnosticRecording.Write("קוד", "אחרי העצירה");

        Assert.Equal(info.File, file);
        var text = File.ReadAllText(file!);

        Assert.Contains("גרסה: בדיקה", text);
        Assert.Contains("[קוד] נפתח חלון קוד.", text);
        Assert.Contains("[יומן] סנכרון abc: מתחיל.", text);
        Assert.Contains("ההקלטה הופסקה", text);
        Assert.DoesNotContain("אחרי העצירה", text);
        Assert.False(DiagnosticRecording.IsRecording);
    }

    [Fact]
    public void A_recording_survives_a_restart_and_ends_on_its_own()
    {
        var info = DiagnosticRecording.Start([]);

        // What a restart does to memory. The state file is what brings it back.
        DiagnosticRecording.ResetForTests();
        Assert.True(DiagnosticRecording.IsRecording);
        Assert.Equal(info.File, DiagnosticRecording.Current!.File);

        Assert.Equal(DiagnosticRecording.Lifetime, info.EndsAt - info.StartedAt);
    }

    [Fact]
    public void Starting_twice_keeps_one_recording()
    {
        var first = DiagnosticRecording.Start([]);
        var second = DiagnosticRecording.Start([]);

        Assert.Equal(first.File, second.File);
    }
}
