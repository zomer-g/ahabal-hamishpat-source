using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

using Ahabal.Core.Models;
using Ahabal.Core.Storage;
using Ahabal.Server;

using Xunit;

namespace Ahabal.Core.Tests;

/// <summary>
/// Marks every test class that starts the real host, so no two of them run at once.
/// </summary>
/// <remarks>
/// The integration surface binds a fixed port, by definition — a consumer cannot be told a
/// number that changes every launch. Two hosts alive at the same moment, both reading the
/// same settings file, would both try to bind it, and the second would quietly run without
/// the listener. The test that then failed would be whichever one happened to be second.
/// </remarks>
[CollectionDefinition(HostBound.Name, DisableParallelization = true)]
public class HostBound
{
    public const string Name = "host-bound";
}

/// <summary>
/// The integration key: what it can read, and everything it cannot.
/// </summary>
/// <remarks>
/// This is an allow-list of method and path, and the tests are written as an attacker would
/// probe it rather than as a unit test of the middleware. What matters is not that the
/// permitted call works — it is that a genuine key, held by a process that is trusted enough
/// to be given one, still cannot start a sync, read the settings, reach the card or touch
/// נט המשפט. Every one of those is a route that exists and answers for the shell.
/// </remarks>
[Collection(HostBound.Name)]
public sealed class LocalApiIntegrationTests : IAsyncLifetime
{
    /// <summary>
    /// Not 8714. The default is what a developer's own installation is listening on, and a
    /// suite that fought it would fail for a reason that has nothing to do with the code.
    /// </summary>
    private const int Port = 8793;

    private const string Key = "ahl_test-key-not-a-real-one";

    private AhabalHost _host = null!;
    private HttpClient _integration = null!;
    private HttpClient _shell = null!;
    private string _webRoot = null!;

