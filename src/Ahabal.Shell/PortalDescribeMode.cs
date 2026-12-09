using System.IO;
using System.Text;
using System.Text.Json;
using System.Windows;

using Ahabal.Core.Security;
using Ahabal.Core.Storage;

namespace Ahabal.Shell;

/// <summary>
/// A diagnostic mode that reports what is actually on a portal page.
///
///     AhabalHaMishpat.exe --portal-describe out.json /Ngcs.Web.Secured/HomePage.aspx …
///
/// It exists because the portal is ASP.NET WebForms rendering ag-Grid, and extraction
/// written against a page nobody has inspected is guesswork. The browser extension that
/// reads these same grids carries fallbacks at every step and an explicit
/// "page-shape-lost" state, which is what guessing costs. This walks the pages once,
/// records their grids, headers, row counts and postback targets, and writes the lot to a
/// file — so the parsing built next is written against observed shape.
///
/// It is also the fastest way to re-check the pages after נט המשפט changes something,
/// which is the failure mode this whole route carries.
/// </summary>
internal static class PortalDescribeMode
{
    public const string Flag = "--portal-describe";

    public static async Task<int> RunAsync(string[] args)
    {
        var outputPath = args.Length > 1 ? args[1] : "portal-describe.json";
        var paths = args.Length > 2
            ? args[2..]
            : new[]
            {
                "/Ngcs.Web.Secured/HomePage.aspx",
                "/Ngcs.Web.Secured/PersonalAreaPage.aspx",
                "/Ngcs.Web.Secured/Calendar/CalendarSittingDay.aspx",
            };

        var report = new List<object>();

        // Console attachment from a WinExe child process is unreliable — the last run
        // produced no output at all and no file, leaving nothing to diagnose. Everything
        // said here also goes to a log beside the report.
        var logPath = Path.ChangeExtension(outputPath, ".log");
        var log = new StringBuilder();

        void Say(string line)
        {
            Console.WriteLine(line);
            log.AppendLine($"[{DateTime.Now:HH:mm:ss}] {line}");
            try { File.WriteAllText(logPath, log.ToString(), new UTF8Encoding(true)); } catch { /* best effort */ }
        }

        Say($"מתחיל. יעד: {outputPath}");

        try
        {
            var settings = Settings.Load();
            if (string.IsNullOrWhiteSpace(settings.CertificateThumbprint))
            {
                Say("לא נבחרה תעודה. פתחו את מסך ההגדרות תחילה.");
                return 2;
            }

            var card = CertificateResolver.ResolveByThumbprint(settings.CertificateThumbprint);
            Say($"תעודה: {card.Thumbprint[..8]}… · ת.ז. {CertificateResolver.MaskIdNumber(card.IdNumber)}");

            // Unlock before the browser needs the key. A PIN prompt raised mid-handshake
            // races the server's timer, and from a hidden window it is a modal nobody can
            // see — the exact failure this whole flow was built to avoid.
            Say("ממתין להזנת PIN...");
            var unlock = CardSession.Unlock(card);
            Console.WriteLine($"הכרטיס נפתח אחרי {unlock.TotalSeconds:F1}s\n");

            Say("מאתחל את דפדפן הפורטל...");
            await using var portal = new WebView2PortalBrowser(Application.Current.Dispatcher);
            await portal.InitialiseAsync(card);
            Say("הדפדפן מוכן.");

            foreach (var path in paths)
            {
                var url = $"https://secure.court.gov.il{path}";
                Say($"--- {path}");

                try
                {
                    var page = await portal.NavigateAsync(url);

                    // HTTP 0 means the navigation never got a response — a TLS failure,
                    // most often a client certificate that was not selected. Reporting it
                    // as a page with no grids would look like an empty page instead.
                    if (page.HttpStatus == 0)
                    {
                        // The engine's own status is the difference between "the
                        // certificate was refused", "the card never signed" and "the
                        // server never answered" — all of which look like HTTP 0.
                        Say($"    הניווט נכשל — {page.ErrorStatus ?? "ללא סיבה מדווחת"} " +
                            $"(בקשות תעודה עד כה: {portal.CertificateRequests})");
                        if (portal.LastCertificateProblem is not null)
                        {
                            Say($"    {portal.LastCertificateProblem}");
                        }
                        report.Add(new { path, error = "navigation-failed", portal.LastCertificateProblem });
                        continue;
                    }

                    Say($"    HTTP {page.HttpStatus} · חסום: {(page.Blocked ? "כן" : "לא")} · {page.Title}");

                    var describedJson = await portal.DescribeAsync();
                    using var parsed = JsonDocument.Parse(describedJson);

                    var grids = parsed.RootElement.TryGetProperty("agGrids", out var g) ? g.GetArrayLength() : 0;
                    var postbacks = parsed.RootElement.TryGetProperty("postbacks", out var pb) ? pb.GetArrayLength() : 0;
                    Say($"    רשתות ag-Grid: {grids} · יעדי postback: {postbacks}");

                    report.Add(new
                    {
                        path,
                        page.HttpStatus,
                        page.Blocked,
                        page.Title,
                        described = JsonSerializer.Deserialize<JsonElement>(describedJson),
                    });
                }
                catch (Exception ex)
                {
                    Say($"    כשל: {ex.Message}");
                    report.Add(new { path, error = ex.Message });
                }

                }
        }
        catch (Exception ex)
        {
            Say($"כשל כללי: {ex}");
            return 1;
        }
        finally
        {
            var json = JsonSerializer.Serialize(report, new JsonSerializerOptions
            {
                WriteIndented = true,
                Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
            });
            await File.WriteAllTextAsync(outputPath, json, new UTF8Encoding(true));
            Say($"נכתב: {Path.GetFullPath(outputPath)}");
        }

        return 0;
    }
}
