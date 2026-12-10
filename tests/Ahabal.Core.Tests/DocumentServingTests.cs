using System.Net;
using System.Text.RegularExpressions;

using Ahabal.Server;

using Microsoft.AspNetCore.Http;

using Xunit;

namespace Ahabal.Core.Tests;

/// <summary>
/// A document that came from outside is never active in the application's origin.
/// </summary>
/// <remarks>
/// The other side writes some of the documents in a case. Served as HTML from 127.0.0.1, a
/// filing's script would run as this application — with the launch token attached to every
/// request it made. docs/SECURITY-AUDIT.md, S1. These are what keep it from coming back the
/// next time someone "fixes" HTML not showing in the viewer.
/// </remarks>
public sealed class DocumentServingTests
{
    [Theory]
    [InlineData("html")]
    [InlineData(".HTM")]
    [InlineData("svg")]
    [InlineData("xml")]
    [InlineData("tif")]
    [InlineData("docx")]
    [InlineData("exe")]
    [InlineData("")]
    [InlineData(null)]
    public void Anything_off_the_list_downloads_and_never_renders(string? extension)
    {
        var response = new DefaultHttpContext().Response;

        var type = DocumentServing.PrepareForViewer(response, extension, "x");

        Assert.Equal("application/octet-stream", type);
        Assert.StartsWith("attachment;", response.Headers.ContentDisposition.ToString());
        Assert.Equal(DocumentServing.SandboxPolicy, response.Headers.ContentSecurityPolicy.ToString());
    }

    [Theory]
    [InlineData("txt", "text/plain; charset=utf-8")]
    [InlineData("png", "image/png")]
    [InlineData("JPG", "image/jpeg")]
    public void Text_and_images_render_inside_a_sandbox(string extension, string expected)
    {
        var response = new DefaultHttpContext().Response;

        Assert.Equal(expected, DocumentServing.PrepareForViewer(response, extension, "x"));
        Assert.StartsWith("inline;", response.Headers.ContentDisposition.ToString());
        Assert.StartsWith("sandbox;", response.Headers.ContentSecurityPolicy.ToString());
    }

    [Fact]
    public void A_pdf_renders_without_the_sandbox_its_viewer_cannot_run_in()
    {
        var response = new DefaultHttpContext().Response;

        Assert.Equal("application/pdf", DocumentServing.PrepareForViewer(response, ".pdf", "1.pdf"));
        Assert.StartsWith("inline;", response.Headers.ContentDisposition.ToString());
        Assert.True(string.IsNullOrEmpty(response.Headers.ContentSecurityPolicy));
    }

    [Fact]
    public void The_local_api_keeps_its_contract_and_adds_the_sandbox()
    {
        // /api/local/v1 is additive-only: the type it has always declared stays. The policy
        // is new, and it is what keeps the file inert if a consumer hands it to a browser.
        var response = new DefaultHttpContext().Response;

        Assert.Equal("text/html; charset=utf-8", DocumentServing.PrepareForLocalApi(response, "html", "1.html"));
        Assert.StartsWith("inline;", response.Headers.ContentDisposition.ToString());
        Assert.Equal(DocumentServing.SandboxPolicy, response.Headers.ContentSecurityPolicy.ToString());
    }

    [Fact]
    public void A_name_cannot_break_out_of_its_header()
    {
        var response = new DefaultHttpContext().Response;

        DocumentServing.PrepareForViewer(response, "pdf", "a\"; x=\r\ny.pdf");

        Assert.Equal("inline; filename=\"a; x=y.pdf\"", response.Headers.ContentDisposition.ToString());
    }

    [Fact]
    public void The_application_policy_header_matches_the_meta_tag()
    {
        var html = File.ReadAllText(Path.Combine(RepoRoot.Path, "web", "index.html"));
        var meta = Regex.Match(html, "http-equiv=\"Content-Security-Policy\"\\s+content=\"([^\"]+)\"").Groups[1].Value;

        Assert.Equal(SecurityHeaders.ApplicationPolicy, meta);
    }

