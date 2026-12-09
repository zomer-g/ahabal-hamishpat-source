using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Xml.Linq;

using Ahabal.Core.Security;
using Ahabal.Core.Soap;
using Ahabal.Core.Storage;
using Ahabal.Core.Transport;

namespace Ahabal.Core.Security;

/// <summary>What one variant produced. Every field here is a signal channel.</summary>
public sealed record ProbeResult
{
    public required int VariantId { get; init; }
    public required string VariantName { get; init; }
    public required int RequestId { get; init; }

    public string? MessageId { get; init; }
    public string? MessageDesc { get; init; }

    /// <summary>
    /// The root element the server answered with. The locked services normally reply
    /// &lt;GetPartiesByCaseResponse&gt; — a generic fallback. Anything else means the
    /// payload reached the real handler.
    /// </summary>
    public string? ResponseRoot { get; init; }

    /// <summary>
    /// Whether the server echoed our RequestId. It does so even while rejecting, which is
    /// how we know 2627 is not a parse failure — and a variant that starts echoing when
    /// earlier ones did not has got further.
    /// </summary>
    public bool RequestIdEchoed { get; init; }

    public int ResponseLength { get; init; }
    public long ElapsedMs { get; init; }
    public string? TransportError { get; init; }

    /// <summary>
    /// The whole point of the run. The server answers 2627 to everything we have ever
    /// sent, so <em>any</em> other MessageId — even a different error — means the envelope
    /// was accepted and we are now in field validation. That is the finish line for this
    /// milestone, not a successful data fetch.
    /// </summary>
    public bool IsBreakthrough =>
        TransportError is null && MessageId is not null && MessageId != "2627";
}