    public async Task InitializeAsync()
    {
        Configure(enabled: true, token: Key);

        _webRoot = Path.Combine(Path.GetTempPath(), $"ahabal-int-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_webRoot);
        await File.WriteAllTextAsync(Path.Combine(_webRoot, "index.html"), "<!doctype html><title>t</title>");

        _host = new AhabalHost { UseFixtures = true, FixtureDirectory = Fixtures.Directory };
        var startup = await _host.StartAsync(_webRoot);

        Assert.True(
            startup.LocalApiUrl is not null,
            $"the fixed port did not come up: {_host.LocalApiProblem}");

        // Everything below speaks to the fixed port, which is the only address the consumer
        // knows — the random one is the shell's and is never advertised.
        _integration = new HttpClient { BaseAddress = new Uri(startup.LocalApiUrl!) };
        _integration.DefaultRequestHeaders.Add(LoopbackGuard.IntegrationTokenHeader, Key);

        _shell = new HttpClient { BaseAddress = new Uri(startup.BaseUrl) };
        _shell.DefaultRequestHeaders.Add(LoopbackGuard.TokenHeader, startup.Token);
    }

    public async Task DisposeAsync()
    {
        _integration.Dispose();
        _shell.Dispose();
        await _host.DisposeAsync();

        // Left on, the next class to start a host would bind this port too.
        Configure(enabled: false, token: null);

        try { Directory.Delete(_webRoot, recursive: true); } catch { }
    }

    private static void Configure(bool enabled, string? token)
    {
        var settings = Settings.Load();
        settings.LocalApiEnabled = enabled;
        settings.LocalApiPort = Port;
        settings.LocalApiToken = token;
        settings.Save();
    }

    // ---- what the key may do ----------------------------------------------------------

    [Fact]
    public async Task Reads_the_local_query_surface()
    {
        var response = await _integration.GetAsync("/api/local/v1/cases");
        response.EnsureSuccessStatusCode();

        var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement;
        Assert.True(body.TryGetProperty("cases", out _));
    }

    [Fact]
    public async Task Reads_the_self_description_and_is_told_which_application_answered()
    {
        var body = JsonDocument.Parse(
            await _integration.GetStringAsync("/api/local/v1/")).RootElement;

        // The two fields the shared integration contract identifies a system by.
        Assert.Equal("ahabal", body.GetProperty("app").GetString());
        Assert.Equal(1, body.GetProperty("apiVersion").GetInt32());
    }

    // ---- and everything it may not ----------------------------------------------------

    [Theory]
    // The shell's own surface. Each of these answers for the shell's token.
    [InlineData("GET", "/api/settings")]
    [InlineData("GET", "/api/health")]
    [InlineData("GET", "/api/cases")]
    [InlineData("GET", "/api/certificates")]
    [InlineData("GET", "/api/portal/snapshot")]
    // The document route that falls back to fetching from נט המשפט — a PIN prompt and a
    // minute of waiting, triggered by something nobody is sitting in front of.
    [InlineData("GET", "/api/documents/500000001/content")]
    [InlineData("GET", "/")]
    // Writes, of every shape.
    [InlineData("POST", "/api/cases/12345-05-2026/sync")]
    [InlineData("POST", "/api/cases/sync-all")]
    [InlineData("POST", "/api/portal/identities")]
    [InlineData("PUT", "/api/settings")]
    [InlineData("DELETE", "/api/cases/12345-05-2026")]
    // A write verb aimed at the one path it is allowed to read.
    [InlineData("POST", "/api/local/v1/cases")]
    [InlineData("DELETE", "/api/local/v1/cases")]
    // A path that merely begins with the allowed one.
    [InlineData("GET", "/api/local/v2/cases")]
    // The update channel, which is the sharpest example of why the allow-list is by path
    // rather than by verb alone. Reading it looks harmless; starting a check reaches a
    // server, and starting a download fetches an executable — from a local consumer that was
    // given a key to read case data off the disk. These routes were added after the
    // allow-list was written and are closed to that key without anything having been added
    // to it, which is the property being held here rather than the individual routes.
    [InlineData("GET", "/api/updates")]
    [InlineData("GET", "/api/updates/log")]
    [InlineData("POST", "/api/updates/check")]
    [InlineData("POST", "/api/updates/restart")]
    [InlineData("DELETE", "/api/updates/staged")]
    // Setup. Reading where the archive lives tells a consumer where the court documents are;
    // the write routes move that location, copy the program elsewhere, or open a dialog on
    // the lawyer's screen. None of it belongs to a key issued for reading case data.
    [InlineData("GET", "/api/setup/data-location")]
    [InlineData("PUT", "/api/setup/data-location")]
    [InlineData("GET", "/api/setup/app-location")]
    [InlineData("POST", "/api/setup/pick-folder")]
    [InlineData("POST", "/api/setup/install")]
    // The card and the notifications panel. Asking for the code opens a PIN dialog in front of
    // whoever is at the screen; the panel lists what the watch found. Neither belongs to a key
    // issued for reading case data off the disk.
    [InlineData("GET", "/api/card")]
    [InlineData("POST", "/api/card/unlock")]
    [InlineData("POST", "/api/card/dismiss")]
    [InlineData("GET", "/api/notifications")]
    [InlineData("POST", "/api/notifications/read")]
    // Looking a case number up across the card's identities. The disk-only half of it is
    // harmless; the live half switches identity in the portal, re-reads a case list per
    // identity, and can raise a PIN prompt in front of a screen nobody is sitting at. One
    // route, and the key may not have either half of it.
    [InlineData("POST", "/api/cases/probe")]
    // Reading the whole picture of what is syncing. Not dangerous, and still not this key's:
    // it is a screen's endpoint, unversioned and free to change shape with the screen, while
    // the versioned surface is what an outside consumer is meant to build against.
    [InlineData("GET", "/api/sync/status")]
    // The public watch list. Reading it through the versioned surface is fine and is offered
    // there; these are the screen's own routes, and the write ones reach a live court server.
    // A key issued to read case data off the disk may not add a case to a watch list, and
    // certainly may not start a check that contacts anyone.
    [InlineData("GET", "/api/watched")]
    [InlineData("POST", "/api/watched")]
    [InlineData("DELETE", "/api/watched/67001-11-2025")]
    [InlineData("POST", "/api/watched/67001-11-2025/check")]
    [InlineData("POST", "/api/watched/check-all")]
    [InlineData("GET", "/api/watched/log")]
    // Fetching a published decision reaches the site and writes a file; reading one back is a
    // screen's route. Neither belongs to a key issued for reading case data off the disk.
    [InlineData("POST", "/api/watched/67001-11-2025/decisions/abc/fetch")]
    [InlineData("GET", "/api/watched/67001-11-2025/decisions/abc/content")]
    public async Task Is_refused_anywhere_but_a_read_of_the_local_surface(string method, string path)
    {
        using var request = new HttpRequestMessage(new HttpMethod(method), path);

        var response = await _integration.SendAsync(request);

        // 403 rather than 404: the route may well exist. What is being refused is this key.
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    public async Task A_wrong_key_is_refused_even_for_a_permitted_read()
    {
        using var attacker = new HttpClient { BaseAddress = _integration.BaseAddress };
        attacker.DefaultRequestHeaders.Add(LoopbackGuard.IntegrationTokenHeader, "ahl_wrong");

        Assert.Equal(
            HttpStatusCode.Forbidden,
            (await attacker.GetAsync("/api/local/v1/cases")).StatusCode);
    }

    [Fact]
    public async Task No_key_at_all_is_refused()
    {
        using var anonymous = new HttpClient { BaseAddress = _integration.BaseAddress };

        Assert.Equal(
            HttpStatusCode.Forbidden,
            (await anonymous.GetAsync("/api/local/v1/cases")).StatusCode);
    }

    [Fact]
    public async Task Revoking_the_key_takes_effect_without_a_restart()
    {
        (await _integration.GetAsync("/api/local/v1/cases")).EnsureSuccessStatusCode();

        // The socket stays bound until the process ends, so revocation has to be the guard
        // refusing the value rather than the port closing. A key that kept working until the
        // next launch would not be revoked in any sense the lawyer meant.
        var settings = Settings.Load();
        settings.LocalApiToken = null;
        settings.Save();
        _host.ApplyLocalApiSettings(settings);

        try
        {
            Assert.Equal(
                HttpStatusCode.Forbidden,
                (await _integration.GetAsync("/api/local/v1/cases")).StatusCode);

            Assert.Null(LocalApiDiscovery.Read());
        }
        finally
        {
            Configure(enabled: true, token: Key);
            _host.ApplyLocalApiSettings(Settings.Load());
        }
    }

    [Fact]
    public async Task The_launch_token_is_refused_on_the_fixed_port()
    {
        // The fixed port is documented and the same on every machine. The launch token may do
        // everything; it is the shell's, and answers only on the shell's own random port.
        using var request = new HttpRequestMessage(HttpMethod.Get, "/api/settings");
        request.Headers.Add(LoopbackGuard.TokenHeader, _host.Guard.Token);

        using var client = new HttpClient { BaseAddress = _integration.BaseAddress };
        Assert.Equal(HttpStatusCode.Forbidden, (await client.SendAsync(request)).StatusCode);
    }

    [Fact]
    public async Task The_integration_key_is_refused_on_the_shell_port()
    {
        using var client = new HttpClient { BaseAddress = _shell.BaseAddress };
        client.DefaultRequestHeaders.Add(LoopbackGuard.IntegrationTokenHeader, Key);

        Assert.Equal(
            HttpStatusCode.Forbidden,
            (await client.GetAsync("/api/local/v1/cases")).StatusCode);
    }

    // ---- the discovery file -----------------------------------------------------------

    [Fact]
    public void Advertises_the_port_and_never_the_key()
    {
        var descriptor = LocalApiDiscovery.Read();

        Assert.NotNull(descriptor);
        Assert.True(descriptor!.Enabled);
        Assert.Equal(Port, descriptor.Port);
        Assert.Equal("ahabal", descriptor.App);
        Assert.Equal(1, descriptor.ApiVersion);

        // The file is readable by anything running as this user. A key in it would be a key
        // handed to every process on the machine, which is the situation it exists to
        // prevent — so this asserts on the bytes, not on the shape of the record.
        var text = File.ReadAllText(LocalApiDiscovery.FilePath);
        Assert.DoesNotContain(Key, text);
        Assert.DoesNotContain("token", text, StringComparison.OrdinalIgnoreCase);
    }

    // ---- the fields the CRM joins on --------------------------------------------------

    [Fact]
    public async Task A_document_carries_its_content_hash_and_a_url_that_stays_on_this_machine()
    {
        var display = TrackACaseWithADocument(out var expectedHash);

        var body = JsonDocument.Parse(await _integration.GetStringAsync(
            $"/api/local/v1/cases/{Uri.EscapeDataString(display)}/documents")).RootElement;

        var document = body.GetProperty("documents").EnumerateArray().First();

        Assert.Equal(expectedHash, document.GetProperty("sha256").GetString());
        Assert.True(document.GetProperty("local").GetBoolean());

        // Under the versioned surface, so it answers from disk. The shell's own document
        // route falls back to נט המשפט, and a caller told this surface never does that would
        // be entitled to loop over the list it was handed.
        Assert.StartsWith(
            "/api/local/v1/documents/", document.GetProperty("contentUrl").GetString());
    }

    [Fact]
    public async Task A_document_that_is_not_here_is_said_to_be_missing_rather_than_fetched()
    {
        var response = await _integration.GetAsync("/api/local/v1/documents/999000111/content");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);

        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("not-local", body.GetProperty("reason").GetString());
    }

    [Fact]
    public async Task The_crm_link_is_set_on_the_case_screen_and_read_by_the_consumer()
    {
        // The whole chain, as it really runs: the lawyer types the matter id on the case
        // screen, and the CRM reads it back over the integration surface. Writing it
        // straight into the store would test neither end of that.
        var key = new CaseKey.New(90201, 3, 2026);
        (await _shell.PostAsJsonAsync("/api/cases", new { caseNumber = key.Display }))
            .EnsureSuccessStatusCode();

        (await _shell.PutAsJsonAsync(
            $"/api/cases/{Uri.EscapeDataString(key.StorageKey)}/crm-case-id",
            new { crmCaseId = 4210 })).EnsureSuccessStatusCode();

        var body = JsonDocument.Parse(await _integration.GetStringAsync(
            $"/api/local/v1/cases/{Uri.EscapeDataString(key.Display)}")).RootElement;

        var link = body.GetProperty("fields").GetProperty("crmCaseId");

        Assert.Equal(4210, link.GetProperty("value").GetInt32());
        // No court system has an opinion on which matter a case belongs to, and claiming one
        // said it would be the same class of error as inventing a date.
        Assert.Equal("local", link.GetProperty("source").GetString());
    }

    [Fact]
    public async Task The_settings_of_the_surface_survive_a_round_trip()
    {
        var settings = await _shell.GetFromJsonAsync<JsonElement>("/api/settings");

        Assert.True(settings.GetProperty("localApiEnabled").GetBoolean());
        Assert.Equal(Port, settings.GetProperty("localApiPort").GetInt32());
        // Returned to this screen because copying it into the consumer is the screen's job.
        // It is guarded by the per-launch token like everything else here.
        Assert.Equal(Key, settings.GetProperty("localApiToken").GetString());

        // Saving the form must not erase a key it never displayed — an older build's
        // settings screen sends every field it knows, and this one is not among them.
        var form = JsonSerializer.Deserialize<JsonElement>(
            JsonSerializer.Serialize(new { localApiEnabled = true, localApiPort = Port }));

        (await _shell.PutAsJsonAsync("/api/settings", form)).EnsureSuccessStatusCode();

        Assert.Equal(Key, Settings.Load().LocalApiToken);
    }

    [Fact]
    public async Task An_impossible_port_is_named_rather_than_quietly_changed()
    {
        var response = await _shell.PutAsJsonAsync(
            "/api/settings", new { localApiEnabled = true, localApiPort = 80 });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);

        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Contains("1024", body.GetProperty("error").GetString());
    }

