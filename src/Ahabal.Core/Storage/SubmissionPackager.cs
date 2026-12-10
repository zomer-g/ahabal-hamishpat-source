using System.Text;

namespace Ahabal.Core.Storage;

/// <param name="Directory">Where the package was written.</param>
/// <param name="Files">The file names inside it.</param>
public sealed record SubmissionPackage(string Directory, IReadOnlyList<string> Files);

/// <summary>
/// Assembles everything a submission needs into one folder.
///
/// This exists because CaseSubmissionSI is locked. Rather than letting the wizard collapse
/// at the final step, it finishes the job in the only way currently available: the
/// attachments, a cover sheet with every detail the official form asks for, and a
/// checklist — all in a folder the lawyer can hand to the official portal.
///
/// The work is never wasted, and if signing is solved later the same draft can be
/// transmitted directly with no re-entry.
/// </summary>
public static class SubmissionPackager
{
    public static SubmissionPackage Build(SubmissionDraft draft)
    {
        ArgumentNullException.ThrowIfNull(draft);

        var stamp = DateTime.Now.ToString("yyyy-MM-dd-HHmm");
        var folderName = $"הגשה-{Sanitise(draft.CaseDisplay ?? "ללא-תיק")}-{stamp}";
        var directory = SafePath.Within(Path.Combine(AppPaths.Root, "submissions"), folderName);
        Directory.CreateDirectory(directory);

        var written = new List<string>();

        foreach (var attached in draft.Files)
        {
            var source = DraftFileStore.PathFor(draft.Id, attached);
            if (source is null || !File.Exists(source)) continue;

            // Restored to the name the lawyer recognises. Storage names the file by id so
            // an uploaded name can never steer a path; the package is for humans, so it
            // carries the original name back — de-duplicated, since two attachments may
            // legitimately share one.
            var target = UniquePath(directory, attached.OriginalName);
            File.Copy(source, target, overwrite: false);
            written.Add(Path.GetFileName(target));
        }

        const string coverName = "דף-נתונים.txt";
        File.WriteAllText(Path.Combine(directory, coverName), BuildCoverSheet(draft), new UTF8Encoding(true));
        written.Add(coverName);

        const string checklistName = "רשימת-בדיקה.txt";
        File.WriteAllText(Path.Combine(directory, checklistName), BuildChecklist(draft), new UTF8Encoding(true));
        written.Add(checklistName);

        SubmissionStore.Audit("package-exported", new
        {
            draftId = draft.Id,
            caseDisplay = draft.CaseDisplay,
            fileCount = draft.Files.Count,
            directory,
        });

        return new SubmissionPackage(directory, written);
    }

    private static string BuildCoverSheet(SubmissionDraft draft) =>
        new StringBuilder()
            .AppendLine("דף נתונים להגשה — אהבל המשפט")
            .AppendLine("=====================================")
            .AppendLine()
            .AppendLine($"תיק:              {draft.CaseDisplay ?? "—"}")
            .AppendLine($"משימת הגשה:       {draft.SubmissionTaskId ?? "—"}")
            .AppendLine($"סוג המסמך:        {draft.DocumentTypeName ?? "—"}")
            .AppendLine($"בעל דין:          {draft.Party ?? "—"}")
            .AppendLine($"תיאור:            {draft.Description ?? "—"}")
            .AppendLine()
            .AppendLine($"מספר קבצים:       {draft.Files.Count}")
            .AppendLine($"הוכן בתאריך:      {DateTime.Now:dd/MM/yyyy HH:mm}")
            .AppendLine()
            .AppendLine("קבצים:")
            .AppendJoin(Environment.NewLine, draft.Files.Select(f => $"  - {f.OriginalName}"))
            .AppendLine()
            .AppendLine()
            .AppendLine("הערה: החבילה הוכנה מקומית. שירות ההגשה של נט המשפט אינו זמין דרך")
            .AppendLine("הממשק כרגע, ולכן ההגשה עצמה מתבצעת בפורטל הרשמי.")
            .ToString();

    private static string BuildChecklist(SubmissionDraft draft) =>
        new StringBuilder()
            .AppendLine("רשימת בדיקה לפני הגשה")
            .AppendLine("=======================")
            .AppendLine()
            .AppendLine($"[ ] מספר התיק נכון: {draft.CaseDisplay ?? "—"}")
            .AppendLine("[ ] המסמך חתום כנדרש")
            .AppendLine("[ ] כל הנספחים מצורפים")
            .AppendLine("[ ] המועד האחרון להגשה טרם חלף")
            .AppendLine("[ ] בעל הדין שצוין הוא הנכון")
            .AppendLine("[ ] נשמר עותק אצלכם")
            .ToString();

    /// <summary>
    /// Strips anything that could steer a path. The case display comes from user input,
    /// so it is never trusted to build a directory name.
    /// </summary>
    /// <summary>Avoids overwriting when two attachments share a name.</summary>
    /// <remarks>
    /// The name is the one the lawyer uploaded, but it reaches here inside a draft, and a draft
    /// is whatever the screens last sent. It is cleaned to a bare name and every candidate is
    /// confirmed to be inside the package folder: before this, an absolute name replaced the
    /// folder entirely, and "..\" walked out of it — a copy of the uploaded bytes to anywhere
    /// on the disk, the Startup folder included. docs/SECURITY-AUDIT.md, S4.
    /// </remarks>
    private static string UniquePath(string directory, string fileName)
    {
        fileName = SafePath.CleanFileName(fileName, "קובץ");

        var candidate = SafePath.Within(directory, fileName);
        if (!File.Exists(candidate)) return candidate;

        var stem = Path.GetFileNameWithoutExtension(fileName);
        var extension = Path.GetExtension(fileName);

        for (var i = 2; i < 1000; i++)
        {
            candidate = SafePath.Within(directory, $"{stem} ({i}){extension}");
            if (!File.Exists(candidate)) return candidate;
        }

        return SafePath.Within(directory, $"{stem}-{Guid.NewGuid():N}{extension}");
    }

    private static string Sanitise(string value)
    {
        return SafePath.CleanFileName(value.Replace(".", ""), "ללא-תיק");
    }
}
