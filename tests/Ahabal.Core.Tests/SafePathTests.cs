using System.Net;
using System.Net.Http.Json;

using Ahabal.Core.Storage;
using Ahabal.Server;

using Xunit;

namespace Ahabal.Core.Tests;

/// <summary>
/// A name from outside becomes part of a path only if it is one ordinary name.
/// </summary>
/// <remarks>
/// docs/SECURITY-AUDIT.md, S3 and S4. The archive key used to be cleaned of the characters
/// Windows forbids, and "..:" came out of that as "..": one request deleted the folder above
/// the archive. These run on Linux too, where the platform's own list of forbidden
/// characters is two long — which is why SafePath spells out Windows' list itself.
/// </remarks>
public sealed class SafePathTests
{
    [Theory]
    [InlineData("12345-05-2026")]
    [InlineData("id-987654321")]
    [InlineData("old-1-2-2001-55")]
    [InlineData("0b6f3c1e-1b7a-4d9e-9f43-6a1d2e3f4a5b")]
    [InlineData("החלטה 1.pdf")]
    public void Ordinary_names_pass(string name) => Assert.True(SafePath.IsSafeSegment(name));

    [Theory]
    [InlineData("")]
    [InlineData(".")]
    [InlineData("..")]
    [InlineData("..:")]
    [InlineData("..*")]
    [InlineData("...")]
    [InlineData("x.")]
    [InlineData("x ")]
    [InlineData(" x")]
    [InlineData("a/b")]
    [InlineData("a\\b")]
    [InlineData("C:")]
    [InlineData("C:\\Windows")]
    [InlineData("\\\\server\\share")]
    [InlineData("file.txt:stream")]
    [InlineData("CON")]
    [InlineData("nul.txt")]
    [InlineData("COM1")]
    [InlineData("a\u0001b")]
    [InlineData("*")]
    [InlineData("|")]
    public void Anything_else_is_refused(string name)
    {
        Assert.False(SafePath.IsSafeSegment(name));
        Assert.Throws<UnsafePathException>(() => SafePath.Within(Path.GetTempPath(), name));
    }

    [Fact]
    public void A_joined_path_stays_inside_its_root()
    {
        var root = Path.Combine(Path.GetTempPath(), "safe-root");

        var path = SafePath.Within(root, "case", "file.pdf");

        Assert.StartsWith(Path.GetFullPath(root) + Path.DirectorySeparatorChar, path);
    }

    [Theory]
    [InlineData("C:\\Users\\x\\AppData\\Roaming\\Microsoft\\Windows\\Start Menu\\Programs\\Startup\\a.bat", "a.bat")]
    [InlineData("..\\..\\evil.exe", "evil.exe")]
    [InlineData("../../evil.exe", "evil.exe")]
    [InlineData("נספח \"א\".pdf", "נספח א.pdf")]
    [InlineData("..", "קובץ")]
    [InlineData("CON", "קובץ")]
    [InlineData("", "קובץ")]
    public void A_name_shown_back_to_a_person_is_cleaned_to_a_bare_name(string name, string expected) =>
        Assert.Equal(expected, SafePath.CleanFileName(name, "קובץ"));

    [Theory]
    [InlineData("..")]
    [InlineData("..:")]
    [InlineData("*")]
    public void The_archive_refuses_a_key_that_is_not_a_case(string key)
    {
        Assert.Throws<UnsafePathException>(() => CaseArchive.DirectoryFor(key));
        Assert.Throws<UnsafePathException>(() => CaseArchive.Delete(key));
        Assert.Throws<UnsafePathException>(() => DraftFileStore.DirectoryFor(key));
    }