    [Fact]
    public async Task Changes_say_whether_this_machine_has_ever_looked()
    {
        var store = new CaseStore();
        var key = new CaseKey.New(90202, 3, 2026);
        store.Add(key);

        var body = JsonDocument.Parse(await _integration.GetStringAsync(
            $"/api/local/v1/cases/{Uri.EscapeDataString(key.Display)}/changes")).RootElement;

        Assert.Empty(body.GetProperty("items").EnumerateArray());
        // An empty list from a case nobody has read is not "nothing has happened", and a
        // consumer writing activity lines must not record it as such.
        Assert.False(body.GetProperty("collected").GetBoolean());
        Assert.Equal(JsonValueKind.Null, body.GetProperty("since").ValueKind);
    }

    /// <summary>A tracked case with one document really sitting in its archive.</summary>
    private static string TrackACaseWithADocument(out string sha256)
    {
        var store = new CaseStore();
        var key = new CaseKey.New(90200, 3, 2026);
        store.Add(key);

        var directory = CaseArchive.DocumentsDirectoryFor(key.StorageKey);
        Directory.CreateDirectory(directory);

        const string fileName = "500000900 - החלטה.pdf";
        File.WriteAllBytes(Path.Combine(directory, fileName), "%PDF-1.4 hashed"u8.ToArray());

        var manifest = CaseArchive.Load(key.StorageKey, key.Display);
        manifest.Documents.Clear();
        manifest.Documents.Add(new ArchivedDocument
        {
            DocumentId = 500000900,
            FileName = fileName,
            Title = "החלטה",
            Source = "החלטה",
            SizeBytes = 15,
            DownloadedAt = DateTimeOffset.Now,
        });
        CaseArchive.Save(manifest);

        sha256 = Convert.ToHexStringLower(
            System.Security.Cryptography.SHA256.HashData("%PDF-1.4 hashed"u8.ToArray()));

        return key.Display;
    }
}

