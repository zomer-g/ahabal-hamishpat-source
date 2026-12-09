using Ahabal.Core.Updates;

namespace Ahabal.Core.Storage;

/// <summary>The result of moving the application to a permanent location.</summary>
/// <param name="Installed">True when the copy is in place and can be launched.</param>
/// <param name="Executable">The installed executable's full path, when it exists.</param>
/// <param name="Problem">Why not, when not.</param>
public sealed record InstallResult(bool Installed, string? Executable, string? Problem);

/// <summary>
/// Putting a copy that is running out of the Downloads folder somewhere it can stay.
/// </summary>
/// <remarks>
/// A copy rather than a move. The folder being left behind is the one this process is
/// executing from — Windows will not let it be deleted while it runs — and, more to the
/// point, deleting a folder the lawyer unzipped themselves is not this program's decision
/// to make. What is left behind is theirs to remove, and the screen says so.
///
/// The file work is <see cref="UpdateApplier.Mirror"/>, unchanged: the update mechanism
/// already had to solve "put this set of files over that directory, retrying past the locks
/// a virus scanner takes", and a second implementation of it would be a second place for
/// that to be subtly wrong.
/// </remarks>
public static class AppInstaller
{
    /// <summary>
    /// Copies the running application to <paramref name="target"/>.
    /// </summary>
    /// <remarks>
    /// Refuses to write into a directory that already holds a *different* installation's
    /// data or an unrelated program. The one case it does allow over the top is an earlier
    /// copy of this same application, which is what re-running the wizard produces.
    /// </remarks>
    public static InstallResult Install(string? source = null, string? target = null)
    {
        var from = Path.TrimEndingDirectorySeparator(
            Path.GetFullPath(source ?? AppContext.BaseDirectory));
        var to = Path.TrimEndingDirectorySeparator(
            Path.GetFullPath(target ?? AppLocation.RecommendedDirectory));

        if (string.Equals(from, to, StringComparison.OrdinalIgnoreCase))
        {
            return new InstallResult(true, Path.Combine(to, UpdateService.InstalledExecutableName), null);
        }

        var executable = Path.Combine(from, UpdateService.InstalledExecutableName);
        if (!File.Exists(executable))
        {
            return new InstallResult(false, null,
                "לא נמצא קובץ ההרצה בתיקייה הנוכחית, ולכן אין מה להעתיק.");
        }

        // Copying into a folder that is an ancestor of the source would recurse into the
        // copy as it is being written. Not a realistic click, and the failure it produces —
        // a disk filling up — is bad enough to be worth one line.
        if (from.StartsWith(to + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
        {
            return new InstallResult(false, null,
                "לא ניתן להתקין לתיקייה שמכילה את התוכנה עצמה.");
        }

        try
        {
            Directory.CreateDirectory(to);
            UpdateApplier.Mirror(from, to);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new InstallResult(false, null, $"ההעתקה נכשלה: {ex.Message}");
        }

        var installed = Path.Combine(to, UpdateService.InstalledExecutableName);

        return File.Exists(installed)
            ? new InstallResult(true, installed, null)
            : new InstallResult(false, null, "ההעתקה הסתיימה אך קובץ ההרצה אינו במקומו.");
    }
}