    [Fact]
    public void The_package_never_writes_outside_its_folder()
    {
        var draftId = Guid.NewGuid().ToString();
        var directory = DraftFileStore.DirectoryFor(draftId);
        Directory.CreateDirectory(directory);
        File.WriteAllText(Path.Combine(directory, "0123456789ab.bat"), "echo pwned");

        var outside = Path.Combine(AppPaths.Root, $"escaped-{Guid.NewGuid():N}.bat");
        var draft = new SubmissionDraft
        {
            Id = draftId,
            CaseDisplay = "..\\..\\x",
            Files =
            [
                new DraftFile { Id = "0123456789ab", OriginalName = outside, SizeBytes = 10, AddedAt = DateTimeOffset.Now },
            ],
        };

        var package = SubmissionPackager.Build(draft);

        Assert.False(File.Exists(outside));
        var submissions = Path.GetFullPath(Path.Combine(AppPaths.Root, "submissions")) + Path.DirectorySeparatorChar;
        Assert.StartsWith(submissions, Path.GetFullPath(package.Directory));
        Assert.Contains(Path.GetFileName(outside), package.Files);
        Assert.True(File.Exists(Path.Combine(package.Directory, Path.GetFileName(outside))));
    }

    [Fact]
    public void A_file_id_that_is_not_ours_finds_nothing()
    {
        var draftId = Guid.NewGuid().ToString();
        Directory.CreateDirectory(DraftFileStore.DirectoryFor(draftId));

        var file = new DraftFile { Id = "..\\..\\*", OriginalName = "x", SizeBytes = 0, AddedAt = DateTimeOffset.Now };

        Assert.Null(DraftFileStore.PathFor(draftId, file));
    }
}

/// <summary>The same refusals, as the API answers them.</summary>
[Collection(HostBound.Name)]
public sealed class PathRefusalApiTests : IAsyncLifetime
{
    private AhabalHost _host = null!;
    private HttpClient _client = null!;

    public async Task InitializeAsync()
    {
        _host = new AhabalHost { UseFixtures = true, FixtureDirectory = Fixtures.Directory };

        var webRoot = Path.Combine(Path.GetTempPath(), $"ahabal-web-{Guid.NewGuid():N}");
        Directory.CreateDirectory(webRoot);
        await File.WriteAllTextAsync(Path.Combine(webRoot, "index.html"), "<!doctype html><title>t</title>");

        var startup = await _host.StartAsync(webRoot);
        _client = new HttpClient { BaseAddress = new Uri(startup.BaseUrl) };
        _client.DefaultRequestHeaders.Add(LoopbackGuard.TokenHeader, startup.Token);
    }

    public async Task DisposeAsync()
    {
        _client.Dispose();
        await _host.DisposeAsync();
    }

    [Theory]
    [InlineData("..%3A")]
    [InlineData("%2A")]
    [InlineData("..%7C")]
    public async Task Deleting_an_archive_by_a_key_that_is_not_a_name_is_refused_and_deletes_nothing(string key)
    {
        var canary = Path.Combine(AppPaths.Root, $"canary-{Guid.NewGuid():N}.txt");
        Directory.CreateDirectory(AppPaths.Root);
        File.WriteAllText(canary, "still here");
        var archiveCanary = Path.Combine(CaseArchive.RootDirectory, "12345-05-2026", "keep.txt");
        Directory.CreateDirectory(Path.GetDirectoryName(archiveCanary)!);
        File.WriteAllText(archiveCanary, "still here");

        var response = await _client.DeleteAsync($"/api/cases/{key}/archive");

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.True(File.Exists(canary));
        Assert.True(File.Exists(archiveCanary));
    }

    [Fact]
    public async Task A_draft_sent_back_cannot_replace_its_attached_files()
    {
        var id = Guid.NewGuid().ToString();
        (await _client.PutAsJsonAsync($"/api/submissions/drafts/{id}", new { id, files = Array.Empty<object>() }))
            .EnsureSuccessStatusCode();

        var hostile = new
        {
            id,
            files = new[]
            {
                new { id = "..\\..\\x", originalName = "C:\\Windows\\evil.bat", sizeBytes = 1, addedAt = DateTimeOffset.Now },
            },
        };
        var response = await _client.PutAsJsonAsync($"/api/submissions/drafts/{id}", hostile);
        response.EnsureSuccessStatusCode();

        var saved = await _client.GetFromJsonAsync<System.Text.Json.JsonElement>($"/api/submissions/drafts/{id}");
        Assert.Equal(0, saved.GetProperty("files").GetArrayLength());
    }
}
