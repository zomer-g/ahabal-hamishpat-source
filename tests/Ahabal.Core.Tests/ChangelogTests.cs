using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

using Xunit;

namespace Ahabal.Core.Tests;

/// <summary>
/// The change history every release is written into — and the rule that makes it worth reading.
/// </summary>
/// <remarks>
/// CLAUDE.md requires an entry for every version, and scripts/release.ps1 refuses to publish
/// without one. This is the same rule checked where it cannot be skipped: a version bumped in
/// Directory.Build.props with no entry fails the test run long before anyone reaches the
/// release script.
/// </remarks>
public class ChangelogTests
{
    private static readonly string RepoRoot = FindRepoRoot();

    private static string FindRepoRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "Ahabal.slnx"))) return dir.FullName;
        }

        throw new InvalidOperationException("Ahabal.slnx not found above the test output.");
    }

    private static JsonElement[] Releases()
    {
        var path = Path.Combine(RepoRoot, "web", "src", "changelog", "changelog.json");
        using var document = JsonDocument.Parse(File.ReadAllText(path));

        Assert.Equal(1, document.RootElement.GetProperty("schema").GetInt32());

        return [.. document.RootElement.GetProperty("releases").EnumerateArray().Select(e => e.Clone())];
    }

    private static string BuildVersion()
    {
        var props = File.ReadAllText(Path.Combine(RepoRoot, "Directory.Build.props"));
        var match = Regex.Match(props, @"<Version>([^<]+)</Version>");

        Assert.True(match.Success, "Directory.Build.props carries no <Version>.");
        return match.Groups[1].Value.Trim();
    }

    [Fact]
    public void The_version_being_built_has_an_entry_and_it_is_the_newest()
    {
        // Newest first, so the entry for the version being built is the one at the top. A
        // version bumped without one — or written below an older one — fails here.
        var releases = Releases();

        Assert.NotEmpty(releases);
        Assert.Equal(BuildVersion(), releases[0].GetProperty("version").GetString());
    }

    [Fact]
    public void The_version_being_built_says_the_public_download_page_was_read_for_it()
    {
        // CLAUDE.md: every release updates docs/RELEASES-README.md — the page a new user downloads
        // from — or marks it read and still right. release.ps1 refuses without the mark; this
        // catches the missing mark when the version is bumped, not when publishing.
        var newest = Releases()[0];

        Assert.True(
            newest.TryGetProperty("releasesReadme", out var mark),
            $"The entry for {newest.GetProperty("version").GetString()} has no \"releasesReadme\".");
        Assert.Contains(mark.GetString(), new[] { "updated", "reviewed" });
        Assert.True(File.Exists(Path.Combine(RepoRoot, "docs", "RELEASES-README.md")));
    }

    [Fact]
    public void A_version_brings_something_new_exactly_when_one_of_its_items_is_new()
    {
        // "fixes" is a promise that nothing changed in how the program is used. One feature
        // hidden under it is how an update the lawyer skipped reading turns out to matter.
        foreach (var release in Releases())
        {
            var version = release.GetProperty("version").GetString();
            var items = release.GetProperty("items").EnumerateArray().ToList();

            Assert.True(items.Count > 0, $"{version} lists no changes.");

            var types = items.Select(i => i.GetProperty("type").GetString()).ToList();
            Assert.All(types, t => Assert.Contains(t, new[] { "fix", "feature" }));

            var expected = types.Contains("feature") ? "features" : "fixes";
            Assert.Equal(expected, release.GetProperty("kind").GetString());
        }
    }

    [Fact]
    public void Every_entry_is_dated_summarised_and_worded()
    {
        foreach (var release in Releases())
        {
            var version = release.GetProperty("version").GetString();

            Assert.True(
                DateOnly.TryParseExact(
                    release.GetProperty("date").GetString(), "yyyy-MM-dd",
                    CultureInfo.InvariantCulture, DateTimeStyles.None, out _),
                $"{version} has no yyyy-MM-dd date.");

            Assert.False(string.IsNullOrWhiteSpace(release.GetProperty("summary").GetString()),
                $"{version} has no summary.");

            Assert.All(release.GetProperty("items").EnumerateArray(),
                i => Assert.False(string.IsNullOrWhiteSpace(i.GetProperty("text").GetString())));
        }
    }

    [Fact]
    public void Versions_are_unique_and_run_newest_to_oldest()
    {
        var versions = Releases()
            .Select(r => Version.Parse(r.GetProperty("version").GetString()!))
            .ToList();

        for (var i = 1; i < versions.Count; i++)
        {
            Assert.True(versions[i - 1] > versions[i],
                $"{versions[i - 1]} should be newer than the {versions[i]} below it.");
        }
    }
}
