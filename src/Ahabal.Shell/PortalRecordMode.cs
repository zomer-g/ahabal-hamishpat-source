using System.IO;
using System.Text;
using System.Text.Json;
using System.Windows;

using Ahabal.Core.Security;
using Ahabal.Core.Storage;

namespace Ahabal.Shell;

/// <summary>
/// Opens the portal in a real, visible browser window and records what it does.
///
///     AhabalHaMishpat.exe --portal-record out.json
///
/// The lawyer signs in once, clicks through to the screens they want, and closes the
/// window. Every request and response is written down — the form fields of each postback,
/// the JSON of each page method, the status of everything — and the automation for those
/// screens is then built from that transcript.
///
/// This exists because inference is expensive here. Every target this application drives
/// so far was read out of markup and confirmed by trying it, and each attempt cost a live
/// run and a PIN entry. Markup says what a control might do; the request says what it did.
/// </summary>
internal static class PortalRecordMode
{
    public const string Flag = "--portal-record";

    private const string PortalHome = "https://secure.court.gov.il/Ngcs.Web.Secured/HomePage.aspx";

    public static async Task<int> RunAsync(string[] args)
    {
        var outputPath = args.Length > 1 ? args[1] : "portal-record.json";
        var logPath = Path.ChangeExtension(outputPath, ".log");
        var log = new StringBuilder();

        void Say(string line)
        {
            Console.WriteLine(line);
            log.AppendLine($"[{DateTime.Now:HH:mm:ss}] {line}");
            try { File.WriteAllText(logPath, log.ToString(), new UTF8Encoding(true)); } catch { }
        }

        WebView2PortalBrowser? portal = null;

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

            Say("ממתין להזנת PIN...");
            var unlock = CardSession.Unlock(card);
            Say($"הכרטיס נפתח אחרי {unlock.TotalSeconds:F1}s");

            portal = new WebView2PortalBrowser(Application.Current.Dispatcher, visible: true);
            await portal.InitialiseAsync(card);

            var recorder = await portal.StartRecordingAsync();
            Say("ההקלטה פועלת. הדפדפן ייפתח על נט המשפט.\n");
            Say("היכנסו למסכים שאתם רוצים — כתבי טענות, הגשות, מסמכים — וסגרו את החלון בסיום.");

            await portal.NavigateAsync(PortalHome);

            // The window is the control. Recording runs until the person closes it, because
            // only they know when they have opened everything worth recording.
            await portal.WaitForCloseAsync();

            var exchanges = recorder.Exchanges;
            Say($"\nהוקלטו {exchanges.Count} בקשות.");

            foreach (var exchange in exchanges.Where(e => e.Method == "POST").Take(20))
            {
                Say($"  POST {exchange.Status} {exchange.Url}");

                // The postback target, which is the thing worth having.
                if (exchange.RequestBody is { } body)
                {
                    var target = Field(body, "__EVENTTARGET");
                    var argument = Field(body, "__EVENTARGUMENT");
                    if (!string.IsNullOrWhiteSpace(target))
                        Say($"      __EVENTTARGET={target}  __EVENTARGUMENT={argument}");
                }
            }

            await File.WriteAllTextAsync(
                outputPath,
                JsonSerializer.Serialize(exchanges, new JsonSerializerOptions
                {
                    WriteIndented = true,
                    Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
                }),
                new UTF8Encoding(true));

            Say($"נכתב: {Path.GetFullPath(outputPath)}");
            return 0;
        }
        catch (Exception ex)
        {
            Say($"כשל: {ex.Message}");
            return 1;
        }
        finally
        {
            if (portal is not null) await portal.DisposeAsync();
        }
    }

    /// <summary>Pulls one field out of a urlencoded form body.</summary>
    private static string? Field(string body, string name)
    {
        foreach (var pair in body.Split('&'))
        {
            var split = pair.IndexOf('=');
            if (split < 0) continue;
            if (!string.Equals(Uri.UnescapeDataString(pair[..split]), name, StringComparison.Ordinal))
                continue;

            return Uri.UnescapeDataString(pair[(split + 1)..].Replace('+', ' '));
        }

        return null;
    }
}
