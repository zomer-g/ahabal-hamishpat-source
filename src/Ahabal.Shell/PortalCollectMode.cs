using System.IO;
using System.Text;
using System.Text.Json;
using System.Windows;

using Ahabal.Core.Portal;
using Ahabal.Core.Security;
using Ahabal.Core.Storage;

namespace Ahabal.Shell;

/// <summary>
/// Collects the three portal-only capabilities and writes them to a file.
///
///     AhabalHaMishpat.exe --portal-collect out.json
///
/// Separate from the UI so the collection can be proven end to end against the live
/// portal — one PIN, one run, a file to read — before it is wired into the sync.
/// </summary>
internal static class PortalCollectMode
{
    public const string Flag = "--portal-collect";

    public static async Task<int> RunAsync(string[] args)
    {
        var outputPath = args.Length > 1 ? args[1] : "portal-collect.json";
        var logPath = Path.ChangeExtension(outputPath, ".log");
        var log = new StringBuilder();

        void Say(string line)
        {
            Console.WriteLine(line);
            log.AppendLine($"[{DateTime.Now:HH:mm:ss}] {line}");
            try { File.WriteAllText(logPath, log.ToString(), new UTF8Encoding(true)); } catch { }
        }

        var collected = new List<object>();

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

            await using var portal = new WebView2PortalBrowser(Application.Current.Dispatcher);
            await portal.InitialiseAsync(card);
            Say("הדפדפן מוכן.\n");

            var collector = new PortalCollector(portal);

            var jobs = new (string Name, Func<CancellationToken, Task<PortalResult>> Run)[]
            {
                ("התיקים שלי", collector.CollectMyCasesAsync),
                ("הדיונים שלי", collector.CollectMyHearingsAsync),
                ("דיונים לשופט", collector.CollectJudgeHearingsAsync),
            };

            foreach (var (name, run) in jobs)
            {
                Say($"--- {name}");
                try
                {
                    var result = await run(CancellationToken.None);

                    if (!result.Success)
                    {
                        Say($"    נכשל: {result.Problem}");

                        // Print what the page actually was. "No rows appeared" is true of
                        // a page still loading, a page whose markup changed, and a page
                        // waiting for search criteria — this is how they are told apart.
                        if (result.PageDescription is not null)
                        {
                            try
                            {
                                using var page = JsonDocument.Parse(result.PageDescription);
                                var root = page.RootElement;
                                Say($"      כותרת: {root.GetProperty("title").GetString()}");

                                // How many documents we could actually see into. One means
                                // no frame was reachable, which is itself the answer when a
                                // screen renders its grid inside a frame.
                                if (root.TryGetProperty("frameUrls", out var frames))
                                {
                                    foreach (var frame in frames.EnumerateArray())
                                        Say($"      מסמך: {frame.GetString()}");
                                }

                                if (root.TryGetProperty("agGrids", out var ag))
                                    Say($"      ag-Grid: {ag.GetArrayLength()}");
                                if (root.TryGetProperty("dxGrids", out var dx))
                                    Say($"      dxDataGrid: {dx.GetArrayLength()}");
                                if (root.TryGetProperty("tables", out var tb))
                                    Say($"      טבלאות HTML: {tb.GetArrayLength()}");

                                // A screen that waits for search criteria looks identical to
                                // one that failed, until you see its fields and its button.
                                if (root.TryGetProperty("inputs", out var inputs) && inputs.GetArrayLength() > 0)
                                {
                                    var names = inputs.EnumerateArray()
                                        .Select(x => x.GetProperty("name").GetString())
                                        .Where(x => !string.IsNullOrWhiteSpace(x))
                                        .Take(10);
                                    Say($"      שדות: {string.Join(" | ", names)}");
                                }

                                if (root.TryGetProperty("controls", out var controls))
                                {
                                    // Only the named ones: the menu contributes a long tail
                                    // of anonymous chrome that buries the screen's own.
                                    var named = controls.EnumerateArray()
                                        .Where(x => x.GetProperty("name").ValueKind == JsonValueKind.String)
                                        .Select(x => $"{x.GetProperty("name").GetString()}={x.GetProperty("label").GetString()}")
                                        .Take(20);
                                    Say($"      פקדים: {string.Join(" | ", named)}");
                                }

                                var sample = root.GetProperty("bodyTextSample").GetString() ?? string.Empty;
                                Say($"      טקסט: {sample[..Math.Min(300, sample.Length)]}");
                            }
                            catch { /* diagnostic only */ }
                        }
                    }
                    else if (result.GenuinelyEmpty)
                    {
                        Say("    הדף דיווח שאין רשומות (תשובה תקינה).");
                    }
                    else
                    {
                        var completeness = result.Total is int total
                            ? $"{result.Rows.Count} מתוך {total} שורות"
                            : $"{result.Rows.Count} שורות (הסך הכולל לא דווח)";

                        Say($"    {completeness} · עמודות: {string.Join(" | ", result.Headers)}");
                        if (result.Problem is not null) Say($"    שימו לב: {result.Problem}");

                        foreach (var row in result.Rows.Take(3))
                        {
                            var preview = string.Join(" · ", row.Fields
                                .Where(f => !string.IsNullOrWhiteSpace(f.Value))
                                .Take(6)
                                .Select(f => $"{(row.Labels.GetValueOrDefault(f.Key) is { Length: > 0 } l ? l : f.Key)}={f.Value.Trim()}"));
                            Say($"      {preview}");
                        }
                    }

                    collected.Add(result);

                    // The document bucket, reached from a row rather than by URL.
                    //
                    // DownloadDocuments.aspx answers ConnectionAborted when asked for by
                    // address, like every deep page here. But each hearing row carries a
                    // postback for "מסמכים נכנסים", and that target came off the live page.
                    if (result.Success && result.Rows.Count > 0)
                    {
                        var documentAction = result.Rows
                            .Select(r => PortalMapper.ToHearing(r, result.CollectedAt)?.OpenDocuments)
                            .OfType<PortalPostback>()
                            .FirstOrDefault();

                        if (documentAction is not null)
                        {
                            Say("    --- מסמכים נכנסים");
                            var scan = await new PortalDocuments(portal).ScanAsync(documentAction);

                            if (!scan.Success)
                            {
                                Say($"        נכשל: {scan.Problem}");
                            }
                            else
                            {
                                var completeness = scan.Total is int documentTotal
                                    ? $"{scan.Documents.Count} מתוך {documentTotal} מסמכים"
                                    : $"{scan.Documents.Count} מסמכים (הסך הכולל לא דווח)";

                                Say($"        {completeness} · עמודות: {string.Join(" | ", scan.Headers)}");
                                if (scan.Problem is not null) Say($"        שימו לב: {scan.Problem}");

                                foreach (var document in scan.Documents.Take(5))
                                {
                                    Say($"          {document.FiledOn} · {document.Kind} · " +
                                        $"{document.Description} · {document.FiledBy} · נסרק: {document.Scanned}");
                                }

                                // Secondary, and usually empty here — the bucket is a grid,
                                // not an endpoint. Printed because a page that starts
                                // naming page methods is worth knowing about.
                                if (scan.Endpoints.Count > 0)
                                {
                                    Say($"        נקודות קצה בדף: {string.Join(" | ", scan.Endpoints.Take(10))}");
                                    foreach (var probe in scan.Probes)
                                        Say($"          {probe.Status} {(probe.LooksLikeJson ? "JSON" : probe.ContentType)} ← {probe.Url}");
                                }
                            }

                            collected.Add(scan);
                        }
                    }
                }
                catch (Exception ex)
                {
                    Say($"    כשל: {ex.Message}");
                    collected.Add(new { what = name, success = false, problem = ex.Message });
                }

                Say(string.Empty);
            }
        }
        catch (Exception ex)
        {
            Say($"כשל כללי: {ex.Message}");
            return 1;
        }
        finally
        {
            await File.WriteAllTextAsync(
                outputPath,
                JsonSerializer.Serialize(collected, new JsonSerializerOptions
                {
                    WriteIndented = true,
                    Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
                }),
                new UTF8Encoding(true));

            Say($"נכתב: {Path.GetFullPath(outputPath)}");
        }

        return 0;
    }
}
