namespace Ahabal.Core.Storage;

/// <summary>
/// A name that arrived from outside asked to become part of a path, and was not a single,
/// ordinary folder or file name.
/// </summary>
/// <remarks>
/// An <see cref="ArgumentException"/>, so a caller that does not expect it still fails rather
/// than goes on. The API answers it with 400.
/// </remarks>
public sealed class UnsafePathException(string message) : ArgumentException(message);

/// <summary>
/// The one way a name from outside — a storage key or draft id from a URL, a file name from a
/// filing or an upload — becomes part of a path on disk.
/// </summary>
/// <remarks>
/// <para>
/// Refused, not cleaned. The previous approach stripped the characters Windows forbids in a
/// name, and "..", which is made only of allowed characters, survived it: <c>DELETE
/// /api/cases/..:/archive</c> lost its colon on the way in, became "..", and deleted the
/// folder above the archive, which is everything this application keeps. A name that has
/// to be repaired before it can be used was not the name of anything we wrote, and the
/// honest answer to it is no. See docs/SECURITY-AUDIT.md, S3 and S4.
/// </para>
/// <para>
/// Two checks, because either alone has failed somewhere. <see cref="Segment"/> says the
/// name is one ordinary component. <see cref="Within"/> resolves the full path and says it is
/// still inside the folder it was meant for, which is what catches whatever the first check
/// did not think of.
/// </para>
/// <para>
/// The forbidden set is Windows', spelled out, rather than <c>Path.GetInvalidFileNameChars</c>:
/// on the machine running the tests that set is two characters long, and a check that only
/// holds on the platform nobody tests on is not a check.
/// </para>
/// </remarks>
public static class SafePath
{
    private const int MaxSegmentLength = 200;

    private static readonly char[] Forbidden = ['<', '>', ':', '"', '/', '\\', '|', '?', '*'];

    private static readonly HashSet<string> DeviceNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL",
        "COM0", "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT0", "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9",
    };

    /// <summary>Whether <paramref name="name"/> is a single, ordinary file or folder name.</summary>
    public static bool IsSafeSegment(string? name)
    {
        if (string.IsNullOrEmpty(name) || name.Length > MaxSegmentLength) return false;
        if (name is "." or "..") return false;

        // Windows drops a trailing dot or space when it opens a path, so "x." names "x" and
        // "..." names "." — a name that means something other than what it says.
        if (name[^1] is '.' or ' ' || name[0] == ' ') return false;

        foreach (var c in name)
        {
            if (c < 32 || Array.IndexOf(Forbidden, c) >= 0) return false;
        }

        // "NUL.txt" is the null device as much as "NUL" is.
        var stem = name.Split('.')[0].TrimEnd(' ');
        return !DeviceNames.Contains(stem);
    }

    /// <summary>Returns <paramref name="name"/> unchanged, or refuses it.</summary>
    /// <exception cref="UnsafePathException">It is not a single ordinary name.</exception>
    public static string Segment(string? name) =>
        IsSafeSegment(name) ? name! : throw new UnsafePathException("השם אינו שם תקין של קובץ או תיקייה.");

    /// <summary>
    /// <paramref name="root"/> joined with <paramref name="segments"/>, each of which must be a
    /// single ordinary name, and the result resolved and confirmed to be inside the root.
    /// </summary>
    /// <exception cref="UnsafePathException">A segment is not a plain name, or the result
    /// lands outside the root.</exception>
    public static string Within(string root, params string[] segments)
    {
        ArgumentException.ThrowIfNullOrEmpty(root);

        var fullRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        var combined = fullRoot;
        foreach (var segment in segments) combined = Path.Combine(combined, Segment(segment));

        var full = Path.GetFullPath(combined);
        if (segments.Length > 0
            && !full.StartsWith(fullRoot + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
        {
            throw new UnsafePathException("הנתיב יוצא מהתיקייה שהוא שייך אליה.");
        }

        return full;
    }

    /// <summary>
    /// A file name from outside — an upload, a filing — reduced to something that can be
    /// written inside a folder: the last component only, the forbidden characters dropped,
    /// and a fallback when nothing ordinary is left.
    /// </summary>
    /// <remarks>
    /// For names that are shown back to a person and so are worth keeping close to what they
    /// typed. The result is still put through <see cref="Within"/> before anything is
    /// written with it.
    /// </remarks>
    public static string CleanFileName(string? name, string fallback)
    {
        var last = (name ?? "").Replace('\\', '/');
        last = last[(last.LastIndexOf('/') + 1)..];

        var cleaned = new string([.. last.Where(c => c >= 32 && Array.IndexOf(Forbidden, c) < 0)]).Trim().TrimEnd('.');
        if (cleaned.Length > MaxSegmentLength)
        {
            var extension = Path.GetExtension(cleaned);
            cleaned = cleaned[..(MaxSegmentLength - extension.Length)] + extension;
        }

        return IsSafeSegment(cleaned) ? cleaned : fallback;
    }
}
