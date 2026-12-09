using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

using Ahabal.Server;

using Xunit;

namespace Ahabal.Core.Tests;

/// <summary>
/// Boots the real host in fixture mode and drives it over real HTTP.
///
/// The security properties here are the ones that matter most in this application: the
/// local API can read court documents and, once submission unlocks, file them. So the
/// guard is tested as an attacker would probe it, not by unit-testing the middleware.
///
/// In the host-bound collection so it never runs beside another host: the integration
/// surface binds a fixed port, and two hosts reading the same settings would fight over it.
/// </summary>
[Collection(HostBound.Name)]
public sealed class LocalApiTests : IAsyncLifetime
{
    private AhabalHost _host = null!;
    private HostStartup _startup = null!;
    private HttpClient _authorised = null!;
    private HttpClient _anonymous = null!;

    public async Task InitializeAsync()
    {
        _host = new AhabalHost { UseFixtures = true, FixtureDirectory = Fixtures.Directory };

        // A throwaway wwwroot: these tests exercise the API, not the SPA bundle.
        var webRoot = Path.Combine(Path.GetTempPath(), $"ahabal-web-{Guid.NewGuid():N}");
        Directory.CreateDirectory(webRoot);
        await File.WriteAllTextAsync(Path.Combine(webRoot, "index.html"), "<!doctype html><title>t</title>");

        _startup = await _host.StartAsync(webRoot);

        _authorised = new HttpClient { BaseAddress = new Uri(_startup.BaseUrl) };
        _authorised.DefaultRequestHeaders.Add(LoopbackGuard.TokenHeader, _startup.Token);

        _anonymous = new HttpClient { BaseAddress = new Uri(_startup.BaseUrl) };
    }

    public async Task DisposeAsync()
    {
        _authorised.Dispose();
        _anonymous.Dispose();
        await _host.DisposeAsync();
    }

    [Fact]
    public void Binds_only_to_loopback()
    {
        // If this ever binds 0.0.0.0, everything else in this file is decoration.
        Assert.StartsWith("http://127.0.0.1:", _startup.BaseUrl);
    }

    [Fact]
    public async Task Token_has_256_bits_of_entropy()
    {
        var bytes = Convert.FromBase64String(_startup.Token);
        Assert.Equal(32, bytes.Length);

        // And a second host must not reuse it — the token is per launch, not per install.
        await using var other = new AhabalHost { UseFixtures = true, FixtureDirectory = Fixtures.Directory };
        Assert.NotEqual(_startup.Token, other.Guard.Token);
    }

