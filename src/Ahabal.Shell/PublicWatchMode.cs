using System.IO;
using System.Text;
using System.Text.Json;
using System.Windows;

using Ahabal.Core.Documents;
using Ahabal.Core.Portal;
using Ahabal.Core.Public;
using Ahabal.Core.Storage;

namespace Ahabal.Shell;

/// <summary>
/// Reads one case from the public site and writes what came back.
///
///     AhabalHaMishpat.exe --public-check 67001-11-25 [out.json] [--document 1]
///
/// The counterpart to <see cref="PortalCollectMode"/>, and the differences are the point.
/// That one begins by resolving a certificate and waiting for a PIN; this one **never
/// mentions the card**. No thumbprint is read, no <c>CardSession</c> is opened, and the
/// browser it builds refuses every client-certificate request outright.
///
/// Which is what makes it a test rather than a demonstration. "It works without a card" is
/// a claim that cannot be checked from inside the application, where a card may be present
/// and a session may already be warm: any of it could be quietly doing the work. Run from
/// here, on a machine with no certificate configured at all, an answer that comes back is
/// proof — and an answer that does not come back cannot be blamed on the reader.
///
/// <c>--document N</c> goes one step further and opens the N-th decision listed, by the same
/// route the watch screen's button takes, saving the pages beside the output when they come.
/// That route failed three times in a row inside the application with only "no viewer id was
/// found" to show for it, and a route that can only be tried from a button in a running
/// application cannot be looked at closely.
/// </summary>
internal static class PublicWatchMode
{
    public const string Flag = "--public-check";

    /// <summary>Also open the N-th listed decision, counting from 1.</summary>
    public const string DocumentFlag = "--document";

    public static async Task<int> RunAsync(string[] args)
    {
        // Positional arguments stop at the first flag, so "--document 1" is never taken for an
        // output file name.
        var positional = args.Skip(1).TakeWhile(a => !a.StartsWith("--", StringComparison.Ordinal)).ToArray();
        var caseNumber = positional.Length > 0 ? positional[0] : string.Empty;
        var outputPath = positional.Length > 1 ? positional[1] : "public-check.json";
        var documentRow = DocumentRow(args);
        var logPath = Path.ChangeExtension(outputPath, ".log");
        var log = new StringBuilder();

        void Say(string line)
        {
            Console.WriteLine(line);
            log.AppendLine($"[{DateTime.Now:HH:mm:ss}] {line}");
            try { File.WriteAllText(logPath, log.ToString(), new UTF8Encoding(true)); } catch { }
        }

        if (string.IsNullOrWhiteSpace(caseNumber))
        {
            Say("שימוש: AhabalHaMishpat.exe --public-check <מספר תיק> [קובץ פלט] [--document <מספר שורה>]");
            return 2;
        }

        try
        {
            // Said out loud, because it is the whole claim under test.
            var settings = Settings.Load();
            Say(string.IsNullOrWhiteSpace(settings.CertificateThumbprint)
                ? "אין תעודה מוגדרת במחשב הזה — וזה בסדר: המסלול הזה אינו משתמש בה."
                : "יש תעודה מוגדרת, והמסלול הזה לא ייגע בה ולא יבקש קוד כרטיס.");

            Say($"מספר תיק: {PortalCaseCollector.CoreNumber(caseNumber)}");
            Say("מקים דפדפן ללא תעודה…");

            await using var browser = new WebView2PortalBrowser(
                Application.Current.Dispatcher, anonymous: true);

            // Null, and the engine refuses certificate requests regardless. Nothing on this
            // path can identify anyone to נט המשפט.
            await browser.InitialiseAsync(card: null);
            Say("הדפדפן מוכן. לא נדרש קוד כרטיס.\n");

            var collector = new PublicDecisionCollector(browser);

            var started = DateTime.Now;
            var result = await collector.CollectAsync(caseNumber);
            var took = DateTime.Now - started;

            // Recorded exactly as a real check would record it. Running the test must leave
            // the same trail the feature leaves, or the trail is not what is being tested.
            PublicAccessLog.Record(
                result.CaseNumber,
                result.Problem ?? "נקרא",
                result.Decisions?.Rows.Count ?? 0);

            Say($"--- הסתיים אחרי {took.TotalSeconds:F1}s");

            if (result.Problem is not null)
            {
                Say($"בעיה: {result.Problem}");
            }

            Say($"שם התיק: {result.CaseName ?? "(לא הוחזר)"}");
            Say($"בית משפט: {result.Court ?? "(לא הוחזר)"}");
            Say($"החלטות: {result.Decisions?.Rows.Count ?? 0}" +
                (result.Decisions?.Total is int total ? $" מתוך {total}" : string.Empty));

            if (result.Decisions is { Headers.Count: > 0 })
            {
                Say($"עמודות: {string.Join(" · ", result.Decisions.Headers)}");
            }

            foreach (var row in result.Decisions?.Rows.Take(10) ?? [])
            {
                Say("  " + string.Join(" | ", row.Fields
                    .Where(f => !string.IsNullOrWhiteSpace(f.Value))
                    .Select(f => $"{f.Key}={f.Value.Trim()}")));
            }

            await File.WriteAllTextAsync(
                outputPath,
                JsonSerializer.Serialize(result, new JsonSerializerOptions
                {
                    WriteIndented = true,
                    Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
                }),
                new UTF8Encoding(true));

            Say($"\nנכתב: {Path.GetFullPath(outputPath)}");

            var documentProblem = documentRow is int wanted
                ? await OpenDocumentAsync(collector, caseNumber, result, wanted, outputPath, Say)
                : null;

            Say($"יומן הפניות: {PublicAccessLog.FilePath}");

            // A run that reached the site and was told nothing is not a failed run. A run
            // that could not read the page is — and the exit code has to tell them apart,
            // because that is the same distinction the whole feature turns on.
            return result.Problem is null && documentProblem is null ? 0 : 1;
        }
        catch (Exception ex)
        {
            Say($"נכשל: {ex.GetType().Name}: {ex.Message}");
            return 3;
        }
    }

