using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Windows;

using Ahabal.Core.Documents;
using Ahabal.Core.Portal;
using Ahabal.Core.Timeline;

namespace Ahabal.Shell;

/// <summary>
/// Checks national identity end to end, outside the application.
///
///     AhabalHaMishpat.exe --national-id-check [out.json] [--case 12345-05-26] [--document]
///
/// **First, the session.** A session left in the national-identity profile by an earlier run is
/// tried before anything else — one navigation to the lawyer's home page on the SSO host. Only if
/// that does not read as signed in does the sign-in window open, and then the lawyer signs in
/// themselves: pressing "הזדהות לאומית" and everything after it is theirs. No script runs while the
/// window is on the sign-in service, no certificate is ever offered, and the record written keeps
/// addresses without their query and identities counted, not named.
///
/// A session that is reused says how long ago the sign-in behind it happened. That is how the
/// session's length gets measured: from runs, not from a guess.
///
/// **Then, with <c>--case</c>, the sync's own route.** The case list, the case's hearings, pleas
/// and motions, and its protocols — the collectors the sync uses, on the session's own host. With
/// <c>--document</c>, one document's pages as well, saved as a PDF beside the output.
///
/// Nothing is written to the archive, the case list or the portal snapshot. What is written is
/// counts, headers and problems — never the rows, which name clients.
/// </summary>
internal static class NationalIdCheckMode
{
    public const string Flag = "--national-id-check";
    public const string CaseFlag = "--case";
    public const string DocumentFlag = "--document";

    /// <summary>Switch to every identity the selector offers and count each one's case list.</summary>
    public const string IdentitiesFlag = "--identities";

    /// <summary>Stay signed in and probe the session at growing gaps until it ends.</summary>
    public const string SessionProbeFlag = "--session-probe";

    /// <summary>
    /// With <c>--identities</c>: search each case list from this opening date (yyyy-MM-dd) instead
    /// of the form's own one-year range.
    /// </summary>
    public const string CaseListSinceFlag = "--case-list-since";

    /// <summary>
    /// Minutes of quiet between probes. Growing, so one run bounds both limits a session can have:
    /// a probe that fails after a gap longer than the last one that passed brackets the idle
    /// timeout, and the time since sign-in at that moment bounds an absolute one.
    /// </summary>
    private static readonly int[] ProbeGapsMinutes = [2, 5, 10, 15, 20, 30, 45, 60, 90];

    private static readonly TimeSpan SignInWindow = TimeSpan.FromMinutes(10);

