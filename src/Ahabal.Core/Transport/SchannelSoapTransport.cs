using System.Net;
using System.Net.Security;
using System.Security.Authentication;
using System.Security.Cryptography.X509Certificates;

using Ahabal.Core.Errors;
using Ahabal.Core.Security;

namespace Ahabal.Core.Transport;

/// <summary>
/// The real transport: mutual-TLS to secure.court.gov.il with the smart-card certificate.
///
/// On Windows, .NET's TLS goes through Schannel, which is what makes the card usable at
/// all — OpenSSL-based stacks cannot reach it, which is why the original research tooling
/// had to be PowerShell.
/// </summary>
public sealed class SchannelSoapTransport : ISoapTransport, IDisposable
{
    /// <summary>
    /// One card, one conversation. Concurrent CNG operations against a single smart card
    /// produce duplicate PIN prompts and spurious handshake failures, so every call that
    /// touches the card is serialised. Callers see a queue, not a race.
    /// </summary>
    private readonly SemaphoreSlim _cardGate = new(1, 1);

    private readonly HttpClient _http;
    private readonly string _baseUrl;
    private readonly CardCertificate _card;

    /// <summary>
    /// The card is unlocked before the first request rather than during its handshake.
    /// See CardSession for why: a PIN prompt raised mid-handshake races the server's own
    /// timer, and losing that race looks like a network fault, not a missing PIN.
    /// </summary>
    private bool _unlocked;

    public SchannelSoapTransport(CardCertificate card, string? baseUrl = null)
    {
        ArgumentNullException.ThrowIfNull(card);
        _card = card;
        _baseUrl = (baseUrl ?? AhabalInfo.BaseUrl).TrimEnd('/');

        var cert = card.Certificate;
        var serviceHost = new Uri(_baseUrl).Host;

        var handler = new SocketsHttpHandler
        {
            SslOptions = new SslClientAuthenticationOptions
            {
                // The server blocks SSL3 and TLS 1.0. Without this the handshake fails as a
                // silent timeout rather than an error, which is very hard to diagnose.
                EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13,
                ClientCertificates = [cert],
                // Choose the certificate explicitly. Left to Schannel, a machine with several
                // certificates may offer a different one and get rejected without explanation.
                //
                // And only to the service's own host. A redirect, or anything else that put this
                // handler in front of another server, must not be answered with the card.
                LocalCertificateSelectionCallback = (_, targetHost, _, _, _) =>
                    string.Equals(targetHost, serviceHost, StringComparison.OrdinalIgnoreCase) ? cert : null!,
            },
            // A SOAP service answers; it does not send its caller elsewhere. A redirect followed
            // here would carry the card's handshake to whatever host it named.
            AllowAutoRedirect = false,
            // Hold the TLS session open across calls: re-handshaking re-touches the card and
            // can trigger another PIN prompt, which the middleware's 24h cache would otherwise
            // have spared the user.
            PooledConnectionLifetime = TimeSpan.FromHours(12),
            PooledConnectionIdleTimeout = TimeSpan.FromMinutes(30),
            MaxConnectionsPerServer = 1,
            AutomaticDecompression = DecompressionMethods.All,
        };

        _http = new HttpClient(handler)
        {
            // Per-call cancellation instead: GetDocument legitimately takes minutes on a
            // large PDF, while a list call that hangs for 60s is already wrong.
            Timeout = Timeout.InfiniteTimeSpan,
            // ASMX. Never let the client negotiate HTTP/2.
            DefaultRequestVersion = HttpVersion.Version11,
            DefaultVersionPolicy = HttpVersionPolicy.RequestVersionExact,
        };
    }

    /// <inheritdoc />
    public async Task UnlockAsync(CancellationToken cancellationToken = default)
    {
        // Same gate and same flag as the first call below, so this really is that unlock
        // happening earlier rather than an extra one beside it.
        await _cardGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_unlocked) return;

            CardSession.Unlock(_card, cancellationToken);
            _unlocked = true;
        }
        finally
        {
            _cardGate.Release();
        }
    }

    /// <inheritdoc />
    /// <remarks>
    /// Not taken under the gate. A call in flight when the card comes out is failing anyway, and
    /// the only thing this must guarantee is that the next one unlocks before it handshakes.
    /// </remarks>
    public void ForgetUnlock() => _unlocked = false;

    public async Task<Stream> PostAsync(
        string service,
        string soapAction,
        ReadOnlyMemory<byte> body,
        CancellationToken cancellationToken = default)
    {
        await _cardGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (!_unlocked)
            {
                CardSession.Unlock(_card, cancellationToken);
                _unlocked = true;
            }

            using var request = new HttpRequestMessage(HttpMethod.Post, $"{_baseUrl}/{service}.asmx");
            request.Content = new ReadOnlyMemoryContent(body);
            request.Content.Headers.TryAddWithoutValidation("Content-Type", "text/xml; charset=utf-8");
            request.Headers.TryAddWithoutValidation("SOAPAction", soapAction);

            HttpResponseMessage response;
            try
            {
                response = await _http
                    .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken)
                    .ConfigureAwait(false);
            }
            catch (HttpRequestException ex) when (IsCardFailure(ex))
            {
                throw new CardUnavailableException(
                    "לא ניתן ליצור חיבור מאובטח מול נט המשפט. ודאו שהכרטיס החכם מחובר לקורא. " +
                    "אם הכרטיס הוכנס הרגע, נסו שוב.", ex);
            }

            response.EnsureSuccessStatusCode();

            // Returned open and read incrementally — a document response can be tens of MB,
            // and buffering it here would defeat the streaming reader downstream.
            return await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _cardGate.Release();
        }
    }

    private static bool IsCardFailure(Exception ex)
    {
        for (var e = ex; e is not null; e = e.InnerException!)
        {
            if (e is AuthenticationException) return true;
            if (e.Message.Contains("SSL/TLS", StringComparison.OrdinalIgnoreCase)) return true;
        }
        return false;
    }

    public void Dispose()
    {
        _http.Dispose();
        _cardGate.Dispose();
    }
}
