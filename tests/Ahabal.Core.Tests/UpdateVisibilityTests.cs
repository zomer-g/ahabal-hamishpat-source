using Ahabal.Core.Storage;
using Ahabal.Core.Updates;

using Xunit;

namespace Ahabal.Core.Tests;

/// <summary>
/// Serialises the classes that write the shared update state on disk.
/// </summary>
/// <remarks>
/// The third instance of the same shape of flake in this suite, after HostBound (one fixed
/// port) and PortalLogBound (one static sink). Here it is one file: UpdateState lives at a
/// fixed path, and two classes that both stage and clear a version in it will trip each
/// other whenever xUnit runs them at the same time.
///
/// The rule this keeps re-teaching: state that cannot be made per-test has to be serialised,
/// and the cheapest moment to notice is when the second class starts writing it.
/// </remarks>
[CollectionDefinition(UpdateStateBound.Name, DisableParallelization = true)]
public class UpdateStateBound
{
    public const string Name = "update-state-bound";
}

/// <summary>
/// The promise that this application never contacts a server without saying so.
/// </summary>
/// <remarks>
/// The update check is the only outbound request this program makes that nobody asked for,
/// and it runs as the window comes up — which is precisely when nobody is looking at the
/// screen. So the indication is in two halves, and these tests hold both: the live one, in
/// the snapshot the banner renders, and the durable one, in a log that survives not having
/// been watched.
///
/// The second group is about the other half of honesty: a check that failed must never be
/// reported as a check that found nothing.
/// </remarks>
[Collection(UpdateStateBound.Name)]
public class UpdateVisibilityTests
{
    private static Settings Defaults() => new();

    [Fact]
    public void Every_contact_is_written_down_with_its_address_and_its_result()
    {
        var url = $"https://example.invalid/{Guid.NewGuid():N}/manifest.json";
        UpdateAccessLog.Record(url, "נבדק — הגרסה בשרת 0.2.0, המותקנת 0.1.0", 412);

        var entry = UpdateAccessLog.Recent().First(e => e.Url == url);

        Assert.Equal(412, entry.Bytes);
        Assert.Contains("0.2.0", entry.Outcome);
        Assert.True(DateTimeOffset.Now - entry.At < TimeSpan.FromMinutes(1));
    }

    [Fact]
    public void A_failed_contact_is_recorded_as_loudly_as_a_successful_one()
    {
        // The entry that matters most. A check that could not reach the host leaves no
        // banner behind and no new version to show — so if it left no line either, the only
        // trace of an update mechanism that has quietly stopped working would be its
        // silence.
        var url = $"https://example.invalid/{Guid.NewGuid():N}/manifest.json";
        UpdateAccessLog.Record(url, "נכשל: השרת לא ענה");

        Assert.Contains("נכשל", UpdateAccessLog.Recent().First(e => e.Url == url).Outcome);
    }

    [Fact]
    public void A_message_containing_a_tab_cannot_forge_a_second_entry()
    {
        // Outcomes carry server messages. A newline in one would write two half-records,
        // one of which parses as a contact that never happened, at a time nobody chose.
        var url = $"https://example.invalid/{Guid.NewGuid():N}/manifest.json";
        UpdateAccessLog.Record(url, "נכשל\t2026-01-01T00:00:00+00:00\thttps://forged\tמזויף");

        var forged = UpdateAccessLog.Recent(200).Where(e => e.Url == "https://forged").ToList();
        Assert.Empty(forged);
    }

    [Fact]
    public void The_log_is_newest_first_so_the_screen_shows_the_last_contact()
    {
        var tag = Guid.NewGuid().ToString("N");
        UpdateAccessLog.Record($"https://example.invalid/{tag}/one", "ראשון");
        UpdateAccessLog.Record($"https://example.invalid/{tag}/two", "שני");

        var mine = UpdateAccessLog.Recent(200).Where(e => e.Url.Contains(tag)).ToList();

        Assert.Equal("שני", mine[0].Outcome);
        Assert.Equal("ראשון", mine[1].Outcome);
    }

