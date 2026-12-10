using Ahabal.Core.Models;
using Ahabal.Core.Storage;

using Xunit;

namespace Ahabal.Core.Tests;

/// <summary>
/// The encrypted local store. These files outlive the shape of the code that reads them,
/// so the tests here are about surviving that rather than about round-tripping.
/// </summary>
public class ProtectedStoreTests : IDisposable
{
    private readonly string _directory =
        Path.Combine(Path.GetTempPath(), $"ahabal-store-{Guid.NewGuid():N}");

    public ProtectedStoreTests() => Directory.CreateDirectory(_directory);

    public void Dispose()
    {
        if (Directory.Exists(_directory)) Directory.Delete(_directory, recursive: true);
        GC.SuppressFinalize(this);
    }

    private string Path_(string name) => System.IO.Path.Combine(_directory, name);

    [Fact]
    public void Round_trips_a_snapshot()
    {
        var path = Path_("case.dat");
        ProtectedStore.Write(path, new CaseSnapshot
        {
            CaseDisplay = "12345-05-26",
            SyncedAt = DateTimeOffset.Now,
            Decisions = [new Decision { DecisionId = 1, Name = "החלטה" }],
        });

        var read = ProtectedStore.Read<CaseSnapshot>(path);

        Assert.NotNull(read);
        Assert.Equal("12345-05-26", read!.CaseDisplay);
        Assert.True(read.HasData);
        Assert.Single(read.Decisions);
        Assert.Equal("החלטה", read.Decisions[0].Name);
    }

    [Fact]
    public void Reads_a_file_written_with_camelCase_property_names()
    {
        // The regression this exists for. An earlier build wrote the snapshot as an
        // anonymous object, which produced camelCase at the top level while the nested
        // records kept their declared PascalCase. A case-sensitive reader matched nothing,
        // handed back a CaseSnapshot with every property null, and the app told the user a
        // case synced minutes earlier had "never been synced" — with the data sitting
        // right there on disk.
        var path = Path_("legacy.dat");
        ProtectedStore.Write(path, new
        {
            caseDisplay = "80001-05-26",
            syncedAt = DateTimeOffset.Parse("2026-08-19T13:33:55+03:00"),
            decisions = new[] { new Decision { DecisionId = 167528404, Name = "החלטה" } },
            processes = Array.Empty<ProcessEntity>(),
            protocols = Array.Empty<Protocol>(),
        });

        var read = ProtectedStore.Read<CaseSnapshot>(path);

        Assert.NotNull(read);
        Assert.Equal("80001-05-26", read!.CaseDisplay);
        Assert.True(read.HasData);
        Assert.Single(read.Decisions);
        Assert.Equal(167528404, read.Decisions[0].DecisionId);
    }

    [Fact]
    public void Missing_file_reads_as_null_rather_than_throwing()
    {
        // A first launch has no files at all; that is a normal state, not an error.
        Assert.Null(ProtectedStore.Read<CaseSnapshot>(Path_("absent.dat")));
    }

    [Fact]
    public void Corrupt_file_reads_as_null_rather_than_throwing()
    {
        // Written by another Windows account, or truncated by a crash. Returning null
        // restarts from defaults instead of blocking the user on a file they cannot fix.
        var path = Path_("corrupt.dat");
        File.WriteAllBytes(path, [1, 2, 3, 4, 5]);

        Assert.Null(ProtectedStore.Read<CaseSnapshot>(path));
    }

    [Fact]
    public void A_crash_mid_write_cannot_leave_an_unreadable_file()
    {
        // Write goes to a temp file and moves into place, so an interrupted write leaves
        // the previous good copy rather than a half-encrypted one.
        var path = Path_("atomic.dat");
        ProtectedStore.Write(path, new CaseSnapshot { CaseDisplay = "first", SyncedAt = DateTimeOffset.Now });
        ProtectedStore.Write(path, new CaseSnapshot { CaseDisplay = "second", SyncedAt = DateTimeOffset.Now });

        Assert.Equal("second", ProtectedStore.Read<CaseSnapshot>(path)!.CaseDisplay);
        Assert.False(File.Exists(path + ".tmp"), "temp file was left behind");
    }
    [Fact]
    public void An_unreadable_file_survives_the_save_that_follows_it()
    {
        // Every caller treats a failed read as "empty" and saves over it. The bytes that
        // failed to decrypt today may decrypt tomorrow, on the account that wrote them.
        // docs/SECURITY-AUDIT.md, S12; docs/STATUS.md §7.
        var path = Path_("cases.json");
        var original = new byte[] { 1, 2, 3, 4, 5, 6, 7, 8 };
        File.WriteAllBytes(path, original);

        Assert.Null(ProtectedStore.Read<CaseSnapshot>(path));
        ProtectedStore.Write(path, new CaseSnapshot { CaseDisplay = "12345-05-26" });

        var kept = Directory.GetFiles(_directory, "cases.json.unreadable-*");
        Assert.Single(kept);
        Assert.Equal(original, File.ReadAllBytes(kept[0]));
        Assert.Equal("12345-05-26", ProtectedStore.Read<CaseSnapshot>(path)!.CaseDisplay);
    }

    [Fact]
    public void A_file_read_many_times_is_kept_once()
    {
        var path = Path_("manifest.dat");
        File.WriteAllBytes(path, [9, 9, 9]);

        for (var i = 0; i < 5; i++) Assert.Null(ProtectedStore.Read<CaseSnapshot>(path));

        Assert.Single(Directory.GetFiles(_directory, "manifest.dat.unreadable-*"));
    }
}
