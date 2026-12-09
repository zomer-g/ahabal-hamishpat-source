using System.IO.Compression;

namespace Ahabal.Core.Updates;

/// <summary>
/// Unpacking a release package, and judging whether what came out of it can be run.
/// </summary>
/// <remarks>
/// Its own file, with nothing but the file system under it, because it is compiled twice: into
/// the application, and into the small update helper that unpacks as an administrator
/// (src/Ahabal.Updater). See <see cref="ElevatedUpdate"/>.
/// </remarks>
public static class PackageArchive
{
    /// <summary>The most files a package may hold. A release has a few dozen.</summary>
    private const int MaxEntries = 5000;

    /// <summary>The most a package may unpack to. A release is a few hundred megabytes at most.</summary>
    private const long MaxUnpackedBytes = 2L * 1024 * 1024 * 1024;

    /// <summary>
    /// Unpacks a verified archive into an empty staging directory.
    /// </summary>
    /// <remarks>
    /// Called only after the archive's digest has matched the signed manifest, so the bytes
    /// are the author's. The path check below is nonetheless unconditional, and stays that
    /// way: an archive entry named <c>..\..\Startup\x.exe</c> is a file written outside the
    /// directory this thinks it is filling, and the difference between "cannot happen" and
    /// "is not permitted to happen" is the difference between one mistake and a compromised
    /// machine. Verification and containment answer different questions.
    /// </remarks>
    /// <returns>The staging directory, filled.</returns>
    public static string Unpack(string archivePath, string destination)
    {
        var target = destination;

        // Whatever an interrupted earlier attempt left behind is not part of this version.
        // Merging into it would produce an install that is neither version.
        if (Directory.Exists(target)) Directory.Delete(target, recursive: true);
        Directory.CreateDirectory(target);

        var root = Path.GetFullPath(target);

        using var archive = ZipFile.OpenRead(archivePath);

        // Bounded as well as contained. The archive is signed, so these are the limits of a
        // mistake rather than of an attacker: a release script that zipped the wrong folder
        // should fail here, not fill the disk of every installation that took it.
        if (archive.Entries.Count > MaxEntries)
        {
            throw new InvalidDataException("החבילה מכילה יותר קבצים מהצפוי. ההתקנה בוטלה.");
        }

        long total = 0;

        foreach (var entry in archive.Entries)
        {
            // A directory entry: nothing to write, and the file entries under it create it.
            if (entry.Name.Length == 0) continue;

            // "file.exe:stream" is a file and an NTFS alternate data stream at once, and a
            // path check by prefix does not see the difference.
            if (entry.FullName.Contains(':'))
            {
                throw new InvalidDataException($"החבילה מכילה שם קובץ לא תקין ('{entry.FullName}'). ההתקנה בוטלה.");
            }

            total += entry.Length;
            if (entry.Length < 0 || total > MaxUnpackedBytes)
            {
                throw new InvalidDataException("החבילה גדולה מהצפוי כשהיא פרוסה. ההתקנה בוטלה.");
            }

            var full = Path.GetFullPath(Path.Combine(root, entry.FullName));

            if (!full.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.Ordinal))
            {
                throw new InvalidDataException(
                    $"החבילה מכילה קובץ שמנסה להיכתב מחוץ לתיקיית ההתקנה ('{entry.FullName}'). " +
                    "ההתקנה בוטלה.");
            }

            Directory.CreateDirectory(Path.GetDirectoryName(full)!);
            entry.ExtractToFile(full, overwrite: true);
        }

        return target;
    }

    /// <summary>
    /// Whether a staging directory holds something that could actually be run.
    /// </summary>
    /// <remarks>
    /// The application replaces itself by handing control to the staged executable, so a
    /// staging directory without one is a launch that exits and never comes back. Cheaper to
    /// notice here, while there is still a working installation and a screen to say so on.
    /// </remarks>
    public static bool LooksInstallable(string stagingDirectory, string executableName) =>
        File.Exists(Path.Combine(stagingDirectory, executableName))
        && Directory.Exists(Path.Combine(stagingDirectory, "wwwroot"));

}
