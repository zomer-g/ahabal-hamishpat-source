using System.Text.Json;
using System.Text.Json.Nodes;

using Microsoft.Web.WebView2.Core;

namespace Ahabal.Shell;

/// <summary>One request and its response, as the browser actually made it.</summary>
public sealed class RecordedExchange
{
    public required string Url { get; set; }
    public required string Method { get; set; }
    public string? ResourceType { get; set; }

    public int Status { get; set; }
    public string? MimeType { get; set; }

    /// <summary>
    /// The form body. This is where a WebForms postback lives: __EVENTTARGET,
    /// __EVENTARGUMENT and the ViewState that gives them meaning. Reading it is the
    /// difference between knowing which control was clicked and inferring it from markup.
    /// </summary>
    public string? RequestBody { get; set; }

    public string? ResponseBody { get; set; }
    public bool ResponseTruncated { get; set; }
    public DateTimeOffset At { get; set; } = DateTimeOffset.Now;
}

/// <summary>
/// Records the portal's network traffic while a person drives the browser.
///
/// Every postback target in this application so far was inferred from the DOM — read out
/// of an onclick, matched by label, confirmed by trying it. That works, and it cost
/// several live runs and several of the lawyer's PIN entries to converge, because markup
/// says what a control might do and only the request says what it did.
///
/// This inverts it. The lawyer opens the screens they actually want, and what the browser
/// sent and received is written down: the form fields of every postback, the JSON of every
/// page method, the status of everything. Automation is then built from a transcript
/// rather than from a hypothesis.
///
/// It reads Chromium's own DevTools Protocol — the same Network domain the browser
/// extension is built on — so it sees exactly what a person watching the network tab sees.
/// </summary>
public sealed class PortalRecorder
{
    private readonly Dictionary<string, RecordedExchange> _byRequestId = [];
    private readonly List<RecordedExchange> _finished = [];
    private readonly Lock _gate = new();

    /// <summary>
    /// Bodies larger than this are recorded as truncated.
    ///
    /// A portal page is hundreds of kilobytes of ViewState, and keeping all of it would
    /// make the recording enormous while adding nothing — the opaque blob is not what
    /// matters. But 20KB proved too mean: a folder page's grid definitions sit past it,
    /// so a recording could show which screen was opened and not what its columns were.
    /// </summary>
    private const int MaxBody = 120_000;

    /// <summary>
    /// JSON and XML get far more room than markup.
    ///
    /// A page method's answer is the payload itself and is worth having whole; a WebForms
    /// page is mostly ViewState, where more bytes buy nothing.
    /// </summary>
    private const int MaxDataBody = 400_000;

    public IReadOnlyList<RecordedExchange> Exchanges
    {
        get { lock (_gate) return [.. _finished]; }
    }

    /// <summary>
    /// Starts recording one browser window, alongside any already being recorded.
    ///
    /// More than one window matters here: the portal opens documents in a popup, and a
    /// popup has its own engine. Recording only the window we opened captures the click
    /// that requests a document and none of the traffic that fetches it.
    /// </summary>
    public async Task AttachAsync(CoreWebView2 core)
    {
        await core.CallDevToolsProtocolMethodAsync("Network.enable", "{}");

        var willBeSent = core.GetDevToolsProtocolEventReceiver("Network.requestWillBeSent");
        willBeSent.DevToolsProtocolEventReceived += (_, args) => OnRequest(args.ParameterObjectAsJson);

        var received = core.GetDevToolsProtocolEventReceiver("Network.responseReceived");
        received.DevToolsProtocolEventReceived += (_, args) => OnResponse(args.ParameterObjectAsJson);

        var finished = core.GetDevToolsProtocolEventReceiver("Network.loadingFinished");
        finished.DevToolsProtocolEventReceived += async (_, args) =>
            await OnFinishedAsync(core, args.ParameterObjectAsJson);
    }

    private void OnRequest(string json)
    {
        try
        {
            var root = JsonNode.Parse(json)!;
            var request = root["request"]!;
            var url = request["url"]?.GetValue<string>() ?? string.Empty;

            // Only the portal, and only things that carry meaning. Images, stylesheets and
            // fonts are most of the traffic and none of the information.
            if (!url.Contains("court.gov.il", StringComparison.OrdinalIgnoreCase)) return;

            var type = root["type"]?.GetValue<string>();
            if (type is "Image" or "Font" or "Stylesheet" or "Media") return;

            var exchange = new RecordedExchange
            {
                Url = url,
                Method = request["method"]?.GetValue<string>() ?? "GET",
                ResourceType = type,
                RequestBody = Trim(request["postData"]?.GetValue<string>()),
            };

            lock (_gate) _byRequestId[root["requestId"]!.GetValue<string>()] = exchange;
        }
        catch
        {
            // A recorder that throws on one malformed event stops recording the rest.
        }
    }

    private void OnResponse(string json)
    {
        try
        {
            var root = JsonNode.Parse(json)!;
            var id = root["requestId"]!.GetValue<string>();

            lock (_gate)
            {
                if (!_byRequestId.TryGetValue(id, out var exchange)) return;

                var response = root["response"]!;
                exchange.Status = response["status"]?.GetValue<int>() ?? 0;
                exchange.MimeType = response["mimeType"]?.GetValue<string>();
            }
        }
        catch { }
    }

    private async Task OnFinishedAsync(CoreWebView2 core, string json)
    {
        try
        {
            var id = JsonNode.Parse(json)!["requestId"]!.GetValue<string>();

            RecordedExchange? exchange;
            lock (_gate)
            {
                if (!_byRequestId.Remove(id, out exchange)) return;
                _finished.Add(exchange);
            }

            // The body has to be asked for here and not later. Chromium keeps response
            // bodies only briefly, and a request for one after eviction returns an error
            // rather than the content.
            if (exchange.MimeType is not null && IsWorthKeeping(exchange.MimeType))
            {
                var body = await core.CallDevToolsProtocolMethodAsync(
                    "Network.getResponseBody",
                    JsonSerializer.Serialize(new { requestId = id }));

                var text = JsonNode.Parse(body)?["body"]?.GetValue<string>();
                var cap = exchange.MimeType.Contains("json", StringComparison.OrdinalIgnoreCase)
                          || exchange.MimeType.Contains("xml", StringComparison.OrdinalIgnoreCase)
                    ? MaxDataBody
                    : MaxBody;

                exchange.ResponseBody = text is null || text.Length <= cap ? text : text[..cap];
                exchange.ResponseTruncated = text is not null && text.Length > cap;
            }
        }
        catch { }
    }

    /// <summary>
    /// Whether a response's content is worth keeping.
    ///
    /// HTML is kept because a WebForms postback answers with the whole page, and that is
    /// where the result of a click actually is.
    ///
    /// Script files are deliberately not kept. They were the great majority of one
    /// session's traffic — 221 of 278 requests — and their only value was that page method
    /// names appear inside them. The recording now shows those methods actually being
    /// called, which is better evidence at a fraction of the size.
    /// </summary>
    private static bool IsWorthKeeping(string mimeType) =>
        mimeType.Contains("json", StringComparison.OrdinalIgnoreCase)
        || mimeType.Contains("xml", StringComparison.OrdinalIgnoreCase)
        || mimeType.Contains("html", StringComparison.OrdinalIgnoreCase)
        || mimeType.Contains("text/plain", StringComparison.OrdinalIgnoreCase);

    private static string? Trim(string? value) =>
        value is null ? null : value.Length <= MaxBody ? value : value[..MaxBody];
}