    [Fact]
    public void No_viewer_mints_its_own_content_type_for_a_document()
    {
        // The one place that decides. A second ContentTypeFor somewhere in the server is how
        // text/html came back last time.
        foreach (var file in Directory.EnumerateFiles(Path.Combine(RepoRoot.Path, "src", "Ahabal.Server"), "*.cs"))
        {
            if (file.EndsWith("DocumentServing.cs", StringComparison.Ordinal)) continue;
            Assert.DoesNotContain("text/html", File.ReadAllText(file));
        }
    }
}

/// <summary>The same rules, over real HTTP against a real host.</summary>
[Collection(HostBound.Name)]
public sealed class SecurityHeadersTests : IAsyncLifetime
{
    private AhabalHost _host = null!;
    private HostStartup _startup = null!;
    private HttpClient _client = null!;

    public async Task InitializeAsync()
    {
        _host = new AhabalHost { UseFixtures = true, FixtureDirectory = Fixtures.Directory };

        var webRoot = Path.Combine(Path.GetTempPath(), $"ahabal-web-{Guid.NewGuid():N}");
        Directory.CreateDirectory(webRoot);
        await File.WriteAllTextAsync(Path.Combine(webRoot, "index.html"), "<!doctype html><title>t</title>");

        _startup = await _host.StartAsync(webRoot);
        _client = new HttpClient { BaseAddress = new Uri(_startup.BaseUrl) };
        _client.DefaultRequestHeaders.Add(LoopbackGuard.TokenHeader, _startup.Token);
    }

    public async Task DisposeAsync()
    {
        _client.Dispose();
        await _host.DisposeAsync();
    }

    [Theory]
    [InlineData("/")]
    [InlineData("/cases/anything")]   // the SPA fallback
    public async Task The_application_pages_carry_their_policy_as_a_header(string path)
    {
        var response = await _client.GetAsync(path);
        response.EnsureSuccessStatusCode();

        Assert.Equal(SecurityHeaders.ApplicationPolicy, string.Join("", response.Headers.GetValues("Content-Security-Policy")));
        Assert.Equal("nosniff", string.Join("", response.Headers.GetValues("X-Content-Type-Options")));
        Assert.Equal("no-referrer", string.Join("", response.Headers.GetValues("Referrer-Policy")));
    }

    [Fact]
    public async Task A_refusal_carries_the_headers_too()
    {
        using var anonymous = new HttpClient { BaseAddress = new Uri(_startup.BaseUrl) };
        var response = await anonymous.GetAsync("/api/health");

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal("nosniff", string.Join("", response.Headers.GetValues("X-Content-Type-Options")));
    }

    [Fact]
    public async Task A_document_is_served_with_nosniff()
    {
        var response = await _client.GetAsync("/api/documents/500000001/content");
        response.EnsureSuccessStatusCode();

        Assert.Equal("application/pdf", response.Content.Headers.ContentType?.MediaType);
        Assert.Equal("nosniff", string.Join("", response.Headers.GetValues("X-Content-Type-Options")));
    }

    [Theory]
    [InlineData("cross-site")]
    [InlineData("same-site")]
    public async Task A_request_the_browser_says_came_from_elsewhere_is_refused_even_with_the_token(string site)
    {
        // A page outside the application — reached by a link inside a filed document — can
        // still make a GET with no Origin (an <img>), and WebView2 attaches the token to it.
        using var request = new HttpRequestMessage(HttpMethod.Get, "/api/health");
        request.Headers.Add("Sec-Fetch-Site", site);

        var response = await _client.SendAsync(request);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Contains("fetch-site", await response.Content.ReadAsStringAsync());
    }

    [Theory]
    [InlineData("same-origin")]
    [InlineData("none")]
    public async Task The_application_own_requests_pass(string site)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, "/api/health");
        request.Headers.Add("Sec-Fetch-Site", site);

        (await _client.SendAsync(request)).EnsureSuccessStatusCode();
    }
}

/// <summary>The checkout this test run was built from.</summary>
internal static class RepoRoot
{
    public static string Path { get; } = Find();

    private static string Find()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(System.IO.Path.Combine(dir.FullName, "Ahabal.slnx"))) return dir.FullName;
        }
        throw new InvalidOperationException("Ahabal.slnx not found above the test output.");
    }
}
