using System.Diagnostics;
using System.Text;

using Ahabal.Core;
using Ahabal.Core.Models;
using Ahabal.Core.Security;
using Ahabal.Core.Transport;

using Xunit;
using Xunit.Abstractions;

namespace Ahabal.Core.Tests;

/// <summary>
/// The live smoke test. Talks to the real נט המשפט server with the real smart card.
///
/// Skipped unless AHABAL_LIVE=1, so CI and ordinary `dotnet test` never touch the card.
///
/// Deliberately one long test rather than several small ones. Every TLS handshake costs a
/// PIN entry on this card — the 24-hour caching described in the research notes belongs to
/// Idopte middleware, and an ACR40T on Microsoft's own Smart Card KSP does not do it. So
/// the whole checklist runs over a single connection, and splitting it into tidy
/// per-operation tests would make the user type a PIN for each one.
///
/// Run:
///   $env:AHABAL_LIVE="1"; $env:AHABAL_CASE="16001-05-26"
///   dotnet test --filter FullyQualifiedName~LiveSmoke
/// </summary>
public class LiveSmokeTests(ITestOutputHelper output)
{
    private static bool Enabled => Environment.GetEnvironmentVariable("AHABAL_LIVE") == "1";

    [SkippableFact]
    public async Task Full_read_path_against_the_live_server()
    {
        Skip.IfNot(Enabled, "Live test. Set AHABAL_LIVE=1 and connect the smart card.");

        var caseText = Environment.GetEnvironmentVariable("AHABAL_CASE") ?? "16001-05-26";
        Assert.True(CaseKey.TryParseNew(caseText, out var caseKey, out var parseError), parseError);

        // ---- Step 0: certificate ------------------------------------------------
        var candidates = CertificateResolver.FindCandidates();
        output.WriteLine($"נמצאו {candidates.Count} תעודות מקצועיות:");
        foreach (var c in candidates)
        {
            output.WriteLine(
                $"  {(c.SupportsClientAuthentication ? "[TLS]" : "[חתימה]")} " +
                $"{c.Thumbprint[..8]}… ת.ז. {c.IdNumber ?? "לא זוהה"} · עד {c.NotAfter:yyyy-MM-dd}");
        }

        var card = candidates.FirstOrDefault(c => c.SupportsClientAuthentication);
        Skip.If(card is null, "לא נמצאה תעודה עם ייעוד Client Authentication.");

        // The ID must be readable: it becomes UserId in every request, and a mismatch
        // produces server failures with no explanation.
        Assert.False(string.IsNullOrEmpty(card!.IdNumber), "לא ניתן לחלץ ת.ז. מנושא התעודה");
        output.WriteLine($"\nמשתמש בתעודה {card.Thumbprint[..8]}… · ת.ז. {card.IdNumber}");

        // Unlock first, and time it separately. Rolled into the first request this would
        // be indistinguishable from a slow server.
        output.WriteLine("\nממתין להזנת PIN בחלון של הכרטיס...");
        var unlockTime = CardSession.Unlock(card);
        output.WriteLine($"הכרטיס נפתח אחרי {unlockTime.TotalSeconds:F1}s");

        using var transport = new SchannelSoapTransport(card);
        var client = new NetHamishpatClient(transport, new ClientOptions(card.IdNumber!));

        // ---- Step 1: the three working services --------------------------------
        output.WriteLine($"\n=== תיק {caseKey!.Display} ===");

        var decisions = await Timed("GetDecisionList", () => client.GetDecisionsAsync(caseKey));
        output.WriteLine($"  החלטות: {decisions.Count}{(decisions.WasEmptyResult ? " (תשובה ריקה תקינה)" : "")}");
        foreach (var d in decisions.Items.Take(5))
        {
            output.WriteLine($"    · {d.SignedAt:yyyy-MM-dd} | {d.Name} | סוג {d.Type.Display} | מסמך {d.DocumentId?.ToString() ?? "—"}");
        }

        var processes = await Timed("GetProcessList", () => client.GetProcessEntitiesAsync(caseKey));
        output.WriteLine($"  הליכים: {processes.Count}");
        foreach (var p in processes.Items.Take(5))
        {
            output.WriteLine($"    · {p.Date:yyyy-MM-dd} | {p.DisplayName} | ישות {p.EntityType.Display}");
        }

        var protocols = await Timed("GetProtocolList", () => client.GetProtocolsAsync(caseKey));
        output.WriteLine($"  פרוטוקולים: {protocols.Count}{(protocols.WasEmptyResult ? " (תשובה ריקה תקינה)" : "")}");

        // ---- Step 2: a document, through the streaming path ---------------------
        var documentId = decisions.Items.FirstOrDefault(d => d.DocumentId is not null)?.DocumentId
                         ?? processes.Items.FirstOrDefault(p => p.DocumentId is not null)?.DocumentId;

        if (documentId is null)
        {
            output.WriteLine("\n  אין מסמך בתיק — דילוג על בדיקת GetDocument.");
        }
        else
        {
            var target = Path.Combine(Path.GetTempPath(), $"ahabal-live-{documentId}.bin");
            try
            {
                await using var file = File.Create(target);
                var meta = await Timed("GetDocument", () => client.DownloadDocumentAsync(documentId.Value, file));
                await file.FlushAsync();
                file.Close();

                var bytes = await File.ReadAllBytesAsync(target);
                var magic = Encoding.ASCII.GetString(bytes, 0, Math.Min(5, bytes.Length));

                output.WriteLine($"  מסמך {documentId}: {bytes.Length:N0} bytes · סיומת {meta.Extension} · חתימה '{magic}'");
                Assert.True(bytes.Length > 0, "המסמך התקבל ריק");

                // Proves the base64 was decoded correctly out of the XMLDSig envelope
                // nested inside an HTML-escaped SOAP string.
                if (meta.Extension?.Equals("pdf", StringComparison.OrdinalIgnoreCase) == true)
                {
                    Assert.Equal("%PDF-", magic);
                }
            }
            finally
            {
                if (File.Exists(target)) File.Delete(target);
            }
        }

        // The four locked services are not exercised here. They need the signed payload,
        // which SignatureProbe drives as its own campaign with its own control calls —
        // folding it into a read smoke test would muddy the results of both.
        output.WriteLine("\nשירותים חסומים לא נבדקו בריצה זו — הם דורשים מטען חתום (SignatureProbe).");
        output.WriteLine("הבדיקה הסתיימה.");
    }

    private async Task<T> Timed<T>(string label, Func<Task<T>> call)
    {
        var stopwatch = Stopwatch.StartNew();
        try
        {
            var result = await call();
            stopwatch.Stop();
            output.WriteLine($"  {label}: הצליח ב-{stopwatch.Elapsed.TotalSeconds:F1}s");
            return result;
        }
        catch (Ahabal.Core.Errors.NetHamishpatException ex)
        {
            stopwatch.Stop();
            // The MessageId is the actionable part. Without it an unmapped code looks like
            // a generic failure and there is nothing to add to MessageIdCatalog.
            output.WriteLine(
                $"  {label}: נדחה אחרי {stopwatch.Elapsed.TotalSeconds:F1}s — " +
                $"MessageId={ex.MessageId} · \"{ex.MessageDesc}\"");
            throw;
        }
        catch (Exception ex)
        {
            stopwatch.Stop();
            output.WriteLine($"  {label}: נכשל אחרי {stopwatch.Elapsed.TotalSeconds:F1}s — {ex.GetType().Name}: {ex.Message}");
            throw;
        }
    }
}
