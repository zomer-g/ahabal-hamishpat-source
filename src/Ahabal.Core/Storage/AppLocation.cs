using System.Runtime.InteropServices;

namespace Ahabal.Core.Storage;

/// <summary>Where the application is running from, and whether that is somewhere to stay.</summary>
/// <param name="Directory">The folder the executable sits in.</param>
/// <param name="IsTemporary">
/// True when that folder is one people empty, sync or tidy — Downloads, the Desktop, Temp.
/// </param>
/// <param name="Reason">What is wrong with it, in words a screen can show. Null when nothing is.</param>
/// <param name="RecommendedDirectory">Where an installed copy belongs.</param>
/// <param name="AlreadyInstalled">True when it is already running from there.</param>
public sealed record AppLocationInfo(
    string Directory,
    bool IsTemporary,
    string? Reason,
    string RecommendedDirectory,
    bool AlreadyInstalled);

/// <summary>
/// Telling an application that lives in the Downloads folder from one that is installed.
/// </summary>
/// <remarks>
/// The package is a zip, so the usual first run is out of wherever it was unzipped — most
/// often Downloads. That works, and it is a bad place to leave it for three reasons that
/// only show up later: Downloads is a folder people empty; Windows and cleanup tools treat
/// it as disposable; and an automatic update replaces files *where they are*, so the update
/// mechanism would keep writing a 70MB executable into it.
///
/// None of that is a reason to refuse to run. It is a reason to say so once, offer to move,
/// and never make the archive depend on the answer — which is why the data location is
/// resolved entirely separately, in <see cref="AppPaths"/>.
/// </remarks>
public static class AppLocation
{
    /// <summary>Where an installed copy belongs: per-user, no administrator rights needed.</summary>
    public static string RecommendedDirectory => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "Programs", "Ahabal");

    /// <summary>What can be said about where this copy is running from.</summary>
    public static AppLocationInfo Describe(string? directory = null)
    {
        var here = Path.TrimEndingDirectorySeparator(
            Path.GetFullPath(directory ?? AppContext.BaseDirectory));
        var recommended = Path.TrimEndingDirectorySeparator(RecommendedDirectory);

        var installed = string.Equals(here, recommended, StringComparison.OrdinalIgnoreCase);

        var reason = installed ? null : TemporaryReason(here);

        return new AppLocationInfo(here, reason is not null, reason, recommended, installed);
    }

    /// <summary>
    /// Why this folder is not somewhere to leave a program, when it is not.
    /// </summary>
    /// <remarks>
    /// Named folders rather than a guess about the path's shape. "Anywhere outside Program
    /// Files is temporary" would flag a deliberate install on a second drive, and a lawyer
    /// who put it there on purpose being nagged about it every launch learns to dismiss the
    /// message that matters.
    /// </remarks>
    private static string? TemporaryReason(string directory)
    {
        foreach (var (root, why) in SuspectRoots())
        {
            if (root is not { Length: > 0 }) continue;

            var trimmed = Path.TrimEndingDirectorySeparator(root);

            if (directory.Equals(trimmed, StringComparison.OrdinalIgnoreCase) ||
                directory.StartsWith(trimmed + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            {
                return why;
            }
        }

        return null;
    }

    private static IEnumerable<(string? Root, string Why)> SuspectRoots()
    {
        yield return (Downloads(),
            "התוכנה רצה מתיקיית ההורדות. זו תיקייה שמתרוקנת — בניקוי דיסק, בכלי תחזוקה, " +
            "או ביד — ועדכון אוטומטי כותב את הגרסה החדשה בדיוק לשם.");

        yield return (Path.GetTempPath(),
            "התוכנה רצה מתיקייה זמנית. ווינדוס מוחק אותה, ולעיתים בלי להודיע.");

        yield return (Environment.GetFolderPath(Environment.SpecialFolder.Desktop),
            "התוכנה רצה משולחן העבודה. אם שולחן העבודה מגובה לענן, כל עדכון יעלה " +
            "לשם קובץ הרצה של 70MB מחדש.");

        // The zip's own folder, when someone runs it straight out of the archive viewer.
        // Windows extracts to a temp path first, which the Temp check above already covers,
        // but an explicit extract into "…\ahabal-0.1.1-win-x64" beside the zip is common.
        yield return (Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
            "התוכנה רצה מתוך תיקיית המסמכים. עדיף להפריד בין התוכנה לבין הקבצים שלכם.");
    }

    /// <summary>
    /// The Downloads folder, asked of Windows rather than assumed.
    /// </summary>
    /// <remarks>
    /// There is no <c>SpecialFolder</c> for it, and the literal path is wrong on any machine
    /// where it has been redirected — which is every machine with OneDrive backup switched
    /// on, and the exact case this check exists for. The fallback is the literal path, for a
    /// system that refuses the call.
    /// </remarks>
    private static string? Downloads()
    {
        try
        {
            var folder = new Guid("374DE290-123F-4565-9164-39C4925E467B");

            if (SHGetKnownFolderPath(folder, 0, IntPtr.Zero, out var raw) == 0)
            {
                try
                {
                    return Marshal.PtrToStringUni(raw);
                }
                finally
                {
                    Marshal.FreeCoTaskMem(raw);
                }
            }
        }
        catch (DllNotFoundException)
        {
        }
        catch (EntryPointNotFoundException)
        {
        }

        var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        return profile.Length == 0 ? null : Path.Combine(profile, "Downloads");
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHGetKnownFolderPath(
        [MarshalAs(UnmanagedType.LPStruct)] Guid rfid, uint flags, IntPtr token, out IntPtr path);
}