    /// <summary>A case number as the list prints it: number, month, two-digit year.</summary>
    private static readonly Regex CaseNumberPattern = new(@"\b\d{1,6}-\d{2}-\d{2}\b");

    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    public static async Task<int> RunAsync(string[] args)
    {
        string? outputPath = null;
        string? caseNumber = null;
        var fetchDocument = false;
        var scanIdentities = false;
        var probeSession = false;
        DateOnly? casesFrom = null;

        for (var i = 1; i < args.Length; i++)
        {
            if (args[i] == CaseFlag && i + 1 < args.Length) caseNumber = args[++i];
            else if (args[i] == DocumentFlag) fetchDocument = true;
            else if (args[i] == IdentitiesFlag) scanIdentities = true;
            else if (args[i] == SessionProbeFlag) probeSession = true;
            else if (args[i] == CaseListSinceFlag && i + 1 < args.Length
                     && DateOnly.TryParseExact(args[++i], "yyyy-MM-dd",
                         System.Globalization.CultureInfo.InvariantCulture,
                         System.Globalization.DateTimeStyles.None, out var since))
            {
                casesFrom = since;
            }
            else if (!args[i].StartsWith("--", StringComparison.Ordinal)) outputPath ??= args[i];
        }

        outputPath ??= "nationalid-check.json";

        var logPath = Path.ChangeExtension(outputPath, ".log");
        var log = new StringBuilder();

        void Say(string line)
        {
            Console.WriteLine(line);
            log.AppendLine($"[{DateTime.Now:HH:mm:ss}] {line}");
            try { File.WriteAllText(logPath, log.ToString(), new UTF8Encoding(true)); } catch { }
        }

        var report = new Dictionary<string, object?>();

        // Written as the run goes, not only at the end: a session probe runs for hours, and what it
        // has measured so far should be readable before it finishes.
        void Flush()
        {
            try
            {
                File.WriteAllText(outputPath, JsonSerializer.Serialize(report, Json), new UTF8Encoding(true));
            }
            catch (IOException)
            {
                // The next flush tries again.
            }
        }

        try
        {
            Say("בדיקת הזדהות לאומית. המסלול הזה אינו משתמש בכרטיס ואינו עונה לבקשת תעודה.");
            Say("מקים דפדפן בפרופיל נפרד (WebView2-NationalId)…");

            await using var browser = new WebView2PortalBrowser(
                Application.Current.Dispatcher, PortalEngineKind.NationalId);

            await browser.InitialiseAsync(card: null);

            // ---- the session ------------------------------------------------------------
            var previous = NationalIdDiscovery.Load();
            var signedInAt = DateTimeOffset.Now;
            var existing = await ReadExistingSessionAsync(browser);

            if (existing.State == PortalSessionState.SignedIn)
            {
                var since = previous is { Completed: true }
                    ? $" — הכניסה מ‑{previous.At:dd.MM HH:mm}, לפני {(DateTimeOffset.Now - previous.At).TotalMinutes:F0} דקות"
                    : string.Empty;

                Say($"הכניסה הקודמת עדיין בתוקף{since}. לא נפתח חלון.");
                signedInAt = previous?.At ?? DateTimeOffset.Now;

                report["session"] = new
                {
                    reused = true,
                    signedInAt = previous?.At,
                    minutesSinceSignIn = previous is null ? (double?)null : Math.Round((DateTimeOffset.Now - previous.At).TotalMinutes),
                };
            }
            else
            {
                if (previous is { Completed: true })
                {
                    // Not a measure of the session's length. That session lived in a browser
                    // process that has since exited, and its cookies need not have outlived it.
                    Say($"הכניסה מ‑{previous.At:dd.MM HH:mm}, מהפעלה קודמת, אינה בתוקף בהפעלה הזאת: {existing.Reason}");
                }

                Say("נפתח חלון. לחצו בו על \"הזדהות לאומית\" והיכנסו כרגיל. " +
                    $"החלון ייסגר מעצמו כשהכניסה תסתיים, או אחרי {SignInWindow.TotalMinutes:F0} דקות.");

                var outcome = await browser.ShowSignInAsync(SignInWindow);
                var reading = PortalSessionClassifier.Classify(
                    outcome.LandingUrl, outcome.IdentitySelectorPresent, PortalRoots.VerifiedNationalIdRoots);
                var record = NationalIdDiscovery.From(outcome, reading, DateTimeOffset.Now);

                if (outcome.Completed) record.Save();
                signedInAt = record.At;

                Say($"--- הכניסה {(outcome.Completed ? "הסתיימה" : "לא הושלמה")}");
                Say($"מסלול: {string.Join(" → ", record.Route.Select(HostAndPath))}");
                Say($"נחיתה: {record.LandingPage ?? "(אין)"} · מצב: {record.State}");
                Say($"בורר זהויות: {Selector(record.IdentitySelectorPresent, record.IdentityOptions)}");
                Say($"פירוש: {record.Reason}");

                report["session"] = new
                {
                    reused = false,
                    previousSignInAt = previous?.At,
                    previousStillValid = false,
                    record,
                };

                if (reading.State != PortalSessionState.SignedIn)
                {
                    return Finish(1);
                }
            }

            if (scanIdentities)
            {
                report["identities"] = await ScanIdentitiesAsync(browser, outputPath, casesFrom, Say);
                Flush();
            }

            if (caseNumber is null)
            {
                if (probeSession)
                {
                    await ProbeSessionAsync(browser, signedInAt, report, Flush, Say);
                    return Finish(0);
                }

                Say("\nלא ביקשתם תיק (--case), ולכן לא נאסף דבר.");
                return Finish(0);
            }

            // ---- the sync's route, on the session's host -----------------------------------
            var problems = 0;

            Say($"\nהתיקים שלי (שורש {browser.ApplicationRoot})…");
            var list = await new PortalCollector(browser).CollectMyCasesAsync();
            Say($"התיקים שלי: {list.Rows.Count} שורות" +
                (list.Total is int total ? $" מתוך {total}" : string.Empty) +
                (list.Problem is not null ? $" · בעיה: {list.Problem}" : string.Empty));
            report["myCases"] = new { rows = list.Rows.Count, list.Total, list.Headers, list.Problem };
            if (list.Problem is not null) problems++;

            if (StoppedForSignIn(browser, Say)) return Finish(1);

            // "--case first": whichever case the list itself shows first. A check that has to be
            // told a case number needs someone to go and look one up — and the list it just read
            // already holds them.
            if (string.Equals(caseNumber, "first", StringComparison.OrdinalIgnoreCase))
            {
                caseNumber = list.Rows
                    .SelectMany(r => r.Fields.Values)
                    .Select(v => CaseNumberPattern.Match(v ?? string.Empty))
                    .FirstOrDefault(m => m.Success)?.Value;

                if (caseNumber is null)
                {
                    Say("אין ברשימה שנקראה מספר תיק לבדוק.");
                    return Finish(1);
                }

                Say($"התיק הראשון ברשימה: {caseNumber}");
            }

            Say($"\nתיק {caseNumber}: דיונים, כתבי טענות ובקשות…");
            var collector = new PortalCaseCollector(browser);
            var detail = await collector.CollectAsync(caseNumber);

            Say($"דיונים: {detail.Sittings.Count} · כתבי טענות: {Describe(detail.Pleas)} · בקשות והחלטות: {Describe(detail.Motions)}" +
                (detail.Problem is not null ? $" · בעיה: {detail.Problem}" : string.Empty));

            report["case"] = new
            {
                caseNumber,
                sittings = detail.Sittings.Count,
                pleas = Summary(detail.Pleas),
                motions = Summary(detail.Motions),
                detail.Problem,
            };

            if (detail.Problem is not null) problems++;
            if (StoppedForSignIn(browser, Say)) return Finish(1);

            PortalTable? protocols = null;

            if (detail.Problem is null)
            {
                protocols = await collector.CollectFolderAsync(PortalCaseCollector.Folder.Protocols);
                Say($"פרוטוקולים: {Describe(protocols)}");
                report["protocols"] = Summary(protocols);

                if (StoppedForSignIn(browser, Say)) return Finish(1);
            }

            if (fetchDocument && detail.Problem is null)
            {
                var candidate = new[]
                    {
                        (PortalCaseCollector.Folder.Motions, detail.Motions),
                        (PortalCaseCollector.Folder.Pleas, detail.Pleas),
                        (PortalCaseCollector.Folder.Protocols, protocols),
                    }
                    .SelectMany(f => (f.Item2?.Rows ?? []).Select(r => (Folder: f.Item1, Row: r)))
                    .Select(f => (f.Folder, Open: f.Row.Actions.Values.FirstOrDefault(a => a.Target == CaseTimeline.DocumentButton)))
                    .FirstOrDefault(f => f.Open is not null && !string.IsNullOrWhiteSpace(f.Open.Argument));

                if (candidate.Open is null)
                {
                    Say("מסמך: אין בתיק שורה עם קישור מסמך.");
                    report["document"] = new { problem = "no document link" };
                }
                else
                {
                    Say($"\nמסמך: פותח את הראשון בתיקייה {candidate.Folder}…");
                    var started = DateTime.Now;
                    var document = await collector.FetchDocumentAsync(caseNumber, candidate.Folder, candidate.Open);
                    var seconds = (DateTime.Now - started).TotalSeconds;

                    if (document.Problem is null && document.Pages.Count > 0)
                    {
                        var pdf = Path.ChangeExtension(outputPath, ".pdf");
                        PngPdfWriter.WriteToFile(document.Pages, pdf);
                        Say($"מסמך: {document.Pages.Count} עמודים, {seconds:F1}s → {Path.GetFullPath(pdf)}");
                    }
                    else
                    {
                        Say($"מסמך: {document.Problem ?? "לא הגיעו עמודים."} ({seconds:F1}s)");
                        problems++;
                    }

                    report["document"] = new
                    {
                        folder = candidate.Folder.ToString(),
                        pages = document.Pages.Count,
                        seconds = Math.Round(seconds, 1),
                        document.Problem,
                    };

                    if (StoppedForSignIn(browser, Say)) return Finish(1);
                }
            }

            if (probeSession) await ProbeSessionAsync(browser, signedInAt, report, Flush, Say);

            return Finish(problems == 0 ? 0 : 1);
        }
        catch (Exception ex)
        {
            Say($"נכשל: {ex.GetType().Name}: {ex.Message}");
            report["failure"] = $"{ex.GetType().Name}: {ex.Message}";
            return Finish(3);
        }

        int Finish(int exitCode)
        {
            report["exitCode"] = exitCode;

            try
            {
                File.WriteAllText(outputPath, JsonSerializer.Serialize(report, Json), new UTF8Encoding(true));
                Say($"\nנכתב: {Path.GetFullPath(outputPath)}");
            }
            catch (IOException ex)
            {
                Say($"הפלט לא נכתב: {ex.Message}");
            }

            Say($"יומן: {PortalLog.File}");
            return exitCode;
        }
    }

