using System.Text;

using Ahabal.Core.Soap;

namespace Ahabal.Core.Transport;

/// <summary>
/// Serves recorded responses instead of calling the server.
///
/// This is what makes the whole product testable and demoable with no smart card and no
/// live server — which is the situation the project is actually being built in. It wraps
/// each fixture back into a SOAP envelope so the code under test exercises the real
/// unwrapping path rather than a shortcut around it.
/// </summary>
public sealed class FixtureSoapTransport(string fixtureDirectory) : ISoapTransport
{
    /// <summary>Operation name -> fixture file, letting a test choose a scenario.</summary>
    private readonly Dictionary<string, string> _overrides = new(StringComparer.OrdinalIgnoreCase);

    private static readonly Dictionary<string, string> Defaults = new(StringComparer.OrdinalIgnoreCase)
    {
        [Operations.GetDecisionList.Name] = "GetDecisionList.ok.xml",
        [Operations.GetProcessList.Name] = "GetProcessList.ok.xml",
        [Operations.GetProtocolList.Name] = "GetProtocolList.nodata_1868.xml",
        [Operations.GetDocument.Name] = "GetDocument.ok.xml",
        [Operations.GetSystemTable.Name] = "GetSystemTable.rejected_2627.xml",
        [Operations.GetSittingsByCaseId.Name] = "GetSittings.rejected_2627.xml",
    };

    /// <summary>Points an operation at a specific fixture, e.g. an error scenario.</summary>
    public FixtureSoapTransport Use(string operation, string fixtureFile)
    {
        _overrides[operation] = fixtureFile;
        return this;
    }

    public Task<Stream> PostAsync(
        string service,
        string soapAction,
        ReadOnlyMemory<byte> body,
        CancellationToken cancellationToken = default)
    {
        var operation = OperationFromSoapAction(soapAction);

        if (!_overrides.TryGetValue(operation, out var file) &&
            !Defaults.TryGetValue(operation, out file))
        {
            throw new InvalidOperationException(
                $"No fixture registered for operation '{operation}'. " +
                $"Add one to {fixtureDirectory} and register it in FixtureSoapTransport.");
        }

        if (!Directory.Exists(fixtureDirectory))
        {
            throw new DirectoryNotFoundException(
                $"תיקיית נתוני ההדגמה חסרה: {fixtureDirectory}. " +
                "מצב הדגמה דורש אותה; הפעילו את התוכנה במצב רגיל, או התקינו מחדש.");
        }

        var path = Path.Combine(fixtureDirectory, file);
        if (!File.Exists(path)) throw new FileNotFoundException($"Fixture not found: {path}", path);

        var inner = File.ReadAllText(path, Encoding.UTF8);
        var envelope = WrapInSoapEnvelope(operation, inner);

        Stream stream = new MemoryStream(new UTF8Encoding(false).GetBytes(envelope));
        return Task.FromResult(stream);
    }

    internal static string OperationFromSoapAction(string soapAction)
    {
        var trimmed = soapAction.Trim('"');
        var slash = trimmed.LastIndexOf('/');
        return slash >= 0 ? trimmed[(slash + 1)..] : trimmed;
    }

    /// <summary>
    /// Rebuilds the envelope the server would have sent, including the escaping — so the
    /// unwrapper is genuinely exercised rather than bypassed.
    /// </summary>
    internal static string WrapInSoapEnvelope(string operation, string innerXml)
    {
        var escaped = System.Net.WebUtility.HtmlEncode(innerXml);
        return "<?xml version=\"1.0\" encoding=\"utf-8\"?>" +
               "<soap:Envelope xmlns:soap=\"http://schemas.xmlsoap.org/soap/envelope/\">" +
               "<soap:Body>" +
               $"<{operation}Response xmlns=\"{SoapEnvelopeBuilder.Namespace}\">" +
               $"<{operation}Result>{escaped}</{operation}Result>" +
               $"</{operation}Response>" +
               "</soap:Body></soap:Envelope>";
    }
}