    [Theory]
    [InlineData("/api/health")]
    [InlineData("/api/cases")]
    [InlineData("/api/settings")]
    [InlineData("/api/certificates")]
    [InlineData("/")]                       // static files are guarded too
    [InlineData("/api/documents/500000001/content")]
    public async Task Everything_requires_the_token(string path)
    {
        var response = await _anonymous.GetAsync(path);
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    public async Task A_wrong_token_is_rejected()
    {
        using var attacker = new HttpClient { BaseAddress = new Uri(_startup.BaseUrl) };
        attacker.DefaultRequestHeaders.Add(LoopbackGuard.TokenHeader, "not-the-token");

        Assert.Equal(HttpStatusCode.Forbidden, (await attacker.GetAsync("/api/health")).StatusCode);
    }

    [Fact]
    public async Task A_cross_origin_request_is_rejected_even_with_the_token()
    {
        // DNS rebinding: an attacker's page resolves its own hostname to 127.0.0.1, which
        // satisfies the loopback check. The Origin check is what actually stops it.
        using var request = new HttpRequestMessage(HttpMethod.Get, "/api/health");
        request.Headers.Add(LoopbackGuard.TokenHeader, _startup.Token);
        request.Headers.Add("Origin", "http://evil.example");

        Assert.Equal(HttpStatusCode.Forbidden, (await _authorised.SendAsync(request)).StatusCode);
    }

    [Fact]
    public async Task A_foreign_host_header_is_rejected_even_with_the_token()
    {
        // DNS rebinding without an Origin: a GET from a page whose hostname resolves to
        // 127.0.0.1 carries that hostname in Host. docs/SECURITY-AUDIT.md, S19.
        using var request = new HttpRequestMessage(HttpMethod.Get, "/api/health");
        request.Headers.Add(LoopbackGuard.TokenHeader, _startup.Token);
        request.Headers.Host = "evil.example";

        Assert.Equal(HttpStatusCode.Forbidden, (await _authorised.SendAsync(request)).StatusCode);
    }

    [Fact]
    public async Task An_opaque_origin_is_rejected_even_with_the_token()
    {
        // A sandboxed frame or a file:// page sends "Origin: null". It is not our origin.
        using var request = new HttpRequestMessage(HttpMethod.Get, "/api/health");
        request.Headers.Add(LoopbackGuard.TokenHeader, _startup.Token);
        request.Headers.Add("Origin", "null");

        Assert.Equal(HttpStatusCode.Forbidden, (await _authorised.SendAsync(request)).StatusCode);
    }

    [Fact]
    public async Task A_cross_site_fetch_is_rejected_even_with_the_token()
    {
        // What Chromium sends for an <img> on another site aimed at this address.
        using var request = new HttpRequestMessage(HttpMethod.Get, "/api/health");
        request.Headers.Add(LoopbackGuard.TokenHeader, _startup.Token);
        request.Headers.Add("Sec-Fetch-Site", "cross-site");

        Assert.Equal(HttpStatusCode.Forbidden, (await _authorised.SendAsync(request)).StatusCode);
    }

    [Fact]
    public async Task Nothing_is_accepted_before_the_host_knows_its_own_address()
    {
        var guard = new LoopbackGuard();
        var context = new Microsoft.AspNetCore.Http.DefaultHttpContext();
        context.Connection.RemoteIpAddress = IPAddress.Loopback;
        context.Request.Headers[LoopbackGuard.TokenHeader] = guard.Token;
        context.Request.Host = new Microsoft.AspNetCore.Http.HostString("evil.example");

        var reached = false;
        await guard.InvokeAsync(context, _ => { reached = true; return Task.CompletedTask; });

        Assert.False(reached);
        Assert.Equal(403, context.Response.StatusCode);
    }

    [Fact]
    public async Task Health_answers_for_an_authorised_caller()
    {
        var response = await _authorised.GetAsync("/api/health");
        response.EnsureSuccessStatusCode();

        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.True(body.TryGetProperty("version", out _));
    }

    [Fact]
    public async Task Locked_services_answer_423_with_a_reason()
    {
        await AddCase();

        foreach (var route in new[] { "pleas", "submissions", "sittings" })
        {
            var response = await _authorised.GetAsync($"/api/cases/12345-05-2026/{route}");

            // 423 Locked, not 501: the endpoint is real and will work once the payload is
            // accepted. One status for the SPA to branch on when rendering "טרם זמין".
            Assert.Equal(HttpStatusCode.Locked, response.StatusCode);

            var body = await response.Content.ReadFromJsonAsync<JsonElement>();
            Assert.True(body.GetProperty("locked").GetBoolean());
            Assert.Contains("2627", body.GetProperty("reason").GetString());
        }
    }

    [Fact]
    public async Task Features_endpoint_reports_the_lock_status_of_every_operation()
    {
        var features = await _authorised.GetFromJsonAsync<JsonElement>("/api/features");

        var byName = features.EnumerateArray()
            .ToDictionary(f => f.GetProperty("operation").GetString()!,
                          f => f.GetProperty("available").GetBoolean());

        Assert.True(byName["GetDecisionList"]);
        Assert.True(byName["GetDocument"]);
        Assert.False(byName["GetSittingsByCaseID"]);
        Assert.False(byName["SubmitDocInSubmissionTask"]);
    }

    [Fact]
    public async Task Rejects_a_malformed_case_number_with_a_specific_hebrew_message()
    {
        var response = await _authorised.PostAsJsonAsync("/api/cases", new { caseNumber = "12345-13-26" });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);

        // SC 3.3.3 Error Suggestion: the message must say what is wrong, not just "invalid".
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        var error = body.GetProperty("error").GetString();
        Assert.Contains("חודש", error);
    }

    [Fact]
    public async Task Serves_decisions_for_a_tracked_case()
    {
        await AddCase();

        var body = await _authorised.GetFromJsonAsync<JsonElement>("/api/cases/12345-05-2026/decisions");

        Assert.False(body.GetProperty("empty").GetBoolean());
        Assert.Equal(2, body.GetProperty("items").GetArrayLength());
    }

    [Fact]
    public async Task An_empty_protocol_list_is_reported_as_empty_not_as_an_error()
    {
        await AddCase();

        var response = await _authorised.GetAsync("/api/cases/12345-05-2026/protocols");
        response.EnsureSuccessStatusCode();

        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.True(body.GetProperty("empty").GetBoolean());
        Assert.Equal(0, body.GetProperty("items").GetArrayLength());
    }

    [Fact]
    public async Task Streams_a_document_as_a_pdf()
    {
        var response = await _authorised.GetAsync("/api/documents/500000001/content");
        response.EnsureSuccessStatusCode();

        Assert.Equal("application/pdf", response.Content.Headers.ContentType?.MediaType);

        var bytes = await response.Content.ReadAsByteArrayAsync();
        Assert.Equal("%PDF-"u8.ToArray(), bytes[..5]);

        // The saved name is rebuilt from the document id, never from server-supplied text.
        var disposition = response.Content.Headers.ContentDisposition?.FileName ?? string.Empty;
        Assert.Contains("500000001.pdf", disposition);
    }

