using System.Security.Cryptography;
using System.Text;

using Microsoft.AspNetCore.Http;

namespace Ahabal.Server;

/// <summary>
/// The only thing standing between the local API and everything else on the machine.
///
/// The API can fetch court documents and, once submission is unlocked, file them. A
/// process running as the same user could otherwise reach it just by scanning loopback
/// ports. Five independent checks, all of which must pass:
///
///   1. the connection is from loopback,
///   2. the request carries our per-launch token, compared in constant time,
///   3. the Host header is our own address, and
///   4. any Origin header present is our own origin, and
///   5. any Sec-Fetch-Site the browser sent says the request came from this origin.
///
/// The token is only accepted on the port it was issued for, and nothing is accepted before
/// the host knows its own address.
///
/// The token is minted in memory at launch. It is never written to disk, never passed on
/// a command line, never put in an environment variable, and never handed to page script —
/// WebView2 injects it into outgoing requests, so a compromised page cannot exfiltrate a
/// value it does not hold.
///
/// No CORS policy is registered anywhere, so a cross-origin request from a browser fails
/// before it starts. Checks 3 and 4 additionally close DNS-rebinding, where an attacker
/// resolves a hostname they control to 127.0.0.1 and thereby satisfies check 1.
///
/// There is a second, narrower way in — off unless the lawyer switches it on. A trusted
/// local consumer (the CRM) holding <see cref="IntegrationTokenHeader"/> may issue
/// <c>GET</c> and <c>HEAD</c> requests under <c>/api/local/v1</c>, and nothing else. That
/// is an allow-list of method and path rather than a list of things to block: a route added
/// tomorrow is refused to that token until someone decides otherwise, which is the only
/// ordering that stays safe as this application grows.
/// </summary>
public sealed class LoopbackGuard
{
    public const string TokenHeader = "X-Ahabal-Token";

    /// <summary>The integration consumer's header. A different header for a different key,
    /// so a request can never be ambiguous about which of the two it is claiming.</summary>
    public const string IntegrationTokenHeader = "X-Ahabal-Local-Token";

    /// <summary>The one path prefix the integration token can reach.</summary>
    public const string IntegrationPathPrefix = "/api/local/v1";

    private readonly byte[] _token;
    private byte[]? _integrationToken;
    private string? _integrationTokenText;

