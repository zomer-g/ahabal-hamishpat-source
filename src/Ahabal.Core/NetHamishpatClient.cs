using System.Xml.Linq;

using Ahabal.Core.Codes;
using Ahabal.Core.Models;
using Ahabal.Core.Parsing;
using Ahabal.Core.Soap;
using Ahabal.Core.Transport;

namespace Ahabal.Core;

/// <param name="UserId">
/// The lawyer's ת.ז., sent in every RequestHeader. Must match the certificate's
/// SERIALNUMBER; CertificateResolver.IdMatches checks that before the first call.
/// </param>
public sealed record ClientOptions(string UserId)
{
    /// <summary>
    /// The first call after a PIN entry takes 15-30 seconds (handshake plus card crypto);
    /// later calls run 2-13 seconds. 240s is the documented floor, not a guess.
    /// </summary>
    public TimeSpan ListTimeout { get; init; } = TimeSpan.FromSeconds(240);

    /// <summary>Documents run to tens of megabytes over a slow link.</summary>
    public TimeSpan DocumentTimeout { get; init; } = TimeSpan.FromMinutes(20);

    public CodeTables Codes { get; init; } = CodeTables.Bundled;
}

/// <summary>
/// The typed client for נט המשפט. Owns request construction and response parsing;
/// the network and the smart card live behind <see cref="ISoapTransport"/>.
/// </summary>
public sealed class NetHamishpatClient(ISoapTransport transport, ClientOptions options)
{
    private readonly RequestIdGenerator _requestIds = new();

    public ClientOptions Options { get; } = options;

    /// <summary>
    /// Asks for the card's PIN now, rather than in the middle of the first call.
    /// </summary>
    public Task UnlockCardAsync(CancellationToken ct = default) => transport.UnlockAsync(ct);

    /// <summary>Forgets the card's unlock, because the card has been taken out.</summary>
    public void ForgetCardUnlock() => transport.ForgetUnlock();

    /// <summary>All decisions, instructions and registry notices in a case.</summary>
    public Task<ListResult<Decision>> GetDecisionsAsync(CaseKey caseKey, CancellationToken ct = default) =>
        CallListAsync(Operations.GetDecisionList, RequestData(caseKey),
            doc => ListParsers.ParseDecisions(doc, Options.Codes), Options.ListTimeout, ct);

    /// <summary>Process entities: motions, decisions, orders and party filings.</summary>
    public Task<ListResult<ProcessEntity>> GetProcessEntitiesAsync(CaseKey caseKey, CancellationToken ct = default) =>
        CallListAsync(Operations.GetProcessList, RequestData(caseKey),
            doc => ListParsers.ParseProcessEntities(doc, Options.Codes), Options.ListTimeout, ct);

    /// <summary>Hearing protocols. An empty result here is normal, not a failure.</summary>
    public Task<ListResult<Protocol>> GetProtocolsAsync(CaseKey caseKey, CancellationToken ct = default) =>
        CallListAsync(Operations.GetProtocolList, RequestData(caseKey),
            doc => ListParsers.ParseProtocols(doc, Options.Codes), Options.ListTimeout, ct);

    /// <summary>
    /// Downloads a document, streaming it to <paramref name="output"/>.
    ///
    /// GetAttachments is mandatory despite being absent from the official spec; without it
    /// the server answers 1848. It defaults to false because true routes through an internal
    /// "Bridge" service that frequently fails with 2681.
    /// </summary>
    public async Task<DocumentMetadata> DownloadDocumentAsync(
        long documentId,
        Stream output,
        bool includeAttachments = false,
        CancellationToken ct = default)
    {
        var requestData =
            "<RequestData>" +
            $"<DocumentID>{documentId}</DocumentID>" +
            $"<GetAttachments>{(includeAttachments ? "true" : "false")}</GetAttachments>" +
            "</RequestData>";

        var op = Operations.GetDocument;
        var body = BuildBody(op, requestData);

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(Options.DocumentTimeout);

        await using var response = await transport
            .PostAsync(op.Service, SoapEnvelopeBuilder.SoapActionFor(op.Name), body, timeout.Token)
            .ConfigureAwait(false);

        return await DocumentStreamReader.ExtractAsync(response, output, timeout.Token).ConfigureAwait(false);
    }

    /// <summary>
    /// Downloads a document together with its attachments (נספחים), streaming each file to
    /// the stream <paramref name="openPart"/> returns for it.
    /// </summary>
    /// <remarks>
    /// The only way ממשק בתי תוכנה hands over attachments is GetAttachments=true, which
    /// routes through the "Bridge" service that often fails with 2681. So this is a call of
    /// its own rather than a flag on <see cref="DownloadDocumentAsync"/>: the document itself
    /// is still fetched the way that works, and a Bridge failure here costs the attachments,
    /// never the document.
    /// </remarks>
    public async Task<IReadOnlyList<DocumentPart>> DownloadDocumentPartsAsync(
        long documentId,
        Func<int, Stream?> openPart,
        CancellationToken ct = default)
    {
        var requestData =
            "<RequestData>" +
            $"<DocumentID>{documentId}</DocumentID>" +
            "<GetAttachments>true</GetAttachments>" +
            "</RequestData>";

        var op = Operations.GetDocument;
        var body = BuildBody(op, requestData);

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(Options.DocumentTimeout);

        await using var response = await transport
            .PostAsync(op.Service, SoapEnvelopeBuilder.SoapActionFor(op.Name), body, timeout.Token)
            .ConfigureAwait(false);

        return await DocumentStreamReader.ExtractPartsAsync(response, openPart, timeout.Token).ConfigureAwait(false);
    }

    private static string RequestData(CaseKey caseKey) =>
        $"<RequestData>{caseKey.ToRequestXml()}</RequestData>";

    private ReadOnlyMemory<byte> BuildBody(Operation op, string requestData)
    {
        var inner = SoapEnvelopeBuilder.BuildInner(
            op.RequestRoot ?? throw new InvalidOperationException(
                $"Operation {op.Name} has no known request root."),
            _requestIds.Next(),
            Options.UserId,
            requestData);

        return SoapEnvelopeBuilder.ToBody(SoapEnvelopeBuilder.BuildEnvelope(op.Name, op.ParamName, inner));
    }

    private async Task<T> CallListAsync<T>(
        Operation op,
        string requestData,
        Func<XDocument, T> parse,
        TimeSpan timeoutAfter,
        CancellationToken ct)
    {
        var body = BuildBody(op, requestData);

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(timeoutAfter);

        await using var response = await transport
            .PostAsync(op.Service, SoapEnvelopeBuilder.SoapActionFor(op.Name), body, timeout.Token)
            .ConfigureAwait(false);

        using var reader = new StreamReader(response, System.Text.Encoding.UTF8);
        var soap = await reader.ReadToEndAsync(timeout.Token).ConfigureAwait(false);

        var innerXml = ResponseUnwrapper.ExtractResultText(soap);
        return parse(ResponseUnwrapper.ParseInner(innerXml));
    }
}
