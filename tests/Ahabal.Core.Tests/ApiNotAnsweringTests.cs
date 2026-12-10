using Ahabal.Core.Errors;
using Ahabal.Core.Soap;

using Xunit;

namespace Ahabal.Core.Tests;

/// <summary>
/// A page served where ממשק בתי תוכנה should answer.
/// </summary>
/// <remarks>
/// 21.10, night: the parser's own English — "'1' is an unexpected token. The expected token is
/// '"' or '''. Line 5, position 14." — reached the screen, for every case in the pass.
/// </remarks>
public class ApiNotAnsweringTests
{
    // An unquoted attribute on line 5 is exactly what an HTML page gives an XML parser.
    private const string MaintenancePage = """
        <!DOCTYPE html>
        <html>
        <head>
        <title>האתר בתחזוקה</title>
        <meta width=1>
        </head>
        <body>שירות זה אינו זמין כעת</body>
        </html>
        """;

    [Fact]
    public void A_page_in_place_of_a_soap_answer_is_said_in_hebrew_with_its_title()
    {
        var ex = Assert.Throws<ApiNotAnsweringException>(() => ResponseUnwrapper.ExtractResultText(MaintenancePage));

        Assert.Equal("האתר בתחזוקה", ex.PageTitle);
        Assert.StartsWith("ממשק בתי תוכנה החזיר דף שאינו תשובה של השירות", ex.Message);
        Assert.DoesNotContain("unexpected token", ex.Message);
        Assert.IsType<System.Xml.XmlException>(ex.InnerException);
    }

    [Fact]
    public void It_is_not_mistaken_for_the_service_refusing_the_case()
    {
        // A refusal (NetHamishpatException) is recorded against the case as "the API will not
        // serve this one". A service that was not there must never be.
        var ex = Assert.Throws<ApiNotAnsweringException>(() => ResponseUnwrapper.ExtractResultText("not xml at all"));

        Assert.IsNotAssignableFrom<NetHamishpatException>(ex);
        Assert.Null(ex.PageTitle);
    }
}