    public LoopbackGuard()
    {
        Token = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));
        _token = Encoding.UTF8.GetBytes(Token);
    }

    /// <summary>256 bits of entropy, valid for this process only.</summary>
    public string Token { get; }

    /// <summary>Set once Kestrel has been told which port the OS gave it.</summary>
    /// <remarks>
    /// Until it is set, every request is refused. Kestrel is already accepting connections
    /// for the moment between binding and this assignment, and a check that is skipped while
    /// its reference value is missing is a check that fails open. Nothing legitimate holds
    /// the token before the host has finished starting, so refusing costs nothing.
    /// </remarks>
    public string? ExpectedHost
    {
        get => _expectedHost;
        set
        {
            _expectedHost = value;
            _expectedPort = PortOf(value);
        }
    }

    private string? _expectedHost;
    private int? _expectedPort;
    private int? _integrationPort;

    /// <summary>
    /// The authority of the fixed integration port, when one is listening.
    /// </summary>
    /// <remarks>
    /// A second accepted Host, not a replacement: the shell keeps talking to the random
    /// port, and a consumer that only knows the fixed one would otherwise fail check 3
    /// after passing every other check.
    /// </remarks>
    public string? IntegrationHost
    {
        get => _integrationHost;
        set
        {
            _integrationHost = value;
            _integrationPort = PortOf(value);
        }
    }

    private string? _integrationHost;

    /// <summary>
    /// The integration key, or null when the feature is off.
    /// </summary>
    /// <remarks>
    /// Settable at runtime, and that is the point: the socket cannot be unbound without
    /// restarting the host, so switching the feature off has to stop the token from being
    /// accepted rather than stop it from being reachable. Clearing this is what makes
    /// "revoke" immediate.
    /// </remarks>
    public string? IntegrationToken
    {
        get => _integrationTokenText;
        set
        {
            _integrationTokenText = string.IsNullOrWhiteSpace(value) ? null : value;
            _integrationToken = _integrationTokenText is null
                ? null
                : Encoding.UTF8.GetBytes(_integrationTokenText);
        }
    }

    public async Task InvokeAsync(HttpContext context, RequestDelegate next)
    {
        var remote = context.Connection.RemoteIpAddress;
        if (remote is null || !System.Net.IPAddress.IsLoopback(remote))
        {
            await Deny(context, "remote");
            return;
        }

        if (ExpectedHost is null || !IsExpectedHost(context.Request.Host.Value))
        {
            await Deny(context, "host");
            return;
        }

        // Absent Origin stays acceptable, and has to be: the integration consumer is a
        // process rather than a browser, and nothing but a browser sends this header.
        var origin = context.Request.Headers.Origin.ToString();
        if (!string.IsNullOrEmpty(origin) && !IsExpectedOrigin(origin))
        {
            await Deny(context, "origin");
            return;
        }

        // What the browser itself says about where the request came from. Sent by Chromium on
        // every request, and not settable by page script. A page from anywhere else — one a
        // link inside a filed document navigated to, say — can still make a GET with no
        // Origin header (an <img>, a <link>), and WebView2 would attach the token to it; this
        // is what refuses it. A process sends no such header at all, so the integration
        // consumer is unaffected.
        var fetchSite = context.Request.Headers["Sec-Fetch-Site"].ToString();
        if (!string.IsNullOrEmpty(fetchSite) && !IsOwnFetchSite(fetchSite))
        {
            await Deny(context, "fetch-site");
            return;
        }

        // Each key belongs to one socket. The launch token is the shell's, on the random port
        // nobody else is told; the integration key is the consumer's, on the fixed one. Accepting
        // either on the other's port is not something anything needs, and it would make the fixed,
        // documented port a second door for the far more powerful launch token.
        // docs/SECURITY-AUDIT.md, S19.
        var localPort = context.Connection.LocalPort;

        if (localPort == _expectedPort && HasValidToken(context))
        {
            await next(context);
            return;
        }

        if (_integrationPort is not null && localPort == _integrationPort && HasValidIntegrationToken(context))
        {
            if (IsIntegrationRequest(context.Request))
            {
                await next(context);
                return;
            }

            // The key is genuine and the request is outside what it may do. Named
            // separately from a bad token because it is a different mistake, and the
            // consumer that made it can only fix it by asking for something else.
            await Deny(context, "scope");
            return;
        }

        await Deny(context, "token");
    }

    private static int? PortOf(string? authority) =>
        authority is not null && Uri.TryCreate($"http://{authority}", UriKind.Absolute, out var parsed)
            ? parsed.Port
            : null;

    /// <summary>"same-origin" from our own pages, "none" for the shell's own navigation.</summary>
    private static bool IsOwnFetchSite(string value) =>
        value.Equals("same-origin", StringComparison.OrdinalIgnoreCase)
        || value.Equals("none", StringComparison.OrdinalIgnoreCase);

    private bool IsExpectedHost(string? host) =>
        string.Equals(host, ExpectedHost, StringComparison.OrdinalIgnoreCase)
        || (IntegrationHost is not null
            && string.Equals(host, IntegrationHost, StringComparison.OrdinalIgnoreCase));

    private bool IsExpectedOrigin(string origin) =>
        string.Equals(origin, $"http://{ExpectedHost}", StringComparison.OrdinalIgnoreCase)
        || (IntegrationHost is not null
            && string.Equals(origin, $"http://{IntegrationHost}", StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// Whether this is one of the requests the integration key is allowed to make.
    /// </summary>
    /// <remarks>
    /// An allow-list of method and path. Read verbs only, and only under the versioned
    /// local query surface — which answers from disk, never reaches נט המשפט, never touches
    /// the card and starts nothing. Everything else in this application is refused to that
    /// key, including routes that do not exist yet.
    /// </remarks>
    private static bool IsIntegrationRequest(HttpRequest request) =>
        (HttpMethods.IsGet(request.Method) || HttpMethods.IsHead(request.Method))
        && request.Path.StartsWithSegments(IntegrationPathPrefix, StringComparison.OrdinalIgnoreCase);

    private bool HasValidToken(HttpContext context) =>
        Matches(context.Request.Headers[TokenHeader].ToString(), _token);

    private bool HasValidIntegrationToken(HttpContext context) =>
        _integrationToken is not null
        && Matches(context.Request.Headers[IntegrationTokenHeader].ToString(), _integrationToken);

    private static bool Matches(string supplied, byte[] expected)
    {
        if (string.IsNullOrEmpty(supplied)) return false;

        var bytes = Encoding.UTF8.GetBytes(supplied);
        // Constant time: a length-sensitive or short-circuiting comparison would leak the
        // token a byte at a time to a local process that can time its own requests.
        return CryptographicOperations.FixedTimeEquals(bytes, expected);
    }

    private static async Task Deny(HttpContext context, string reason)
    {
        context.Response.StatusCode = StatusCodes.Status403Forbidden;
        context.Response.ContentType = "text/plain; charset=utf-8";
        // The reason names which check failed, for our own diagnostics. It reveals nothing
        // an attacker could not already determine by trying each one.
        await context.Response.WriteAsync($"forbidden ({reason})");
    }
}
