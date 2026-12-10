using Ahabal.Core.Portal;
using Ahabal.Core.Storage;
using Ahabal.Server;

using Xunit;

namespace Ahabal.Core.Tests;

/// <summary>
/// The sign-in button's half on the server: one window at a time, and "signed in" only when the
/// window came back to a place that has been verified.
/// </summary>
public class NationalIdSignInTests
{
    private const string CardHome = "https://secure.court.gov.il/Ngcs.Web.Secured/HomePage.aspx";
    private static readonly string[] Verified = ["https://secure.court.gov.il/Ngcs.Web.Secured/"];

    private static NationalIdSignInOutcome Landed(string url = CardHome, bool? selector = true) =>
        new(true, url, "נט המשפט", selector, 3, [url], null);

    private static NationalIdSignInOutcome Closed() =>
        new(false, null, null, null, null, [], "החלון נסגר לפני שהכניסה הסתיימה.");

    [Fact]
    public void Without_a_window_to_open_nothing_starts()
    {
        var host = new AhabalHost();

        Assert.False(host.BeginSignIn());
        Assert.False(host.SigningIn);
    }

    [Fact]
    public async Task One_window_at_a_time()
    {
        var release = new TaskCompletionSource<NationalIdSignInOutcome>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var opened = 0;

        var host = new AhabalHost
        {
            ShowSignIn = (_, _) =>
            {
                Interlocked.Increment(ref opened);
                return release.Task;
            },
        };

        Assert.True(host.BeginSignIn(verifiedRoots: Verified));
        Assert.True(host.SigningIn);

        // A second press while the window is open does not open another.
        Assert.False(host.BeginSignIn(verifiedRoots: Verified));

        release.SetResult(Landed());
        await host.SignInCompletion;

        Assert.False(host.SigningIn);
        Assert.Equal(1, opened);
    }

    [Fact]
    public async Task A_window_that_lands_on_a_verified_root_with_the_selector_is_signed_in()
    {
        var host = new AhabalHost { ShowSignIn = (_, _) => Task.FromResult(Landed()) };
        NationalIdSessionStatus? told = null;

        Assert.True(host.BeginSignIn(s => told = s, Verified));
        await host.SignInCompletion;

        Assert.True(host.NationalIdSession?.SignedIn);
        Assert.Equal(host.NationalIdSession, told);
        Assert.Equal("https://secure.court.gov.il/Ngcs.Web.Secured/", told!.LandingRoot);
    }

    [Fact]
    public async Task While_no_root_is_verified_a_completed_window_is_recorded_and_still_not_signed_in()
    {
        // The state the application ships in until the first live sign-in has been read.
        var host = new AhabalHost { ShowSignIn = (_, _) => Task.FromResult(Landed()) };

        host.BeginSignIn(verifiedRoots: []);
        await host.SignInCompletion;

        Assert.False(host.NationalIdSession!.SignedIn);
        Assert.Equal(nameof(PortalSessionState.Unknown), host.NationalIdSession.State);
    }

    [Fact]
    public async Task A_window_that_would_not_open_says_why_and_frees_the_button()
    {
        var host = new AhabalHost
        {
            ShowSignIn = (_, _) => throw new InvalidOperationException("אין חלון"),
        };

        host.BeginSignIn(verifiedRoots: Verified);
        await host.SignInCompletion;

        Assert.False(host.SigningIn);
        Assert.False(host.NationalIdSession!.SignedIn);
        Assert.Contains("אין חלון", host.NationalIdSession.Reason);
    }

    [Fact]
    public async Task Closing_the_window_over_a_working_session_does_not_end_it()
    {
        var next = Landed();
        var host = new AhabalHost { ShowSignIn = (_, _) => Task.FromResult(next) };

        host.BeginSignIn(verifiedRoots: Verified);
        await host.SignInCompletion;
        Assert.True(host.NationalIdSession!.SignedIn);

        next = Closed();
        host.BeginSignIn(verifiedRoots: Verified);
        await host.SignInCompletion;

        Assert.True(host.NationalIdSession!.SignedIn);
    }

    [Fact]
    public void Only_a_signed_in_status_marks_setup_as_done()
    {
        var at = new DateTimeOffset(2026, 9, 13, 9, 0, 0, TimeSpan.FromHours(3));
        var settings = new Settings { AuthMode = AuthModes.NationalId };

        Assert.False(AuthState.Stamp(
            settings, new NationalIdSessionStatus("Unknown", "לא ידוע", null, at, SignedIn: false)));
        Assert.Null(settings.NationalIdSignedInAt);
        Assert.False(AuthState.SetupComplete(settings));

        Assert.True(AuthState.Stamp(
            settings, new NationalIdSessionStatus("SignedIn", "מחובר", Verified[0], at, SignedIn: true)));
        Assert.Equal(at, settings.NationalIdSignedInAt);
        Assert.True(AuthState.SetupComplete(settings));
    }

    [Fact]
    public void A_status_is_signed_in_only_when_the_window_also_completed()
    {
        var at = DateTimeOffset.Now;
        var signedIn = nameof(PortalSessionState.SignedIn);

        Assert.True(AuthState.SessionFrom(new NationalIdDiscovery(at, true, signedIn, "", null, null, null, true, 1, [])).SignedIn);
        Assert.False(AuthState.SessionFrom(new NationalIdDiscovery(at, false, signedIn, "", null, null, null, true, 1, [])).SignedIn);
        Assert.False(AuthState.SessionFrom(new NationalIdDiscovery(at, true, "Unknown", "", null, null, null, true, 1, [])).SignedIn);
    }
}