/// <summary>
/// Runs the signature variant matrix against a locked service and records what came back.
///
/// Discipline that makes the results trustworthy:
///
///   * one process, one PIN entry for the whole campaign;
///   * a known-good control call before the first variant and after the last, plus every
///     ten — if the trailing control fails, the run is void, because a dead card session
///     looks exactly like a rejected signature;
///   * a deterministic RequestId per variant, so an echoed id names the variant;
///   * one signature per variant, since each ComputeSignature is a card operation costing
///     seconds.
///
/// It targets SystemTableSI by default: read-only, case-independent, and small enough to
/// eyeball. Never point the first run at SubmitDocInSubmissionTask — a wrong filing to a
/// real court file cannot be undone.
/// </summary>
public sealed class SignatureProbe(
    ISoapTransport transport,
    CardCertificate card,
    string userId)
{
    /// <summary>The smallest, most deterministic locked call available.</summary>
    private const string DefaultTable = "rt_DocumentType";

    public async Task<IReadOnlyList<ProbeResult>> RunAsync(
        Operation target,
        IReadOnlyList<SignatureVariant>? variants = null,
        string tableName = DefaultTable,
        IProgress<ProbeResult>? progress = null,
        CancellationToken cancellationToken = default)
    {
        if (target.Name == Operations.SubmitDocInSubmissionTask.Name)
        {
            throw new InvalidOperationException(
                "Refusing to probe SubmitDocInSubmissionTask. A submission to a real case " +
                "cannot be undone; prove signing on a read-only service first.");
        }

        variants ??= SignatureVariant.Matrix;
        var results = new List<ProbeResult>();

        if (!await ControlCallSucceedsAsync(cancellationToken).ConfigureAwait(false))
        {
            throw new InvalidOperationException(
                "The control call failed before the run started. Fix the card session first — " +
                "results from a dead session are indistinguishable from rejected signatures.");
        }

        for (var i = 0; i < variants.Count; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var result = await RunVariantAsync(target, variants[i], tableName, cancellationToken)
                .ConfigureAwait(false);

            results.Add(result);
            progress?.Report(result);

            // Re-validate the session periodically. Without this a card that dies at
            // variant 3 silently produces nine more meaningless rejections.
            if ((i + 1) % 10 == 0 &&
                !await ControlCallSucceedsAsync(cancellationToken).ConfigureAwait(false))
            {
                throw new InvalidOperationException(
                    $"The control call failed after variant {variants[i].Id}. Everything from " +
                    "the previous control onward is void.");
            }
        }

        if (!await ControlCallSucceedsAsync(cancellationToken).ConfigureAwait(false))
        {
            throw new InvalidOperationException(
                "The trailing control call failed. The whole run is void.");
        }

        return results;
    }

    private async Task<ProbeResult> RunVariantAsync(
        Operation target, SignatureVariant variant, string tableName, CancellationToken ct)
    {
        var payload = SoapEnvelopeBuilder.BuildInner(
            target.RequestRoot!, variant.RequestId, userId,
            $"<RequestData><TableName>{tableName}</TableName></RequestData>");

        var stopwatch = Stopwatch.StartNew();
        try
        {
            var signed = XmlDsigSigner.Sign(payload, card.Certificate, variant);
            var encoded = XmlDsigSigner.EncodeForMessage(signed, variant.Encoding);

            var envelope =
                "<?xml version=\"1.0\" encoding=\"utf-8\"?>" +
                "<soap:Envelope xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\" " +
                "xmlns:xsd=\"http://www.w3.org/2001/XMLSchema\" " +
                "xmlns:soap=\"http://schemas.xmlsoap.org/soap/envelope/\">" +
                "<soap:Body>" +
                $"<{target.Name} xmlns=\"{SoapEnvelopeBuilder.Namespace}\">" +
                $"<{target.ParamName}>{encoded}</{target.ParamName}>" +
                $"</{target.Name}>" +
                "</soap:Body></soap:Envelope>";

            await using var response = await transport
                .PostAsync(target.Service, SoapEnvelopeBuilder.SoapActionFor(target.Name),
                    SoapEnvelopeBuilder.ToBody(envelope), ct)
                .ConfigureAwait(false);

            using var reader = new StreamReader(response, Encoding.UTF8);
            var soap = await reader.ReadToEndAsync(ct).ConfigureAwait(false);
            stopwatch.Stop();

            var inner = ResponseUnwrapper.ParseInner(ResponseUnwrapper.ExtractResultText(soap));
            var header = ResponseUnwrapper.ReadHeader(inner);

            return new ProbeResult
            {
                VariantId = variant.Id,
                VariantName = variant.Name,
                RequestId = variant.RequestId,
                MessageId = header.MessageId,
                MessageDesc = header.MessageDesc,
                ResponseRoot = inner.Root?.Name.LocalName,
                RequestIdEchoed = header.RequestId == variant.RequestId.ToString(CultureInfo.InvariantCulture),
                ResponseLength = soap.Length,
                ElapsedMs = stopwatch.ElapsedMilliseconds,
            };
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            stopwatch.Stop();
            return new ProbeResult
            {
                VariantId = variant.Id,
                VariantName = variant.Name,
                RequestId = variant.RequestId,
                ElapsedMs = stopwatch.ElapsedMilliseconds,
                TransportError = ex.Message,
            };
        }
    }

    /// <summary>
    /// A call we know works, used to prove the card session is alive. Any answer at all —
    /// including "no such case" — proves the session; only a transport failure does not.
    /// </summary>
    private async Task<bool> ControlCallSucceedsAsync(CancellationToken ct)
    {
        try
        {
            var client = new NetHamishpatClient(transport, new ClientOptions(userId));
            await client.GetDecisionsAsync(new Models.CaseKey.New(12345, 5, 2026), ct).ConfigureAwait(false);
            return true;
        }
        catch (Errors.NetHamishpatException)
        {
            return true;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// Writes the run to a CSV under %LOCALAPPDATA%. Kept out of the repo by .gitignore:
    /// a probe log contains real request payloads carrying the lawyer's ID number.
    /// </summary>
    public static string WriteReport(IReadOnlyList<ProbeResult> results, string label)
    {
        var directory = Path.Combine(AppPaths.Root, "siglab");
        Directory.CreateDirectory(directory);

        var path = Path.Combine(directory, $"run-{label}.csv");
        var csv = new StringBuilder()
            .AppendLine("variantId,variantName,requestId,messageId,messageDesc,responseRoot," +
                        "requestIdEchoed,responseLength,elapsedMs,transportError,breakthrough");

        foreach (var r in results)
        {
            csv.Append(r.VariantId).Append(',')
               .Append(Quote(r.VariantName)).Append(',')
               .Append(r.RequestId).Append(',')
               .Append(Quote(r.MessageId)).Append(',')
               .Append(Quote(r.MessageDesc)).Append(',')
               .Append(Quote(r.ResponseRoot)).Append(',')
               .Append(r.RequestIdEchoed).Append(',')
               .Append(r.ResponseLength).Append(',')
               .Append(r.ElapsedMs).Append(',')
               .Append(Quote(r.TransportError)).Append(',')
               .Append(r.IsBreakthrough)
               .AppendLine();
        }

        File.WriteAllText(path, csv.ToString(), new UTF8Encoding(true));
        return path;
    }

    private static string Quote(string? value) =>
        value is null ? string.Empty : $"\"{value.Replace("\"", "\"\"")}\"";
}