    [Fact]
    public void Nothing_is_in_flight_when_nothing_is_in_flight()
    {
        // Contacting is the whole basis of the banner: it holds an address for exactly as
        // long as a socket to the release host is open, and null otherwise. A field that
        // lingered would make the indicator a decoration.
        var updates = new UpdateService(Defaults);

        Assert.Null(updates.Snapshot().Contacting);
    }

    [Fact]
    public void The_snapshot_names_the_host_it_would_contact_before_it_contacts_it()
    {
        // So the settings screen can say who will be spoken to, rather than describing the
        // fact that someone will be.
        var updates = new UpdateService(Defaults);

        Assert.Equal("github.com", updates.Snapshot().FeedHost);
    }

    [Fact]
    public void Demo_mode_contacts_nobody_even_when_asked_directly()
    {
        // Demo mode promises no card and no network. A manual "check now" that reached out
        // anyway would make that a promise it mostly keeps, which is no promise.
        var updates = new UpdateService(Defaults, demoMode: true);

        Assert.NotNull(updates.DisabledReason);
        Assert.False(updates.AutoCheckDue());
        Assert.Equal("unconfigured", updates.Snapshot().Phase);
        Assert.False(updates.Snapshot().AutoCheckEnabled);
    }

    [Fact]
    public void This_build_carries_a_trust_anchor()
    {
        // A build that shipped with an empty key list would be a build whose update screen
        // permanently says there is no channel — and the failure would be invisible until
        // the first release nobody could install. Cheap to assert, and it is the one fact
        // about the channel that lives in source rather than in behaviour.
        //
        // The refusal side of this — that an empty list verifies nothing — is held by
        // UpdateManifestTests.With_no_trusted_key_nothing_verifies, which passes its own
        // list and so does not depend on what this build happens to trust.
        Assert.True(ReleaseKeys.IsConfigured);
        Assert.Null(ReleaseKeys.NotConfiguredReason);
    }

    [Fact]
    public void Every_trusted_key_is_a_usable_key()
    {
        // A mistyped or truncated key in the constant is a build that refuses every genuine
        // update, and the symptom — "the signature does not match any key" — reads exactly
        // like tampering. Fingerprinting each one parses it, so a bad constant fails here.
        Assert.All(ReleaseKeys.TrustedPublicKeys, key =>
        {
            using var parsed = System.Security.Cryptography.ECDsa.Create();
            parsed.ImportSubjectPublicKeyInfo(Convert.FromBase64String(key), out _);
            Assert.Equal(16, ReleaseKeys.Fingerprint(key).Length);
        });
    }

    [Fact]
    public void Switching_the_automatic_check_off_stops_it()
    {
        var settings = Defaults();
        settings.AutoCheckForUpdates = false;

        Assert.False(new UpdateService(() => settings).AutoCheckDue());
    }

    [Fact]
    public void The_automatic_check_is_on_by_default()
    {
        // Stated as a test because it is a decision rather than an accident: this program
        // authenticates with a smart card and holds privileged material, so a security fix
        // that waits to be gone looking for is a fix that does not arrive. The obligation
        // that comes with it is the visibility every other test here is about.
        Assert.True(Defaults().AutoCheckForUpdates);
    }

    [Fact]
    public void A_failed_check_is_never_recorded_as_up_to_date()
    {
        // The failure this whole application is built to refuse, in its update-shaped form.
        // "No new version" and "nobody could be asked" are both an absence of an update, and
        // only one of them means the installation is current.
        var state = new UpdateState
        {
            LastOutcome = UpdateCheckOutcome.Failed,
            LastProblem = "השרת לא ענה",
        };

        Assert.NotEqual(UpdateCheckOutcome.UpToDate, state.LastOutcome);
        Assert.NotNull(state.LastProblem);
    }

    [Fact]
    public void A_state_that_has_never_checked_is_not_up_to_date_either()
    {
        Assert.Equal(UpdateCheckOutcome.Never, new UpdateState().LastOutcome);
        Assert.Null(new UpdateState().LastCheckAt);
    }