/// <summary>
/// The switch itself: off by default, and off means nothing is listening and nothing is
/// advertised.
/// </summary>
[Collection(HostBound.Name)]
public sealed class LocalApiSwitchTests
{
    [Fact]
    public async Task Off_means_no_fixed_port_and_no_discovery_file()
    {
        var settings = Settings.Load();
        settings.LocalApiEnabled = false;
        settings.LocalApiToken = null;
        settings.Save();
        LocalApiDiscovery.Remove();

        var webRoot = Path.Combine(Path.GetTempPath(), $"ahabal-off-{Guid.NewGuid():N}");
        Directory.CreateDirectory(webRoot);
        await File.WriteAllTextAsync(
            Path.Combine(webRoot, "index.html"), "<!doctype html><title>t</title>");

        await using var host = new AhabalHost { UseFixtures = true, FixtureDirectory = Fixtures.Directory };
        var startup = await host.StartAsync(webRoot);

        Assert.Null(startup.LocalApiUrl);
        Assert.Null(host.LocalApiUrl);

        // Nothing to find, so nothing claims there is.
        Assert.False(File.Exists(LocalApiDiscovery.FilePath));

        // And the shell's own address is unaffected: this feature adds an address, it does
        // not change the one everything else uses.
        Assert.StartsWith("http://127.0.0.1:", startup.BaseUrl);

        try { Directory.Delete(webRoot, recursive: true); } catch { }
    }

