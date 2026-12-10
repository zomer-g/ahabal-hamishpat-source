using System.Xml;
using System.Xml.Linq;

using Ahabal.Core.Errors;

namespace Ahabal.Core.Soap;

/// <summary>The header every response carries, whatever its root element is called.</summary>
/// <param name="MessageId">
/// Empty or "0" means success. "1868" means the query was valid and matched nothing —
/// that is an empty result, not a failure, and treating it as an error is the single
/// easiest way to make this client look broken on a perfectly normal case.
/// </param>
public sealed record ResponseHeader(string? RequestId, string MessageId, string? MessageDesc)
{
    public bool IsSuccess => string.IsNullOrEmpty(MessageId) || MessageId == "0";
    public bool IsEmptyResult => MessageId == "1868";
}

public static class ResponseUnwrapper
{
    /// <summary>
    /// Pulls the inner XML document out of a SOAP response.
    ///
    /// The result element is located positionally — Body's first child, then its first
    /// child — never by name. Response root names are not predictable: GetProtocolList
    /// answers with &lt;Message Type="GetProtocol"&gt;, and the locked services answer
    /// with &lt;GetPartiesByCaseResponse&gt; regardless of what was asked.
    /// </summary>
    public static string ExtractResultText(string soapResponse)
    {
        var doc = new XmlDocument { PreserveWhitespace = false, XmlResolver = null };

        try
        {
            // No DTD, ever. A SOAP response has no business carrying one, and a document that
            // declares entities can expand a few kilobytes into gigabytes in memory. The
            // streaming reader for documents already refuses them; this is the same rule for
            // everything else.
            using var reader = XmlReader.Create(
                new StringReader(soapResponse),
                new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null });
            doc.Load(reader);
        }
        catch (XmlException ex)
        {
            // A page served in place of the service. Its title is the one thing worth keeping
            // from it — enough to tell maintenance from a block — and nothing else of it.
            var title = System.Text.RegularExpressions.Regex.Match(
                soapResponse, "<title[^>]*>([^<]{1,120})</title>",
                System.Text.RegularExpressions.RegexOptions.IgnoreCase).Groups[1].Value.Trim();

            throw new ApiNotAnsweringException(title.Length > 0 ? title : null, ex);
        }

        var body = doc.DocumentElement?
            .GetElementsByTagName("Body", "http://schemas.xmlsoap.org/soap/envelope/")
            .Cast<XmlNode>()
            .FirstOrDefault()
            ?? throw new InvalidOperationException("SOAP response has no Body element.");

        var response = body.ChildNodes.Cast<XmlNode>().FirstOrDefault(n => n.NodeType == XmlNodeType.Element)
            ?? throw new InvalidOperationException("SOAP Body is empty.");

        var result = response.ChildNodes.Cast<XmlNode>().FirstOrDefault(n => n.NodeType == XmlNodeType.Element)
            ?? throw new InvalidOperationException($"<{response.LocalName}> carried no result element.");

        return StripBom(result.InnerText);
    }

    /// <summary>Parses the inner document. Every recorded response starts with a BOM.</summary>
    public static XDocument ParseInner(string innerXml) => XDocument.Parse(StripBom(innerXml));

    /// <summary>
    /// Reads the response header. Located by local name, because the namespace and the
    /// root element vary between services.
    /// </summary>
    public static ResponseHeader ReadHeader(XDocument inner)
    {
        var header = inner.Descendants().FirstOrDefault(e => e.Name.LocalName == "ResponseHeader");

        string? Field(string name) =>
            header?.Elements().FirstOrDefault(e => e.Name.LocalName == name)?.Value.Trim();

        return new ResponseHeader(Field("RequestId"), Field("MessageId") ?? string.Empty, Field("MessageDesc"));
    }

    /// <summary>
    /// Throws the typed exception matching the server's code. Success and 1868 both
    /// return without throwing; callers distinguish them via <see cref="ResponseHeader.IsEmptyResult"/>.
    /// </summary>
    public static void ThrowIfError(ResponseHeader header)
    {
        if (header.IsSuccess || header.IsEmptyResult) return;

        var id = header.MessageId;
        var desc = header.MessageDesc;

        throw id switch
        {
            "1848" => new MissingRequiredFieldException(id, desc),
            "1849" => new InvalidFieldValueException(id, desc),
            "2594" => new EncodingRejectedException(id, desc),
            "2627" => new PayloadRejectedException(id, desc),
            "2681" => new BridgeErrorException(id, desc),
            "5533" => new UnknownRequestRootException(id, desc),
            // Confirmed live: "המשתמש אינו מורשה לתיק". The certificate authenticated
            // fine — this is a per-case authorisation answer, not a fault.
            "5893" => new CaseNotPermittedException(id, desc),
            // The server's MessageDesc is already Hebrew and already user-facing, so an
            // unrecognised code is still worth showing rather than swallowing.
            _ => new NetHamishpatException(id, desc,
                string.IsNullOrWhiteSpace(desc) ? $"נט המשפט החזיר שגיאה {id}." : desc),
        };
    }

    private static string StripBom(string value) =>
        value.Length > 0 && value[0] == '﻿' ? value[1..] : value;
}
