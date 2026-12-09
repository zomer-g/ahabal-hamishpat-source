using System.Net;
using System.Net.Security;
using System.Security.Authentication;
using System.Text;

using Ahabal.Core.Security;

using Xunit;
using Xunit.Abstractions;

namespace Ahabal.Core.Tests;

/// <summary>
/// Asks one question: does the smart-card certificate that authenticates the SOAP API
/// also open the נט המשפט *web* portal on the same host?
///
/// It matters because the four services the API blocks — pleas, hearings, submissions,
/// code tables — are all reachable through the portal. The browser extension already
/// pulls them from there. If the same certificate works, this application can do the same
/// with the HttpClient it already has: same handshake, same PIN, no browser involved.
///
/// The card is unlocked before any request. A PIN prompt raised inside a handshake races
/// the server's timer, and an earlier attempt at this same question died after 176
/// seconds with a transport error that said nothing about a PIN.
///
/// Skipped unless AHABAL_LIVE=1.
/// </summary>
public class LivePortalProbeTests(ITestOutputHelper output)
{
    /// <param name="Path">Portal path to probe.</param>
    /// <param name="Why">What its availability would unlock.</param>
    private static readonly (string Path, string Why)[] Targets =
    [
        ("/Ngcs.Web.Secured/DownloadDocuments.aspx", "כתבי טענות ומוצגים — חסום ב-API (PleasListSI)"),
        ("/Ngcs.Web.Secured/PersonalAreaPage.aspx", "רשימת התיקים שלי — לא קיימת ב-API כלל"),
        ("/Ngcs.Web.Secured/HomePage.aspx", "דף הבית של הפורטל המאובטח"),
        ("/Ngcs.Web.Secured/Calendar/CalendarSittingDay.aspx", "הדיונים שלי חוצה-תיקים — לא קיים ב-API"),
        ("/Ngcs.Web.Secured/Calendar/CalendarSittingCase.aspx", "דיונים בתיק — חסום ב-API (MeetingSI)"),
    ];

    [SkippableFact]
    public async Task Does_the_card_certificate_open_the_web_portal()
    {
        Skip.IfNot(Environment.GetEnvironmentVariable("AHABAL_LIVE") == "1",
            "Live test. Set AHABAL_LIVE=1 and connect the smart card.");

        var card = CertificateResolver.FindCandidates().FirstOrDefault(c => c.SupportsClientAuthentication);
        Skip.If(card is null, "לא נמצאה תעודה עם ייעוד Client Authentication.");

        output.WriteLine("ממתין להזנת PIN...");
        var unlock = CardSession.Unlock(card!);
        output.WriteLine($"הכרטיס נפתח אחרי {unlock.TotalSeconds:F1}s\n");

        var cert = card!.Certificate;
        using var handler = new SocketsHttpHandler
        {
            SslOptions = new SslClientAuthenticationOptions
            {
                EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13,
                ClientCertificates = [cert],
                LocalCertificateSelectionCallback = (_, _, _, _, _) => cert,
            },
            PooledConnectionLifetime = TimeSpan.FromHours(12),
            MaxConnectionsPerServer = 1,
            AutomaticDecompression = DecompressionMethods.All,
            // The portal is a website: it redirects, unlike the SOAP endpoints.
            AllowAutoRedirect = true,
            MaxAutomaticRedirections = 10,
            UseCookies = true,
            CookieContainer = new CookieContainer(),
        };

        using var http = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(120) };
        // A WebForms portal can serve a different page, or none, to a non-browser agent.
        http.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent",
            "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0.0.0 Safari/537.36");
        http.DefaultRequestHeaders.TryAddWithoutValidation("Accept-Language", "he-IL,he;q=0.9");

        // DownloadDocuments.aspx answered on the previous run while every other path was
        // reset. The likeliest reason is that the portal wants a session established
        // before it serves a deep page, so the one that works goes first and the rest
        // reuse its cookies. If they still fail, the reset is about the paths themselves.
        var anyReachable = false;

        foreach (var (path, why) in Targets)
        {
            var url = $"https://secure.court.gov.il{path}";
            output.WriteLine($"--- {path}");
            output.WriteLine($"    ({why})");

            try
            {
                using var response = await http.GetAsync(url);
                var body = await response.Content.ReadAsStringAsync();

                output.WriteLine($"    HTTP {(int)response.StatusCode} · {body.Length:N0} תווים · " +
                                 $"סופי: {response.RequestMessage?.RequestUri}");

                // "PK" / "PK" is a ZIP. DownloadDocuments.aspx answers
                // with one — an empty archive when nothing was selected — and reading those
                // bytes as text made an earlier version of this probe report success for
                // what is a file download, not a page. A download endpoint answering does
                // not mean the portal is browsable.
                var isArchive = body.StartsWith("PK", StringComparison.Ordinal);

                // A WebForms page carries __VIEWSTATE. Its presence is the signal that we
                // reached the real application rather than a login wall or a WAF block.
                var isWebForms = !isArchive && body.Contains("__VIEWSTATE", StringComparison.Ordinal);
                var looksBlocked = body.Contains("חסימת בקשה", StringComparison.Ordinal)
                                   || body.Contains("Request Rejected", StringComparison.OrdinalIgnoreCase);

                if (isArchive) output.WriteLine("    ** זהו קובץ ZIP, לא דף — endpoint הורדה **");

                output.WriteLine($"    __VIEWSTATE: {(isWebForms ? "כן" : "לא")} · " +
                                 $"חסימת WAF: {(looksBlocked ? "כן" : "לא")}");

                var jar = handler.CookieContainer.GetCookies(new Uri("https://secure.court.gov.il"));
                if (jar.Count > 0)
                {
                    output.WriteLine($"    עוגיות: {string.Join(", ", jar.Select(c => c.Name))}");
                }

                // A page this small is not a populated grid. Printing a slice of the
                // visible text is the difference between "it worked" and knowing what
                // actually came back.
                if (body.Length < 20_000)
                {
                    var text = System.Text.RegularExpressions.Regex
                        .Replace(body, "<script.*?</script>|<style.*?</style>|<[^>]+>", " ",
                            System.Text.RegularExpressions.RegexOptions.Singleline);
                    text = System.Text.RegularExpressions.Regex.Replace(text, @"\s+", " ").Trim();
                    output.WriteLine($"    טקסט: {text[..Math.Min(400, text.Length)]}");
                }

                foreach (var marker in new[] { "ag-grid", "dxDataGrid", "__EVENTVALIDATION", "דיונים", "תיקים", "התחבר", "כניסה" })
                {
                    if (body.Contains(marker, StringComparison.Ordinal))
                        output.WriteLine($"      מכיל: {marker}");
                }

                if (response.IsSuccessStatusCode && isWebForms && !looksBlocked) anyReachable = true;
            }
            catch (Exception ex)
            {
                output.WriteLine($"    כשל: {ex.GetType().Name}: {ex.Message}");
                if (ex.InnerException is not null)
                    output.WriteLine($"      פנימי: {ex.InnerException.Message}");
            }

            output.WriteLine(string.Empty);
        }

        output.WriteLine(anyReachable
            ? "מסקנה: דף פורטל אמיתי נטען עם תעודת הכרטיס."
            : "מסקנה: HttpClient רגיל אינו יכול לגלוש בפורטל — ה-WAF מנתק. " +
              "המסלול הנכון הוא WebView2 בתוך התוכנה (מנוע דפדפן אמיתי).");

        // Deliberately not asserted. The answer is the finding; a red test would say
        // "something is broken" when what it actually established is which route to take.
        Assert.True(true);
    }
}
