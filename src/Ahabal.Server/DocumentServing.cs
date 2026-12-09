using Microsoft.AspNetCore.Http;

namespace Ahabal.Server;

/// <summary>
/// How a document that came from outside — a court filing, an attachment, a decision from the
/// public site — is handed to the viewer.
/// </summary>
/// <remarks>
/// <para>
/// The rule: <b>content that arrived from outside is never active in the application's
/// origin.</b> A filing is written by whoever filed it, including the other side. If it is
/// served as HTML from 127.0.0.1, its script runs as this application: it is same-origin with
/// the screens, every request it makes carries the launch token (WebView2 attaches it in
/// native code to anything bound for this address), and it can read every case, change
/// settings and start network work in the lawyer's name. See docs/SECURITY-AUDIT.md, S1.
/// </para>
/// <para>
/// So rendering is an allow-list of types the viewer can show without running anything — a
/// PDF (shown by Chromium's own viewer, in its own origin), plain text and two raster image
/// formats. Everything else, HTML first, is a download. Anything that is not a PDF also
/// carries <c>Content-Security-Policy: sandbox</c>, which gives the document an opaque origin
/// with no script even if a type were ever mislabelled; and <c>nosniff</c>, set for every
/// response by <see cref="SecurityHeaders"/>, stops the browser from deciding a "text" file
/// is really HTML.
/// </para>
/// <para>
/// A PDF is the one type without the sandbox policy, because Chromium refuses to run its PDF
/// viewer in a sandboxed context and the document would not show at all. That is safe for the
/// reason the viewer exists: the PDF is rendered by the browser's extension in its own origin,
/// not by this page.
/// </para>
/// </remarks>
internal static class DocumentServing
{
    /// <summary>The policy for anything rendered that is not a PDF. No script, no network,
    /// an opaque origin; inline styles and data images are what a text or image view needs.</summary>
    public const string SandboxPolicy =
        "sandbox; default-src 'none'; img-src 'self' data:; style-src 'unsafe-inline'; frame-ancestors 'self'";

    /// <summary>The media type that names a file by its extension, unchanged from what
    /// <c>/api/local/v1</c> has always reported.</summary>
    public static string DeclaredTypeFor(string? extension) => Normalise(extension) switch
    {
        "pdf" => "application/pdf",
        "txt" => "text/plain; charset=utf-8",
        "html" or "htm" => "text/html; charset=utf-8",
        "jpg" or "jpeg" => "image/jpeg",
        "png" => "image/png",
        "tif" or "tiff" => "image/tiff",
        // Everything else downloads rather than renders. Guessing a type for an unknown
        // extension is how a viewer ends up executing something it should not.
        _ => "application/octet-stream",
    };

    /// <summary>Whether the viewer may show this type in place. An allow-list.</summary>
    public static bool RendersInline(string? extension) =>
        Normalise(extension) is "pdf" or "txt" or "jpg" or "jpeg" or "png";

    /// <summary>
    /// The type and disposition for the application's own viewer: inline for the allow-list,
    /// a download as <c>application/octet-stream</c> for everything else.
    /// </summary>
    /// <returns>The content type to serve the bytes with.</returns>
    public static string PrepareForViewer(HttpResponse response, string? extension, string fileName)
    {
        var inline = RendersInline(extension);
        response.Headers.ContentDisposition = $"{(inline ? "inline" : "attachment")}; filename=\"{QuoteSafe(fileName)}\"";
        if (Normalise(extension) != "pdf") response.Headers.ContentSecurityPolicy = SandboxPolicy;
        return inline ? DeclaredTypeFor(extension) : "application/octet-stream";
    }

    /// <summary>
    /// The headers for <c>/api/local/v1</c>, whose type and disposition are a published
    /// contract and do not change. The sandbox policy is an addition, and it is what keeps an
    /// HTML file inert if a consumer ever hands the response to a browser.
    /// </summary>
    /// <returns>The content type the contract promises.</returns>
    public static string PrepareForLocalApi(HttpResponse response, string? extension, string fileName)
    {
        response.Headers.ContentDisposition = $"inline; filename=\"{QuoteSafe(fileName)}\"";
        if (Normalise(extension) != "pdf") response.Headers.ContentSecurityPolicy = SandboxPolicy;
        return DeclaredTypeFor(extension);
    }

    private static string Normalise(string? extension) =>
        (extension ?? "").TrimStart('.').ToLowerInvariant();

    /// <summary>A quote or a line break in a name would end the header value early.</summary>
    private static string QuoteSafe(string name) =>
        new([.. name.Where(c => c is not ('"' or '\r' or '\n' or '\\'))]);
}

/// <summary>
/// Headers every response carries, whatever produced it.
/// </summary>
/// <remarks>
/// <list type="bullet">
/// <item><c>X-Content-Type-Options: nosniff</c> — the declared type is the only type. Without
/// it, a browser may decide a text file or an unlabelled download "looks like" HTML and run it.</item>
/// <item><c>Referrer-Policy: no-referrer</c> — a page reached from inside the application never
/// learns this application's address or port, which is the first thing a page would need in
/// order to aim requests at it.</item>
/// <item>The application's own pages get its CSP as a header as well as the <c>&lt;meta&gt;</c>
/// in index.html: <c>frame-ancestors</c> is ignored in a meta tag, and a header cannot be
/// edited out by anything that rewrites the page.</item>
/// </list>
/// </remarks>
internal static class SecurityHeaders
{
    /// <summary>Kept identical to the meta tag in web/index.html; a test compares them.</summary>
    public const string ApplicationPolicy =
        "default-src 'self'; script-src 'self'; style-src 'self'; font-src 'self'; img-src 'self' data: blob:; " +
        "connect-src 'self'; object-src 'self' blob:; frame-src 'self' blob: chrome-extension:; " +
        "frame-ancestors 'none'; base-uri 'none'; form-action 'none'";

    public static Task InvokeAsync(HttpContext context, RequestDelegate next)
    {
        context.Response.OnStarting(() =>
        {
            var headers = context.Response.Headers;
            headers.XContentTypeOptions = "nosniff";
            headers["Referrer-Policy"] = "no-referrer";

            // The application's own HTML (index.html and the SPA fallback). A document served
            // by the API has set its own, stricter policy already, and keeps it.
            if (string.IsNullOrEmpty(headers.ContentSecurityPolicy)
                && context.Response.ContentType?.StartsWith("text/html", StringComparison.OrdinalIgnoreCase) == true)
            {
                headers.ContentSecurityPolicy = ApplicationPolicy;
            }

            return Task.CompletedTask;
        });

        return next(context);
    }
}
