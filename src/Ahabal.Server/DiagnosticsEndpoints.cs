using System.Reflection;
using System.Runtime.InteropServices;

using Ahabal.Core.Security;
using Ahabal.Core.Storage;

using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace Ahabal.Server;

/// <summary>
/// The diagnostic recording behind the settings screen: start, stop, list, show in Explorer.
/// </summary>
/// <remarks>
/// For a lawyer whose problem cannot be seen from here. They switch it on, do what goes wrong,
/// switch it off and send the file. See <see cref="DiagnosticRecording"/> for what goes in and
/// what never does.
/// </remarks>
public static class DiagnosticsEndpoints
{
    public static void MapDiagnostics(this RouteGroupBuilder api)
    {
        // Reads a small state file and a folder listing. Contacts nothing.
        api.MapGet("/diagnostics", () => Results.Ok(Status()));

        api.MapPost("/diagnostics/start", (AhabalHost host, CaseStore cases) =>
        {
            DiagnosticRecording.Start(Header(host, cases));
            return Results.Ok(Status());
        });

        api.MapPost("/diagnostics/stop", () =>
        {
            DiagnosticRecording.Stop();
            return Results.Ok(Status());
        });

        // Opens Explorer on the newest recording, selected, so it can be dragged into an email.
        // The path is taken from the folder listing, never from the request.
        api.MapPost("/diagnostics/open", () =>
        {
            var newest = DiagnosticRecording.Files().FirstOrDefault();
            if (newest is null) return Results.NotFound(new { error = "עדיין לא הוקלט יומן במחשב הזה." });

            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
            {
                FileName = "explorer.exe",
                ArgumentList = { $"/select,{newest.Path}" },
                UseShellExecute = false,
            });

            return Results.Ok(new { file = newest.Path });
        });
    }

    private static object Status()
    {
        var current = DiagnosticRecording.Current;

        return new
        {
            recording = current is not null,
            startedAt = current?.StartedAt,
            endsAt = current?.EndsAt,
            file = current?.File,
            folder = DiagnosticRecording.Folder,
            files = DiagnosticRecording.Files().Take(10).Select(f => new
            {
                name = f.Name,
                path = f.Path,
                bytes = f.Bytes,
                modified = f.Modified,
                current = f.Current,
            }),
        };
    }

    /// <summary>
    /// What the machine and the card look like as the recording starts.
    /// </summary>
    /// <remarks>
    /// Nothing here can prompt: the reader is asked for its state, the store for the
    /// certificate's properties, and neither opens the key. The certificate's subject is left
    /// out — it carries the lawyer's name and ID number — and so is the ID number itself; that
    /// it is set, and whether it matches the card, is what a diagnosis needs.
    /// </remarks>
    internal static IEnumerable<string> Header(AhabalHost host, CaseStore cases)
    {
        var lines = new List<string>();

        void Add(string label, Func<object?> value)
        {
            try
            {
                lines.Add($"{label}: {value() ?? "—"}");
            }
            catch (Exception ex)
            {
                lines.Add($"{label}: לא נקרא ({ex.GetType().Name}: {ex.Message})");
            }
        }

        var assembly = typeof(DiagnosticsEndpoints).Assembly;

        Add("גרסה", () => assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
                          ?? assembly.GetName().Version?.ToString());
        Add("מערכת הפעלה", () => $"{RuntimeInformation.OSDescription} · {RuntimeInformation.OSArchitecture}");
        Add(".NET", () => RuntimeInformation.FrameworkDescription);
        Add("תיקיית הנתונים", () => AppPaths.Root);
        Add("מצב הדגמה", () => host.UseFixtures ? "כן" : "לא");
        Add("מצב עבודה", () => host.RunningAuthMode ?? "כרטיס");

        var settings = Settings.Load();

        Add("איסוף מאתר נט המשפט", () => settings.CollectFromPortal ? "מופעל" : "כבוי");
        Add("השלמת מסמכים ברקע", () => settings.FetchDocumentsInBackground ? "מופעלת" : "כבויה");
        Add("סנכרון בפתיחה", () => settings.SyncOnStartup ? "מופעל" : "כבוי");
        Add("תיקים", () => $"{cases.All.Count} · עדכון אוטומטי מופעל ב‑{cases.All.Count(c => c.SyncEnabled)}");

        Add("קורא כרטיסים", () =>
        {
            var reading = CardPresence.Read();
            return $"{(reading.CardInReader ? "יש כרטיס" : "אין כרטיס")} · {reading.Readers} קוראים" +
                   (reading.ReaderNames is { Count: > 0 } names ? $" ({string.Join(" | ", names)})" : "") +
                   (reading.Problem is null ? "" : $" · {reading.Problem}");
        });

        Add("תעודה בהגדרות", () => string.IsNullOrWhiteSpace(settings.CertificateThumbprint)
            ? "לא נבחרה"
            : $"…{settings.CertificateThumbprint.Replace(" ", "")[^8..]}");
        Add("מספר זהות בהגדרות", () => string.IsNullOrWhiteSpace(settings.UserId) ? "חסר" : "קיים");

        if (!string.IsNullOrWhiteSpace(settings.CertificateThumbprint))
        {
            Add("התעודה במאגר", () => CardPresence.CertificateInStore(settings.CertificateThumbprint) ? "כן, עם מפתח" : "לא");

            Add("פרטי התעודה", () =>
            {
                var card = CertificateResolver.ResolveByThumbprint(settings.CertificateThumbprint);
                return $"מנפיק: {card.Issuer} · בתוקף עד {card.NotAfter:yyyy-MM-dd}" +
                       $" · מתחברת לנט המשפט: {(card.SupportsClientAuthentication ? "כן" : "לא — תעודת חתימה בלבד")}" +
                       $" · אלגוריתם: {card.Certificate.PublicKey.Oid.FriendlyName}" +
                       $" · מספר הזהות תואם לתעודה: {(CertificateResolver.IdMatches(card.IdNumber, settings.UserId) ? "כן" : "לא")}";
            });

            // Masked — names and numbers become x and # — so the layout can be read without
            // the lawyer's name or ID number: which field carries the number, and how.
            Add("מבנה נושא התעודה", () => CertificateResolver.SubjectShape(
                CertificateResolver.ResolveByThumbprint(settings.CertificateThumbprint).Subject));
            Add("מספר זהות נקרא מהתעודה", () =>
                CertificateResolver.ResolveByThumbprint(settings.CertificateThumbprint).IdNumber is null ? "לא" : "כן");

            Add("ספק המפתח", () =>
                CardKeyProvider.Describe(CertificateResolver.ResolveByThumbprint(settings.CertificateThumbprint).Certificate));
        }

        Add("תעודות בכרטיסים", () => CertificateResolver.FindCandidates(includeExpired: true).Count);

        Add("מצב הכרטיס", () => host.Card?.State is { } state
            ? $"בקורא: {state.CardInReader} · התעודה זמינה: {state.CertificateOnCard} · ממשק בתי תוכנה פתוח: {state.CourtUnlocked}" +
              $" · שני החלקים פתוחים: {state.Unlocked} · בעיה אחרונה: {state.UnlockProblem ?? "אין"}"
            : "בדיקת הכרטיס אינה פעילה");
        Add("דפדפן האתר", () => host.Portal is { IsReady: true } ? "פעיל" : $"לא פעיל · {host.PortalProblem ?? "טרם הועלה"}");
        Add("פתיחה אחרונה של הכרטיס", () => host.LastUnlock is { } last
            ? $"ממשק בתי תוכנה: {last.CourtProblem ?? "תקין"} · אתר נט המשפט: {last.SiteProblem ?? "תקין"}"
            : "טרם נפתח בהפעלה הזו");

        return lines;
    }
}