    [Fact]
    public async Task A_port_someone_else_holds_costs_the_surface_and_nothing_else()
    {
        // Another program is already on the port. The application still has to open: a
        // lawyer's case files have nothing to do with whether the CRM can read them, and
        // "did not start" is the worst possible way to report a busy socket.
        const int port = 8794;
        using var squatter = new System.Net.Sockets.TcpListener(
            System.Net.IPAddress.Loopback, port);
        squatter.Start();

        var settings = Settings.Load();
        settings.LocalApiEnabled = true;
        settings.LocalApiPort = port;
        settings.LocalApiToken = "ahl_whatever";
        settings.Save();

        var webRoot = Path.Combine(Path.GetTempPath(), $"ahabal-busy-{Guid.NewGuid():N}");
        Directory.CreateDirectory(webRoot);
        await File.WriteAllTextAsync(
            Path.Combine(webRoot, "index.html"), "<!doctype html><title>t</title>");

        try
        {
            await using var host = new AhabalHost
            {
                UseFixtures = true,
                FixtureDirectory = Fixtures.Directory,
            };

            var startup = await host.StartAsync(webRoot);

            // The shell's own address came up exactly as always.
            Assert.StartsWith("http://127.0.0.1:", startup.BaseUrl);

            // And the surface did not, with the reason kept rather than swallowed — the
            // settings screen shows it, because a feature that is switched on, silent and
            // not working is the failure this project keeps refusing to ship.
            Assert.Null(startup.LocalApiUrl);
            Assert.NotNull(host.LocalApiProblem);
            Assert.Contains(port.ToString(), host.LocalApiProblem);
            Assert.False(File.Exists(LocalApiDiscovery.FilePath));
        }
        finally
        {
            squatter.Stop();
            Configure();
            try { Directory.Delete(webRoot, recursive: true); } catch { }
        }
    }