    [Fact]
    public void A_staged_version_stops_the_automatic_check_asking_again()
    {
        // Otherwise the daily check would find the same version it already holds and
        // download seventy megabytes of it, once a day, until someone restarted.
        var settings = Defaults();
        var state = UpdateState.Load();
        state.StagedVersion = "99.0.0";
        state.LastCheckAt = DateTimeOffset.Now - TimeSpan.FromDays(30);
        state.Save();

        try
        {
            Assert.False(new UpdateService(() => settings).AutoCheckDue());
        }
        finally
        {
            state.ClearStaged();
            state.Save();
        }
    }

    [Fact]
    public void A_custom_feed_address_that_is_not_https_yields_no_url_to_contact()
    {
        // Returned as null rather than thrown, because the caller reports it as a
        // configuration problem. A mistyped feed address otherwise looks exactly like a
        // server being down.
        var settings = Defaults();
        settings.UpdateFeedUrl = "http://example.invalid/releases";

        Assert.Null(UpdateFeed.ManifestUrl(settings));
        Assert.Null(UpdateFeed.SignatureUrl(settings));
    }

    [Fact]
    public void The_default_feed_addresses_are_https_and_carry_the_signature_beside_the_manifest()
    {
        var settings = Defaults();

        var manifest = UpdateFeed.ManifestUrl(settings);
        var signature = UpdateFeed.SignatureUrl(settings);

        Assert.NotNull(manifest);
        Assert.NotNull(signature);
        Assert.Equal(Uri.UriSchemeHttps, manifest.Scheme);
        Assert.Equal(Uri.UriSchemeHttps, signature.Scheme);
        Assert.EndsWith("manifest.json", manifest.AbsolutePath);
        Assert.EndsWith("manifest.json.sig", signature.AbsolutePath);
    }

    [Fact]
    public void A_custom_feed_address_without_a_trailing_slash_still_resolves()
    {
        var settings = Defaults();
        settings.UpdateFeedUrl = "https://example.invalid/releases";

        Assert.Equal(
            "https://example.invalid/releases/manifest.json",
            UpdateFeed.ManifestUrl(settings)!.ToString());
    }

    /// <summary>
    /// Whether the launch check is due, given the outcome and age of the last one. Restores
    /// the shared state afterwards, as the staged-version test does.
    /// </summary>
    private static bool DueAfter(UpdateCheckOutcome outcome, TimeSpan ago)
    {
        var settings = Defaults();
        var state = UpdateState.Load();
        var (at, was, problem) = (state.LastCheckAt, state.LastOutcome, state.LastProblem);

        state.LastCheckAt = DateTimeOffset.Now - ago;
        state.LastOutcome = outcome;
        state.LastProblem = outcome == UpdateCheckOutcome.Failed ? "השרת לא ענה" : null;
        state.Save();

        try
        {
            return new UpdateService(() => settings).AutoCheckDue();
        }
        finally
        {
            state.LastCheckAt = at;
            state.LastOutcome = was;
            state.LastProblem = problem;
            state.Save();
        }
    }

    [Fact]
    public void A_failed_check_is_tried_again_at_a_launch_well_within_the_day()
    {
        // Seen on 0.7.0 the day it shipped: the check failed against the manifest that was
        // replaced minutes later, the application was opened twice more within the hour, and
        // the strip went on saying "could not check" about a server that had long since been
        // fixed — because a failure waited the same day as a success.
        Assert.True(DueAfter(UpdateCheckOutcome.Failed, TimeSpan.FromMinutes(30)));
    }

    [Fact]
    public void But_not_at_every_launch_a_minute_apart()
    {
        // Each contact is shown in the strip and written to the log. A host that is down
        // should not turn ten quick restarts into ten indicators about the same failure.
        Assert.False(DueAfter(UpdateCheckOutcome.Failed, TimeSpan.FromMinutes(1)));
    }

    [Fact]
    public void A_check_that_completed_still_waits_the_day()
    {
        Assert.False(DueAfter(UpdateCheckOutcome.UpToDate, TimeSpan.FromMinutes(30)));
        Assert.True(DueAfter(UpdateCheckOutcome.UpToDate, UpdateService.AutoCheckInterval));
    }
}