    /// <summary>
    /// Whether the profile still holds a session: one navigation to the lawyer's home page on the
    /// SSO host, and the identity selector read if it arrived.
    /// </summary>
    private static async Task<PortalSessionReading> ReadExistingSessionAsync(WebView2PortalBrowser browser)
    {
        try
        {
            var page = await browser.NavigateAsync(PortalRoots.NationalIdHome);

            bool? selector = null;

            if (page.HttpStatus == 200 && !page.Blocked)
            {
                selector = (await new PortalIdentities(browser).ReadAsync()).Problem is null;
            }

            return PortalSessionClassifier.Classify(page.Url, selector, PortalRoots.VerifiedNationalIdRoots);
        }
        catch (PortalSignInRequiredException ex)
        {
            return new PortalSessionReading(PortalSessionState.SignInRequired, null, ex.Message);
        }
        catch (PortalUnavailableException ex)
        {
            return new PortalSessionReading(PortalSessionState.Unknown, null, ex.Message);
        }
    }

    /// <summary>
    /// Switches to every identity the selector offers and counts what "התיקים שלי" lists under each,
    /// keeping the page's structure beside the output.
    /// </summary>
    /// <remarks>
    /// Two questions at once. Whether the identities a card holds are all reachable through national
    /// identity — the selector has shown 3 and then 2 — and why the card's scan finds a handful of
    /// cases under an identity that has dozens. The structure file is the search form as the page
    /// renders it, which is what the collector submits without setting anything.
    /// </remarks>
    private static async Task<object> ScanIdentitiesAsync(
        WebView2PortalBrowser browser, string outputPath, DateOnly? casesFrom, Action<string> say)
    {
        say("\nזהויות: קורא את בורר הזהויות…" +
            (casesFrom is { } since ? $" רשימות התיקים ייקראו מתאריך פתיחה {since:dd/MM/yyyy}." : " רשימות התיקים ייקראו בטווח שבטופס."));

        await browser.NavigateAsync(browser.ApplicationRoot + "HomePage.aspx");
        var list = await new PortalIdentities(browser).ReadAsync();

        if (list.Problem is not null)
        {
            say($"זהויות: {list.Problem}");
            return new { problem = list.Problem };
        }

        say($"זהויות: {list.Identities.Count} — {string.Join(" · ", list.Identities.Select(i => i.Label))}; " +
            $"פעילה: {list.Identities.FirstOrDefault(i => i.Value == list.Selected)?.Label ?? list.Selected}");

        var results = new List<object>();
        var index = 0;

        foreach (var identity in list.Identities)
        {
            index++;

            if (browser.SignInRequired)
            {
                say("הכניסה פגה באמצע סריקת הזהויות.");
                break;
            }

            var cases = await new PortalCollector(browser) { Identity = identity.Value, CasesFrom = casesFrom }
                .CollectMyCasesAsync();

            say($"זהות {index} ({identity.Label}): {cases.Rows.Count} שורות" +
                (cases.Total is int total ? $" מתוך {total}" : string.Empty) +
                (cases.Problem is not null ? $" · בעיה: {cases.Problem}" : string.Empty));

            string? structureFile = null;

            try
            {
                structureFile = Path.ChangeExtension(outputPath, $".cases-{index}.json");
                await File.WriteAllTextAsync(structureFile, await browser.DescribeAsync(), new UTF8Encoding(true));
            }
            catch (Exception ex) when (ex is PortalUnavailableException or IOException)
            {
                say($"מבנה הדף לא נשמר: {ex.Message}");
                structureFile = null;
            }

            results.Add(new
            {
                identity.Label,
                rows = cases.Rows.Count,
                cases.Total,
                cases.Headers,
                cases.Problem,
                structureFile,
            });
        }

        return new { selected = list.Selected, results };
    }

