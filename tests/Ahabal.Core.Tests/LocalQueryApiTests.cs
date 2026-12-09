using System.Net;
using System.Text.Json;

using Ahabal.Core.Models;
using Ahabal.Core.Storage;
using Ahabal.Server;

using Xunit;

namespace Ahabal.Core.Tests;

/// <summary>
/// The local query surface, driven over real HTTP against the real host.
///
/// Two properties are what this API is for, and both are tested here rather than assumed:
/// every field says when it was last true, and nothing it does reaches נט המשפט. A caller
/// building on it will poll it and loop over it, and either property failing silently would
/// make it dangerous — the first by presenting March's answer as today's, the second by
/// turning a loop into a rate-limit ban and a row of PIN prompts.
///
/// In the host-bound collection so it never runs beside another host: the integration
/// surface binds a fixed port, and two hosts reading the same settings would fight over it.
/// </summary>
[Collection(HostBound.Name)]
public sealed class LocalQueryApiTests : IAsyncLifetime
{
    private AhabalHost _host = null!;
    private HttpClient _client = null!;
    private string _webRoot = null!;

    public async Task InitializeAsync()
    {
        _host = new AhabalHost { UseFixtures = true, FixtureDirectory = Fixtures.Directory };

        _webRoot = Path.Combine(Path.GetTempPath(), $"ahabal-local-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_webRoot);
        await File.WriteAllTextAsync(Path.Combine(_webRoot, "index.html"), "<!doctype html><title>t</title>");

        var startup = await _host.StartAsync(_webRoot);

        _client = new HttpClient { BaseAddress = new Uri(startup.BaseUrl) };
        _client.DefaultRequestHeaders.Add(LoopbackGuard.TokenHeader, startup.Token);
    }

    public async Task DisposeAsync()
    {
        _client.Dispose();
        await _host.DisposeAsync();
        try { Directory.Delete(_webRoot, recursive: true); } catch { }
    }

    private async Task<JsonElement> GetAsync(string path)
    {
        var response = await _client.GetAsync(path);
        response.EnsureSuccessStatusCode();
        return JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement;
    }

    /// <summary>
    /// A case in the tracked list, so the queries have something to answer about.
    /// </summary>
    /// <remarks>
    /// A number no other test in this assembly uses. The whole suite shares one throwaway
    /// data directory, so a case another test collects portal data for would arrive here
    /// already carrying a name and a timestamp — and the assertions below are precisely
    /// about a case that has never been collected.
    /// </remarks>
    private static string TrackACase()
    {
        var store = new CaseStore();
        var key = new CaseKey.New(90001, 1, 2026);
        store.Add(key, nickname: "תיק ניסיון");
        return key.Display;
    }

    [Fact]
    public async Task Describes_itself_and_says_it_never_leaves_the_machine()
    {
        var root = await GetAsync("/api/local/v1/");

        Assert.Equal("local", root.GetProperty("readsFrom").GetString());
        Assert.Equal(1, root.GetProperty("version").GetInt32());

        // The note is the contract a caller relies on when deciding to poll this.
        var note = root.GetProperty("note").GetString()!;
        Assert.Contains("אינה פונה לנט המשפט", note);
        Assert.Contains("PIN", note);

        Assert.NotEmpty(root.GetProperty("endpoints").EnumerateArray());
    }

    [Fact]
    public async Task Every_field_of_a_case_carries_its_source_and_its_date()
    {
        var display = TrackACase();

        var root = await GetAsync($"/api/local/v1/cases/{Uri.EscapeDataString(display)}");
        var fields = root.GetProperty("fields");

        Assert.NotEmpty(fields.EnumerateObject());

        foreach (var field in fields.EnumerateObject())
        {
            // The shape is the promise: a caller reading a court's name has to be able to
            // ask how old it is without knowing which endpoint filled it.
            Assert.True(field.Value.TryGetProperty("value", out _), $"{field.Name} has no value");
            Assert.True(field.Value.TryGetProperty("source", out var source), $"{field.Name} has no source");
            Assert.True(field.Value.TryGetProperty("updatedAt", out _), $"{field.Name} has no updatedAt");

            Assert.Contains(source.GetString(), new[] { "api", "portal", "local" });
        }
    }

    [Fact]
    public async Task A_field_never_collected_is_null_rather_than_missing()
    {
        var display = TrackACase();

        var fields = (await GetAsync($"/api/local/v1/cases/{Uri.EscapeDataString(display)}"))
            .GetProperty("fields");

        // Nothing has been collected from the portal in fixture mode, so the case name is
        // unknown. An absent key would read as "this API has no such field", which is a
        // different claim from "nobody has told us yet".
        var caseName = fields.GetProperty("caseName");

        Assert.Equal(JsonValueKind.Null, caseName.GetProperty("value").ValueKind);
        Assert.Equal(JsonValueKind.Null, caseName.GetProperty("updatedAt").ValueKind);
        Assert.Equal("portal", caseName.GetProperty("source").GetString());
    }

    [Fact]
    public async Task What_the_lawyer_set_here_is_sourced_to_here()
    {
        var display = TrackACase();

        var fields = (await GetAsync($"/api/local/v1/cases/{Uri.EscapeDataString(display)}"))
            .GetProperty("fields");

        var nickname = fields.GetProperty("nickname");

        Assert.Equal("תיק ניסיון", nickname.GetProperty("value").GetString());
        // No court system has an opinion on a nickname, and claiming one said it would be
        // the same class of error as inventing a date.
        Assert.Equal("local", nickname.GetProperty("source").GetString());
    }

    [Fact]
    public async Task A_section_says_whether_it_was_ever_collected_and_not_only_how_many()
    {
        var display = TrackACase();

        var sections = (await GetAsync($"/api/local/v1/cases/{Uri.EscapeDataString(display)}"))
            .GetProperty("sections");

        foreach (var section in sections.EnumerateObject())
        {
            Assert.True(section.Value.TryGetProperty("count", out _), $"{section.Name} has no count");
            Assert.True(section.Value.TryGetProperty("updatedAt", out _), $"{section.Name} has no updatedAt");

            // Zero rows collected and nothing ever collected are different answers, and a
            // count cannot tell them apart.
            Assert.True(section.Value.TryGetProperty("collected", out var collected));
            Assert.False(collected.GetBoolean());
        }
    }

    [Fact]
    public async Task Lists_a_cases_documents_from_both_sources_at_once()
    {
        var display = TrackACase();

        var root = await GetAsync($"/api/local/v1/cases/{Uri.EscapeDataString(display)}/documents");

        Assert.Equal(display, root.GetProperty("caseNumber").GetString());
        Assert.True(root.TryGetProperty("updatedAt", out _));
        Assert.Equal(JsonValueKind.Array, root.GetProperty("documents").ValueKind);
    }

    [Fact]
    public async Task Every_list_answers_in_the_same_envelope()
    {
        var display = TrackACase();

        foreach (var list in new[]
                 { "decisions", "processes", "protocols", "sittings", "pleas", "motions" })
        {
            var root = await GetAsync(
                $"/api/local/v1/cases/{Uri.EscapeDataString(display)}/{list}");

            // One shape across every list, so a caller writes the reading code once.
            Assert.Equal(display, root.GetProperty("caseNumber").GetString());
            Assert.True(root.TryGetProperty("count", out _), $"{list} has no count");
            Assert.True(root.TryGetProperty("source", out _), $"{list} has no source");
            Assert.True(root.TryGetProperty("updatedAt", out _), $"{list} has no updatedAt");
            Assert.True(root.TryGetProperty("collected", out _), $"{list} has no collected");
            Assert.Equal(JsonValueKind.Array, root.GetProperty("items").ValueKind);
        }
    }

    [Fact]
    public async Task Accepts_the_case_number_as_a_lawyer_writes_it_and_as_it_is_stored()
    {
        TrackACase();

        // 90001-01-26 is what a lawyer writes; 90001-01-2026 is what this application
        // stores so that 1926 and 2026 cannot collide. Requiring the second would be
        // exposing an implementation detail as an interface.
        foreach (var written in new[] { "90001-01-26", "90001-01-2026" })
        {
            var root = await GetAsync($"/api/local/v1/cases/{Uri.EscapeDataString(written)}");
            Assert.Equal("90001-01-26", root.GetProperty("caseNumber").GetString());
        }
    }

    [Fact]
    public async Task A_case_nobody_tracks_is_told_apart_from_a_case_that_does_not_exist()
    {
        var response = await _client.GetAsync("/api/local/v1/cases/11111-01-26");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);

        var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement;

        // This machine holding nothing is not the same as נט המשפט holding nothing, and a
        // caller must not read the first as the second.
        Assert.Equal("not-tracked", body.GetProperty("reason").GetString());
    }

    [Fact]
    public async Task Lists_every_tracked_case_with_its_freshness()
    {
        TrackACase();

        var root = await GetAsync("/api/local/v1/cases");

        Assert.True(root.GetProperty("count").GetInt32() >= 1);

        var first = root.GetProperty("cases").EnumerateArray().First();
        Assert.True(first.TryGetProperty("lastSyncedAt", out _));
        Assert.True(first.GetProperty("caseName").TryGetProperty("updatedAt", out _));
    }
}
