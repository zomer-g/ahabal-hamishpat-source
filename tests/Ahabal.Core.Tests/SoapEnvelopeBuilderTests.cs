using System.Text;

using Ahabal.Core.Models;
using Ahabal.Core.Soap;

using Xunit;

namespace Ahabal.Core.Tests;

/// <summary>
/// Guards the request format. Every assertion here corresponds to a rule that was
/// established by watching the live server reject something, and each has a specific
/// error code attached to getting it wrong.
/// </summary>
public class SoapEnvelopeBuilderTests
{
    [Fact]
    public void UserType_is_exactly_the_two_hebrew_letters()
    {
        // A corrupted UserType is error 2594, and it is invisible in a diff.
        Assert.Equal("תז", SoapEnvelopeBuilder.UserTypeIdCard);
        Assert.Equal(2, SoapEnvelopeBuilder.UserTypeIdCard.Length);
    }

    [Fact]
    public void HtmlEncode_leaves_hebrew_alone_but_escapes_markup()
    {
        // The whole "send explicit UTF-8 bytes" rule only matters because Hebrew survives
        // HtmlEncode as literal characters. If a future runtime started escaping it to
        // numeric entities the encoding rule would become moot — and, more importantly,
        // the bytes would stop matching what the proven PowerShell reference sends.
        var inner = SoapEnvelopeBuilder.BuildInner("GetDecisionRequest", 42, "012345678", "<RequestData/>");
        var envelope = SoapEnvelopeBuilder.BuildEnvelope("GetDecisionList", "strRequestXML", inner);

        Assert.Contains("תז", envelope);
        Assert.DoesNotContain("&#1514;", envelope);
        Assert.Contains("&lt;GetDecisionRequest&gt;", envelope);
        Assert.DoesNotContain("<GetDecisionRequest>", envelope);
    }

    [Fact]
    public void Body_is_utf8_without_a_bom()
    {
        var body = SoapEnvelopeBuilder.ToBody("<a>ת</a>");

        Assert.NotEqual(0xEF, body[0]);   // no BOM
        Assert.Equal("<a>ת</a>", new UTF8Encoding(false).GetString(body));
    }

    [Fact]
    public void Request_id_is_an_int_not_a_guid()
    {
        var inner = SoapEnvelopeBuilder.BuildInner("GetDecisionRequest", 203283873, "012345678", "<RequestData/>");
        Assert.Contains("<RequestId>203283873</RequestId>", inner);
    }

    [Fact]
    public void Request_ids_stay_inside_int32_and_increase()
    {
        var generator = new RequestIdGenerator();
        var first = generator.Next();
        var second = generator.Next();

        Assert.True(second > first);
        Assert.InRange(first, 1, int.MaxValue);
    }

    [Fact]
    public void SoapAction_is_quoted()
    {
        // The server wants the quotes. Sending it bare fails the routing, not the payload.
        Assert.Equal("\"http://tempuri.org/GetDecisionList\"",
            SoapEnvelopeBuilder.SoapActionFor("GetDecisionList"));
    }

    [Fact]
    public void Case_year_is_always_four_digits_in_the_request()
    {
        // Two digits is error 1849, and the 2018 spec is wrong on this point.
        var key = new CaseKey.New(12345, 5, 2026);
        Assert.Contains("<CaseYear>2026</CaseYear>", key.ToRequestXml());
        Assert.DoesNotContain("<CaseYear>26</CaseYear>", key.ToRequestXml());
    }

    [Theory]
    [InlineData("GetProcessList", "GetProcessListRequest")]
    [InlineData("GetDecisionList", "GetDecisionRequest")]
    [InlineData("GetProtocolList", "GetProtocolRequest")]
    [InlineData("GetDocument", "GetDocumentRequest")]
    public void Request_roots_match_the_live_tested_table(string operation, string expectedRoot)
    {
        // GetProcessList needs the full GetProcessListRequest. The abbreviated form yields
        // error 5533, whose text blames RequestId and sends you looking in the wrong place.
        var op = Operations.All.Single(o => o.Name == operation);
        Assert.Equal(expectedRoot, op.RequestRoot);
    }

    [Theory]
    [InlineData("GetDecisionList", "strRequestXML")]
    [InlineData("GetProcessList", "strRequestXML")]
    [InlineData("GetProtocolList", "strRequestXML")]
    [InlineData("GetDocument", "requestXML")]      // no "str" prefix on this one
    [InlineData("GetSittingsByCaseID", "message")]
    public void Parameter_names_are_not_uniform(string operation, string expectedParam)
    {
        var op = Operations.All.Single(o => o.Name == operation);
        Assert.Equal(expectedParam, op.ParamName);
    }
}