    /// <summary>
    /// Leaves the session alone for growing gaps and looks at it after each, until it has ended.
    /// </summary>
    /// <remarks>
    /// Each look is one navigation to the lawyer's home page and a read of the identity selector —
    /// nothing about any case. A look is itself activity, so the gap before a failing look bounds an
    /// idle timeout from above and the gap before the last passing one bounds it from below; the time
    /// since sign-in at the failure bounds any absolute limit. A redirect that arrives a moment after
    /// the page loaded is the same answer, so each passing look waits a few seconds and asks again.
    /// </remarks>
    private static async Task ProbeSessionAsync(
        WebView2PortalBrowser browser,
        DateTimeOffset signedInAt,
        Dictionary<string, object?> report,
        Action flush,
        Action<string> say)
    {
        var probes = new List<object>();
        report["sessionProbe"] = probes;

        say($"\nמדידת משך הכניסה: בדיקה אחרי {string.Join(", ", ProbeGapsMinutes)} דקות של שקט, " +
            "עד שהכניסה פגה. אין צורך לעשות דבר.");

        var lastActivity = DateTimeOffset.Now;

        foreach (var gap in ProbeGapsMinutes)
        {
            var wait = lastActivity + TimeSpan.FromMinutes(gap) - DateTimeOffset.Now;
            if (wait > TimeSpan.Zero) await Task.Delay(wait);

            var at = DateTimeOffset.Now;
            PortalSessionReading reading;

            try
            {
                var page = await browser.NavigateAsync(PortalRoots.NationalIdHome);

                bool? selector = page.HttpStatus == 200 && !page.Blocked
                    ? (await new PortalIdentities(browser).ReadAsync()).Problem is null
                    : null;

                reading = PortalSessionClassifier.Classify(page.Url, selector, PortalRoots.VerifiedNationalIdRoots);

                if (reading.State == PortalSessionState.SignedIn)
                {
                    await Task.Delay(TimeSpan.FromSeconds(5));

                    if (browser.SignInRequired)
                    {
                        reading = new PortalSessionReading(
                            PortalSessionState.SignInRequired, null, "הפניה לכניסה הגיעה אחרי שהדף נטען.");
                    }
                }
            }
            catch (PortalSignInRequiredException ex)
            {
                reading = new PortalSessionReading(PortalSessionState.SignInRequired, null, ex.Message);
            }
            catch (PortalUnavailableException ex)
            {
                reading = new PortalSessionReading(PortalSessionState.Unknown, null, ex.Message);
            }

            var sinceSignIn = at - signedInAt;
            var idle = at - lastActivity;

            say($"[{at:HH:mm}] {sinceSignIn.TotalMinutes:F0} דקות מהכניסה, {idle.TotalMinutes:F0} דקות שקט — " +
                (reading.State == PortalSessionState.SignedIn ? "מחובר" : $"{reading.State}: {reading.Reason}"));

            probes.Add(new
            {
                at,
                minutesSinceSignIn = Math.Round(sinceSignIn.TotalMinutes, 1),
                idleMinutes = Math.Round(idle.TotalMinutes, 1),
                state = reading.State.ToString(),
                reading.Reason,
            });
            flush();

            if (reading.State != PortalSessionState.SignedIn)
            {
                say($"הכניסה לא החזיקה {idle.TotalMinutes:F0} דקות של שקט, " +
                    $"{sinceSignIn.TotalMinutes:F0} דקות אחרי הכניסה.");
                return;
            }

            lastActivity = DateTimeOffset.Now;
        }

        say("הכניסה החזיקה בכל הבדיקות.");
    }

    private static bool StoppedForSignIn(WebView2PortalBrowser browser, Action<string> say)
    {
        if (!browser.SignInRequired) return false;

        say("הכניסה לנט המשפט פגה באמצע הבדיקה. מה שנאסף עד כאן נכתב.");
        return true;
    }

    private static string Describe(PortalTable? table) =>
        table is null ? "לא נאסף"
        : table.Problem is not null && table.Rows.Count == 0 ? $"בעיה ({table.Problem})"
        : $"{table.Rows.Count} שורות";

    private static object? Summary(PortalTable? table) =>
        table is null ? null : new { rows = table.Rows.Count, table.Headers, table.Problem };

    private static string Selector(bool? present, int? options) => present switch
    {
        true => $"קיים ({options?.ToString() ?? "?"} אפשרויות)",
        false => "אין",
        null => "לא ניתן היה לבדוק",
    };

    private static string HostAndPath(string address) =>
        Uri.TryCreate(address, UriKind.Absolute, out var uri) ? uri.Host + uri.AbsolutePath : address;
}
