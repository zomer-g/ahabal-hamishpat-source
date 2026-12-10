using System.IO;
using System.Text;

using Ahabal.Core.Portal;
using Ahabal.Core.Storage;
using Ahabal.Core.Updates;

namespace Ahabal.Shell;

/// <summary>
/// What actually happened to each case, printed.
///
///     AhabalHaMishpat.exe --session-report [out.txt]
///
/// </summary>
/// <remarks>
/// A report of "מלא בלאגן, רק חלק מהתיקים סונכרנו" cannot be answered from a screen. The
/// case list shows final states; what it cannot show is which case was attempted, what each
/// source said, and which of the two refused it. And the stores that hold those answers are
/// DPAPI-encrypted, so nothing outside this application can read them — which leaves the
/// person diagnosing with a screenshot and a guess.
///
/// This reads them and lays out one line per case: when it was last updated, why not when
/// not, and what נט המשפט actually returned for it. It reaches no network, touches no card
/// and writes nothing back — it is a reader, and it can be run while the application is open.
/// </remarks>
internal static class SessionReportMode
{
    public const string Flag = "--session-report";

    public static Task<int> RunAsync(string[] args)
    {
        var output = new StringBuilder();

        void Say(string line = "")
        {
            Console.WriteLine(line);
            output.AppendLine(line);
        }

        try
        {
            var cases = new CaseStore();
            var portal = PortalStore.Load();
            var tracked = cases.All;

            Say($"אהבל המשפט — דוח מצב · {DateTimeOffset.Now:dd.MM.yyyy HH:mm}");
            Say($"גרסה {UpdateService.CurrentVersion} · נתונים ב-{AppPaths.Root}");
            Say(new string('=', 78));
            Say();

            // ---- the headline: how many of them actually have anything ------------------

            var never = tracked.Count(c => c.LastSyncedAt is null && c.LastSyncProblem is null);
            var refused = tracked.Count(c => c.LastSyncProblem is not null);
            var updated = tracked.Count(c => c.LastSyncedAt is not null && c.LastSyncProblem is null);

            Say($"תיקים במעקב: {tracked.Count}");
            Say($"  עודכנו       : {updated}");
            Say($"  לא ניתן לעדכן: {refused}");
            Say($"  טרם נוסו     : {never}");
            Say();

            if (tracked.Count == 0)
            {
                Say("רשימת המעקב ריקה — לא נאספו תיקים כלל.");
            }

            // ---- and then each one, with what each source had to say ---------------------

            foreach (var c in tracked.OrderBy(c => c.Display, StringComparer.Ordinal))
            {
                var detail = portal.CaseDetails.TryGetValue(Bare(c.Display), out var d) ? d : null;

                Say(new string('-', 78));
                Say($"{c.Display}{(c.Nickname is { Length: > 0 } n ? $"  ({n})" : "")}");
                Say($"  זהות        : {c.PortalIdentityLabel ?? "(לא סומנה)"}");
                Say($"  עודכן       : {Stamp(c.LastSyncedAt)}");

                if (c.LastSyncProblem is { Length: > 0 } problem)
                {
                    // The whole point of the report. This is the sentence that says which of
                    // the two sources refused, and why — and it is the one thing a case card
                    // can only summarise as "לא ניתן לעדכן".
                    Say($"  ⚠ הסיבה     : {problem}");
                }

                if (!c.SyncEnabled) Say("  עדכון אוטומטי מכובה לתיק הזה.");

                if (detail is null)
                {
                    Say("  נט המשפט    : לא נאסף דבר עבור התיק הזה.");
                }
                else
                {
                    Say($"  נט המשפט    : נאסף {Stamp(detail.CollectedAt)}");
                    Say($"      דיונים      : {detail.Sittings.Count}");
                    Say($"      כתבי טענות  : {Rows(detail.Pleas)}");
                    Say($"      בקשות       : {Rows(detail.Motions)}");
                    if (detail.Problem is { Length: > 0 }) Say($"      ⚠ {detail.Problem}");
                }

                // The documents, and above all the ones that did not arrive.
                //
                // Their reasons are recorded in the archive manifest, which is DPAPI-
                // encrypted — so before this the only way to read one was to open that case's
                // archive tab and know to look. A decision that would not open was a dead end
                // for anyone diagnosing it.
                var manifest = CaseArchive.Load(c.StorageKey, c.Display);
                var stored = manifest.Documents.Count(doc => doc.LastError is null);
                var failed = manifest.Documents.Where(doc => doc.LastError is not null).ToList();

                Say($"  מסמכים      : {stored} שמורים" +
                    (failed.Count > 0 ? $", {failed.Count} נכשלו" : "") +
                    (manifest.PortalDocuments.Count > 0
                        ? $", {manifest.PortalDocuments.Count} מנט המשפט"
                        : ""));

                foreach (var doc in failed)
                {
                    Say($"      ⚠ {doc.DocumentId} — {Trim(doc.Title)}");
                    Say($"        {doc.LastError}");
                }
            }

            // ---- the lists that are collected once per identity, not per case ------------

            Say(new string('=', 78));
            Say($"רשימת התיקים באתר : {portal.Cases.Count} תיקים, נאספה {Stamp(portal.CasesCollectedAt)}");
            Say($"הדיונים שלי       : {portal.Hearings.Count} דיונים, נאספו {Stamp(portal.HearingsCollectedAt)}");
            Say($"זהויות שהכרטיס נושא: {portal.Identities.Count}");

            foreach (var identity in portal.Identities)
            {
                var listed = portal.Cases.Count(c => c.Identity == identity.Value);
                Say($"    {identity.Label} — {listed} תיקים ברשימה שלה");
            }

            if (portal.Notice is { Length: > 0 }) Say($"⚠ {portal.Notice}");

            // ---- and where to read the rest ---------------------------------------------

            Say();
            Say("לוגים:");
            foreach (var (what, path) in new[]
                     {
                         ("מהלך האיסוף מנט המשפט", PortalLog.File),
                         ("בקשות הממשק (רק עם AHABAL_TRACE=1)", Ahabal.Server.SessionTrace.File),
                         ("פניות לשרת העדכונים", UpdateAccessLog.FilePath),
                     })
            {
                var exists = File.Exists(path);
                var size = exists ? $"{new FileInfo(path).Length / 1024.0:0.0} KB" : "אינו קיים";
                Say($"  {what,-38} {size}  {path}");
            }
        }
        catch (Exception ex)
        {
            Say($"הדוח נכשל: {ex.GetType().Name}: {ex.Message}");
        }

        if (args.Length > 1)
        {
            try
            {
                // With a BOM: this is opened in Notepad as often as anywhere else, and
                // without one the Hebrew arrives as mojibake.
                File.WriteAllText(args[1], output.ToString(), new UTF8Encoding(true));
                Console.WriteLine();
                Console.WriteLine($"נשמר ל-{args[1]}");
            }
            catch (IOException ex)
            {
                Console.WriteLine($"לא ניתן לכתוב את הדוח: {ex.Message}");
            }
        }

        return Task.FromResult(0);
    }

    /// <summary>A title short enough to sit on one line of a report.</summary>
    private static string Trim(string? title) =>
        title is null ? "(ללא שם)" : title.Length <= 60 ? title : title[..57] + "…";

    /// <summary>The bare case number, which is how the portal snapshot keys its detail.</summary>
    private static string Bare(string display) => display.Trim();

    private static string Stamp(DateTimeOffset? at) =>
        at is null ? "מעולם לא" : at.Value.ToString("dd.MM.yyyy HH:mm");

    private static string Rows(PortalTable? table) =>
        table is null
            ? "לא נאספו"
            : $"{table.Rows.Count} שורות" +
              (table.Total is { } total && total != table.Rows.Count ? $" (מתוך {total})" : "") +
              (table.Problem is { Length: > 0 } p ? $" ⚠ {p}" : "");
}
