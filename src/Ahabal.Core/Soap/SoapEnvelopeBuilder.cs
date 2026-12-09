using System.Net;
using System.Text;

namespace Ahabal.Core.Soap;

/// <summary>
/// Builds the two-layer request that נט המשפט expects: a SOAP envelope whose single
/// string parameter carries an HTML-escaped XML document.
///
/// This is a direct port of the PowerShell function in the research repo
/// (docs/CLAUDE_HANDOFF.md §5) that is proven against the live server. Every quirk below
/// is load-bearing and was established by trial against the server, not by reading the
/// 2018 spec — which is wrong on several of these points.
/// </summary>
public static class SoapEnvelopeBuilder
{
    public const string Namespace = "http://tempuri.org/";

    /// <summary>
    /// "תז". Built from code points rather than written as a literal so that no editor,
    /// git filter, or console codepage can quietly mangle it — a corrupted UserType is
    /// error 2594, and it is not obvious from looking at the source.
    /// </summary>
    public static readonly string UserTypeIdCard = new([(char)0x05EA, (char)0x05D6]);

    /// <summary>Builds the inner request document (before escaping).</summary>
    public static string BuildInner(string requestRoot, int requestId, string userId, string requestDataXml)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(requestRoot);
        ArgumentException.ThrowIfNullOrWhiteSpace(userId);

        return "<?xml version=\"1.0\" encoding=\"utf-8\"?>" +
               $"<{requestRoot}>" +
               "<RequestHeader>" +
               $"<RequestId>{requestId}</RequestId>" +
               $"<UserType>{UserTypeIdCard}</UserType>" +
               $"<UserId>{userId}</UserId>" +
               "</RequestHeader>" +
               requestDataXml +
               $"</{requestRoot}>";
    }

    /// <summary>Wraps an already-built inner document in the SOAP envelope.</summary>
    public static string BuildEnvelope(string operation, string paramName, string innerXml)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(operation);
        ArgumentException.ThrowIfNullOrWhiteSpace(paramName);

        // WebUtility.HtmlEncode escapes < > & " ' and the 160-255 range, and leaves
        // everything above 255 alone — so Hebrew passes through as literal characters,
        // matching what the PowerShell reference sends. That is precisely why the body
        // must then go out as explicit UTF-8 bytes. Asserted in SoapEnvelopeBuilderTests.
        var escaped = WebUtility.HtmlEncode(innerXml);

        return "<?xml version=\"1.0\" encoding=\"utf-8\"?>" +
               "<soap:Envelope xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\" " +
               "xmlns:xsd=\"http://www.w3.org/2001/XMLSchema\" " +
               "xmlns:soap=\"http://schemas.xmlsoap.org/soap/envelope/\">" +
               "<soap:Body>" +
               $"<{operation} xmlns=\"{Namespace}\">" +
               $"<{paramName}>{escaped}</{paramName}>" +
               $"</{operation}>" +
               "</soap:Body></soap:Envelope>";
    }

    /// <summary>
    /// Produces the exact bytes to POST. Never hand the envelope to an HTTP client as a
    /// string: the server rejects anything but explicit UTF-8, and a BOM breaks it too.
    /// </summary>
    public static byte[] ToBody(string envelope) => new UTF8Encoding(false).GetBytes(envelope);

    public static string SoapActionFor(string operation) => $"\"{Namespace}{operation}\"";
}
