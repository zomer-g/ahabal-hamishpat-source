using System.Text;

using Ahabal.Core;
using Ahabal.Core.Models;
using Ahabal.Core.Security;
using Ahabal.Core.Storage;
using Ahabal.Core.Transport;

using Xunit;
using Xunit.Abstractions;

namespace Ahabal.Core.Tests;

/// <summary>
/// Downloads a whole case to disk against the live server.
///
/// Skipped unless AHABAL_LIVE=1. Slow by nature: each document takes about 70 seconds,
/// so this is a minutes-long test by design, not by accident.
///
/// Run:
///   .\scripts\live-test.ps1 -CaseNumber 80001-05-26 -Archive
/// </summary>
public class LiveArchiveTests(ITestOutputHelper output)
{
    [SkippableFact]
    public async Task Downloads_the_whole_case_to_disk()
    {
        Skip.IfNot(Environment.GetEnvironmentVariable("AHABAL_LIVE") == "1",
            "Live test. Set AHABAL_LIVE=1 and connect the smart card.");

        var caseText = Environment.GetEnvironmentVariable("AHABAL_CASE") ?? "80001-05-26";
        Assert.True(CaseKey.TryParseNew(caseText, out var caseKey, out var parseError), parseError);

        var card = CertificateResolver.FindCandidates().FirstOrDefault(c => c.SupportsClientAuthentication);
        Skip.If(card is null, "לא נמצאה תעודה עם ייעוד Client Authentication.");

        output.WriteLine("ממתין להזנת PIN...");
        CardSession.Unlock(card!);

        using var transport = new SchannelSoapTransport(card!);
        var client = new NetHamishpatClient(transport, new ClientOptions(card!.IdNumber!));

        var storageKey = caseKey!.StorageKey;
        var progress = new Progress<SyncProgress>(p =>
            output.WriteLine($"  [{p.Percent,3}%] {p.Stage} {p.Completed}/{p.Total} {p.CurrentItem}"));

        var started = DateTimeOffset.UtcNow;
        var manifest = await CaseArchive.SyncAsync(
            client, caseKey, storageKey, caseKey.Display, progress);
        var elapsed = DateTimeOffset.UtcNow - started;

        var folder = CaseArchive.DocumentsDirectoryFor(storageKey);
        output.WriteLine($"\nהושלם ב-{elapsed.TotalMinutes:F1} דקות");
        output.WriteLine($"תיקייה: {CaseArchive.DirectoryFor(storageKey)}");
        output.WriteLine($"הורדו: {manifest.DownloadedCount} · נכשלו: {manifest.FailedCount}");
        output.WriteLine($"נפח: {CaseArchive.SizeOnDisk(storageKey) / 1024.0 / 1024.0:F1} MB");

        Assert.True(manifest.DownloadedCount > 0, "לא הורד אף מסמך");

        // Every recorded file must actually be on disk, be non-empty, and be read-only.
        foreach (var document in manifest.Documents.Where(d => d.LastError is null))
        {
            var path = Path.Combine(folder, document.FileName);
            Assert.True(File.Exists(path), $"רשום במניפסט אך חסר בדיסק: {document.FileName}");

            var info = new FileInfo(path);
            Assert.True(info.Length > 0, $"קובץ ריק: {document.FileName}");
            Assert.True(info.IsReadOnly, $"הקובץ אינו לקריאה בלבד: {document.FileName}");

            if (document.FileName.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase))
            {
                var head = new byte[5];
                await using (var stream = File.OpenRead(path)) _ = await stream.ReadAsync(head);
                Assert.Equal("%PDF-", Encoding.ASCII.GetString(head));
            }

            output.WriteLine($"  ✓ {document.FileName} ({info.Length:N0} bytes)");
        }

        // A human-readable index sits beside the files, so the folder still makes sense
        // on another machine without this application.
        var index = Path.Combine(CaseArchive.DirectoryFor(storageKey), "תוכן התיק.txt");
        Assert.True(File.Exists(index), "חסר קובץ תוכן התיק");

        // The second sync must be nearly instant. If it is not, the archive is
        // re-downloading documents that court procedure guarantees have not changed —
        // which is the difference between a 3-second refresh and a 20-minute one.
        var secondRunStarted = DateTimeOffset.UtcNow;
        await CaseArchive.SyncAsync(client, caseKey, storageKey, caseKey.Display);
        var secondRun = DateTimeOffset.UtcNow - secondRunStarted;

        output.WriteLine($"\nסנכרון חוזר: {secondRun.TotalSeconds:F1}s (רק הרשימות, בלי מסמכים)");
        Assert.True(secondRun < elapsed, "הסנכרון החוזר לא היה מהיר יותר — ההורדה אינה מצטברת");
    }
}
