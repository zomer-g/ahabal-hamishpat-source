using System.Text.Json;

using Ahabal.Core.Models;
using Ahabal.Core.Storage;

using Xunit;

namespace Ahabal.Core.Tests;

/// <summary>
/// The per-case switch: whether a case updates by itself.
///
/// The dangerous version of this feature is the one where a case quietly stops updating.
/// A lawyer does not notice a case that fails to change — that is what it looks like when
/// nothing has happened in it — so the default has to be on, an upgrade must not turn it
/// off, and the switch must never govern an update someone actually asked for.
/// </summary>
public class CaseSyncSwitchTests
{
    private static string AKey() => $"switch-{Guid.NewGuid():N}";

    [Fact]
    public void A_new_case_updates_by_itself()
    {
        var store = new CaseStore();
        var key = new CaseKey.New(91001, 3, 2026);

        Assert.True(store.Add(key).SyncEnabled);
    }

    [Fact]
    public void A_case_saved_before_the_switch_existed_still_updates()
    {
        // Every case on every machine that upgrades to this build was written without the
        // property. If the absent value deserialised to false, the upgrade would silently
        // stop updating an entire practice, and the symptom — cases that never change —
        // is indistinguishable from a quiet week.
        const string before = """
            [{"StorageKey":"91002-03-2026","Display":"91002-03-26","Number":91002,
              "Month":3,"Year":2026,"AddedAt":"2026-08-01T09:00:00+03:00"}]
            """;

        var restored = JsonSerializer.Deserialize<List<TrackedCase>>(before);

        Assert.NotNull(restored);
        Assert.True(Assert.Single(restored!).SyncEnabled);
    }

    [Fact]
    public void The_switch_survives_a_reload_in_both_directions()
    {
        var store = new CaseStore();
        var key = new CaseKey.New(91003, 3, 2026);
        store.Add(key);

        Assert.True(store.SetSyncEnabled(key.StorageKey, false));
        Assert.False(new CaseStore().Find(key.StorageKey)!.SyncEnabled);

        Assert.True(store.SetSyncEnabled(key.StorageKey, true));
        Assert.True(new CaseStore().Find(key.StorageKey)!.SyncEnabled);
    }

    [Fact]
    public void Setting_it_on_a_case_that_is_not_tracked_reports_that_rather_than_succeeding()
    {
        Assert.False(new CaseStore().SetSyncEnabled(AKey(), false));
    }

    [Fact]
    public void Turning_it_off_changes_nothing_else_about_the_case()
    {
        // Notably not the identity: a case is in exactly one identity's list, and losing
        // that is what makes a real case report itself missing.
        var store = new CaseStore();
        var key = new CaseKey.New(91004, 3, 2026);
        store.Add(key, nickname: "כינוי", identity: "1", identityLabel: "עו\"ד");

        store.SetSyncEnabled(key.StorageKey, false);

        var after = new CaseStore().Find(key.StorageKey)!;

        Assert.Equal("כינוי", after.Nickname);
        Assert.Equal("1", after.PortalIdentity);
        Assert.Equal("עו\"ד", after.PortalIdentityLabel);
        Assert.False(after.SyncEnabled);
    }
}