    /// <summary>
    /// Opens one listed decision the way the watch screen's button does.
    /// </summary>
    /// <returns>Null when the pages arrived and were saved; otherwise why they did not.</returns>
    private static async Task<string?> OpenDocumentAsync(
        PublicDecisionCollector collector,
        string caseNumber,
        PublicCaseResult listed,
        int row,
        string outputPath,
        Action<string> say)
    {
        var open = listed.Decisions?.Rows.ElementAtOrDefault(row - 1)?.Actions.Values
            .FirstOrDefault(a => a.Target.EndsWith(PublicDecisionCollector.DocumentButton, StringComparison.Ordinal));

        if (open is null)
        {
            var missing = $"לשורה {row} אין קישור מסמך ברשימה שנקראה.";
            say($"\nמסמך: {missing}");
            return missing;
        }

        say($"\nפותח את המסמך של שורה {row} ({open.Argument}). הרשימה נקראת שוב, כמו מהכפתור…");

        var started = DateTime.Now;
        var document = await collector.FetchDocumentAsync(caseNumber, open);

        // The same line the button leaves, for the same reason as the list's.
        PublicAccessLog.Record(
            listed.CaseNumber,
            document.Problem is null ? $"מסמך נמשך ({document.Pages.Count} עמודים)" : $"מסמך: {document.Problem}",
            document.Pages.Count);

        say($"--- המסמך הסתיים אחרי {(DateTime.Now - started).TotalSeconds:F1}s");

        if (document.Problem is not null)
        {
            say($"מסמך: {document.Problem}");
            return document.Problem;
        }

        var pdf = Path.ChangeExtension(outputPath, ".pdf");
        PngPdfWriter.WriteToFile(document.Pages, pdf);
        say($"מסמך: {document.Pages.Count} עמודים (מזהה מציג {document.DocumentNumber}) → {Path.GetFullPath(pdf)}");

        return null;
    }

    private static int? DocumentRow(string[] args)
    {
        var at = Array.IndexOf(args, DocumentFlag);

        return at > 0 && at + 1 < args.Length && int.TryParse(args[at + 1], out var row) && row > 0
            ? row
            : null;
    }
}