    /// <summary>Puts the shared settings back the way a fresh installation has them.</summary>
    private static void Configure()
    {
        var settings = Settings.Load();
        settings.LocalApiEnabled = false;
        settings.LocalApiToken = null;
        settings.LocalApiPort = 8714;
        settings.Save();
    }

    [Fact]
    public void A_fresh_installation_has_the_surface_switched_off()
    {
        var settings = new Settings();

        Assert.False(settings.LocalApiEnabled);
        Assert.Null(settings.LocalApiToken);
        // Not the CRM's 8712 and not courtreq's 8931.
        Assert.Equal(8714, settings.LocalApiPort);
    }

    [Fact]
    public void A_minted_key_is_256_bits_and_says_what_it_belongs_to()
    {
        var token = Settings.NewLocalApiToken();

        Assert.StartsWith("ahl_", token);
        Assert.NotEqual(token, Settings.NewLocalApiToken());

        // base64url of 32 bytes, unpadded. It travels in a header and through fields that
        // would mangle + and /.
        var body = token["ahl_".Length..];
        Assert.DoesNotContain('+', body);
        Assert.DoesNotContain('/', body);
        Assert.DoesNotContain('=', body);
        Assert.Equal(32, Convert.FromBase64String(
            body.Replace('-', '+').Replace('_', '/') + "=").Length);
    }
}

/// <summary>The content hash: computed once, kept, and never recomputed per request.</summary>
public sealed class ArchiveHashTests
{
    [Fact]
    public void A_document_already_on_disk_gains_its_hash_on_first_demand_and_keeps_it()
    {
        const string storageKey = "77001-04-2026";
        const string display = "77001-04-26";
        const string fileName = "500000777 - פרוטוקול.pdf";

        var directory = CaseArchive.DocumentsDirectoryFor(storageKey);
        Directory.CreateDirectory(directory);
        File.WriteAllBytes(Path.Combine(directory, fileName), "%PDF-1.4 protocol"u8.ToArray());

        var manifest = CaseArchive.Load(storageKey, display);
        manifest.Documents.Add(new ArchivedDocument
        {
            DocumentId = 500000777,
            FileName = fileName,
            DownloadedAt = DateTimeOffset.Now,
        });
        CaseArchive.Save(manifest);

        // Documents downloaded before hashing existed carry none, and a case that is never
        // synced again would never gain one.
        Assert.Null(CaseArchive.Load(storageKey, display).Documents[0].Sha256);

        var expected = Convert.ToHexStringLower(
            System.Security.Cryptography.SHA256.HashData("%PDF-1.4 protocol"u8.ToArray()));

        Assert.Equal(expected, CaseArchive.LoadWithHashes(storageKey, display).Documents[0].Sha256);

        // Written back, so the second caller reads the manifest and touches no file at all.
        Assert.Equal(expected, CaseArchive.Load(storageKey, display).Documents[0].Sha256);
    }

    [Fact]
    public void A_failed_download_is_left_without_a_hash_rather_than_hashed_as_nothing()
    {
        const string storageKey = "77002-04-2026";
        const string display = "77002-04-26";

        var manifest = CaseArchive.Load(storageKey, display);
        manifest.Documents.Add(new ArchivedDocument
        {
            DocumentId = 500000778,
            FileName = string.Empty,
            DownloadedAt = DateTimeOffset.Now,
            LastError = "נט המשפט לא החזיר את המסמך.",
        });
        CaseArchive.Save(manifest);

        Assert.Null(CaseArchive.LoadWithHashes(storageKey, display).Documents[0].Sha256);
    }
}