    [Fact]
    public async Task Attaching_a_file_stores_its_bytes_not_a_path()
    {
        // The screen used to take a typed path, which meant the draft referenced a file
        // rather than holding it — moving or deleting the original silently broke a
        // filing that still looked complete. A picker and a drop both hand over bytes,
        // and the bytes are what has to survive.
        var draft = await CreateDraft();

        using var form = new MultipartFormDataContent();
        var content = new ByteArrayContent("%PDF-1.4 test"u8.ToArray());
        content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/pdf");
        form.Add(content, "files", "כתב תשובה.pdf");

        var response = await _authorised.PostAsync($"/api/submissions/drafts/{draft}/files", form);
        response.EnsureSuccessStatusCode();

        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        var files = body.GetProperty("files");

        Assert.Equal(1, files.GetArrayLength());
        var file = files[0];

        // The Hebrew name is kept for display; storage names by id so an uploaded name
        // can never steer a path.
        Assert.Equal("כתב תשובה.pdf", file.GetProperty("originalName").GetString());
        Assert.True(file.GetProperty("sizeBytes").GetInt64() > 0);
        Assert.False(string.IsNullOrEmpty(file.GetProperty("id").GetString()));
    }

    [Fact]
    public async Task A_hostile_file_name_cannot_escape_the_draft_folder()
    {
        var draft = await CreateDraft();

        using var form = new MultipartFormDataContent();
        form.Add(new ByteArrayContent("x"u8.ToArray()), "files", "../../../evil.exe");

        var response = await _authorised.PostAsync($"/api/submissions/drafts/{draft}/files", form);
        response.EnsureSuccessStatusCode();

        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        var name = body.GetProperty("files")[0].GetProperty("originalName").GetString()!;

        Assert.DoesNotContain("..", name);
        Assert.DoesNotContain("/", name);
        Assert.DoesNotContain("\\", name);
    }

    [Fact]
    public async Task Removing_a_file_takes_it_off_the_draft()
    {
        var draft = await CreateDraft();

        using var form = new MultipartFormDataContent();
        form.Add(new ByteArrayContent("x"u8.ToArray()), "files", "a.pdf");
        var added = await _authorised.PostAsync($"/api/submissions/drafts/{draft}/files", form);
        var fileId = (await added.Content.ReadFromJsonAsync<JsonElement>())
            .GetProperty("files")[0].GetProperty("id").GetString();

        var removed = await _authorised.DeleteAsync($"/api/submissions/drafts/{draft}/files/{fileId}");
        removed.EnsureSuccessStatusCode();

        var body = await removed.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(0, body.GetProperty("files").GetArrayLength());
    }

    [Fact]
    public async Task An_empty_upload_is_refused_with_a_reason()
    {
        var draft = await CreateDraft();

        using var form = new MultipartFormDataContent();
        form.Add(new ByteArrayContent([]), "files", "empty.pdf");

        var response = await _authorised.PostAsync($"/api/submissions/drafts/{draft}/files", form);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.False(string.IsNullOrWhiteSpace(body.GetProperty("error").GetString()));
    }

    /// <summary>Creates a draft and returns its id.</summary>
    private async Task<string> CreateDraft()
    {
        var id = Guid.NewGuid().ToString("N");
        var response = await _authorised.PutAsJsonAsync($"/api/submissions/drafts/{id}", new
        {
            id,
            caseStorageKey = (string?)null,
            files = Array.Empty<object>(),
        });
        response.EnsureSuccessStatusCode();
        return id;
    }

    private async Task AddCase()
    {
        var response = await _authorised.PostAsJsonAsync("/api/cases", new { caseNumber = "12345-05-26" });
        response.EnsureSuccessStatusCode();
    }

    [Fact]
    public async Task A_diagnostic_recording_starts_and_stops_through_the_api_and_records_what_the_screens_did()
    {
        try
        {
            var started = await _authorised.PostAsync("/api/diagnostics/start", null);
            started.EnsureSuccessStatusCode();

            using var state = JsonDocument.Parse(await started.Content.ReadAsStringAsync());
            Assert.True(state.RootElement.GetProperty("recording").GetBoolean());
            var file = state.RootElement.GetProperty("file").GetString()!;

            // A request that changes something lands in the recording; the screens' polling does not.
            await AddCase();
            (await _authorised.GetAsync("/api/card")).EnsureSuccessStatusCode();

            var stopped = await _authorised.PostAsync("/api/diagnostics/stop", null);
            stopped.EnsureSuccessStatusCode();

            var text = await File.ReadAllTextAsync(file);
            Assert.Contains("גרסה:", text);
            Assert.Contains("מצב הדגמה: כן", text);
            Assert.Contains("POST   /api/cases", text);
            Assert.DoesNotContain("GET    /api/card", text);
        }
        finally
        {
            Core.Storage.DiagnosticRecording.Stop();
        }
    }

    [Fact]
    public async Task A_diagnostic_recording_cannot_be_started_without_the_launch_token()
    {
        var response = await _anonymous.PostAsync("/api/diagnostics/start", null);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.False(Core.Storage.DiagnosticRecording.IsRecording);
    }
}
