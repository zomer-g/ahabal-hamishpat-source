using System.Security.Cryptography;
using System.Text;

namespace Ahabal.Core.Claude;

/// <summary>
/// The "ahabal-case" skill for Claude, shipped inside this application and installed from it.
/// </summary>
/// <remarks>
/// The skill teaches Claude where the archive is and how to read a case through its plain
/// index (תיק.md, case.json — see CaseReadableCopy) without opening every document. Its source
/// is <c>skills/ahabal-case</c> in the repository; the build embeds it, so it arrives with every
/// update through the signed channel and needs no download of its own.
///
/// Installed only when the lawyer presses the button, into the folder Claude reads skills from
/// (<c>%USERPROFILE%\.claude\skills\ahabal-case</c>). From then on every launch compares the
/// installed copy with the embedded one by content, and replaces it when they differ — so a
/// release that changes the skill updates it, and one that does not leaves the files alone.
///
/// A folder of that name this application did not write is never touched: it carries no stamp,
/// and someone's own skill is not ours to overwrite.
/// </remarks>
public static class ClaudeSkill
{
    public const string Name = "ahabal-case";

    /// <summary>The file that marks a folder as installed by this application, and with what.</summary>
    public const string StampFile = ".ahabal-skill";

    private const string ResourcePrefix = "skill/" + Name + "/";

    public enum State
    {
        /// <summary>No folder of that name.</summary>
        NotInstalled,

        /// <summary>Installed by this application, identical to the one inside it.</summary>
        UpToDate,

        /// <summary>Installed by this application, from an older version of it.</summary>
        Outdated,

        /// <summary>A folder of that name that this application did not write.</summary>
        NotOurs,
    }

    public sealed record Status(State State, string Path, string? InstalledHash, string CurrentHash);

    /// <summary>Where Claude reads personal skills from.</summary>
    public static string DefaultTarget =>
        System.IO.Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".claude", "skills", Name);

    /// <summary>The skill's files as embedded, by their path inside the skill folder.</summary>
    public static IReadOnlyDictionary<string, byte[]> Files()
    {
        var assembly = typeof(ClaudeSkill).Assembly;
        var files = new SortedDictionary<string, byte[]>(StringComparer.Ordinal);

        foreach (var resource in assembly.GetManifestResourceNames())
        {
            var normalised = resource.Replace('\\', '/');
            if (!normalised.StartsWith(ResourcePrefix, StringComparison.Ordinal)) continue;

            using var stream = assembly.GetManifestResourceStream(resource)!;
            using var buffer = new MemoryStream();
            stream.CopyTo(buffer);
            files[normalised[ResourcePrefix.Length..]] = buffer.ToArray();
        }

        return files;
    }

    /// <summary>A fingerprint of the embedded skill: every file's path and bytes.</summary>
    public static string ContentHash()
    {
        using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        foreach (var (path, bytes) in Files())
        {
            sha.AppendData(Encoding.UTF8.GetBytes(path + "\n"));
            sha.AppendData(bytes);
        }

        return Convert.ToHexStringLower(sha.GetHashAndReset());
    }

    public static Status Check(string? target = null)
    {
        target ??= DefaultTarget;
        var current = ContentHash();

        if (!Directory.Exists(target)) return new Status(State.NotInstalled, target, null, current);

        var stamp = System.IO.Path.Combine(target, StampFile);
        if (!File.Exists(stamp)) return new Status(State.NotOurs, target, null, current);

        var installed = File.ReadAllText(stamp).Trim();
        return new Status(installed == current ? State.UpToDate : State.Outdated, target, installed, current);
    }

    /// <summary>Installs, or replaces an installation of ours. Refuses a folder that is not ours.</summary>
    public static Status Install(string? target = null)
    {
        target ??= DefaultTarget;
        var status = Check(target);

        if (status.State == State.NotOurs)
        {
            throw new InvalidOperationException(
                $"בתיקייה {target} יש כבר סקיל בשם {Name} שלא הותקן מאהבל המשפט, והוא לא יוחלף. " +
                "העבירו אותו למקום אחר ונסו שוב.");
        }

        var files = Files();
        if (files.Count == 0) throw new InvalidOperationException("הסקיל אינו ארוז בגרסה הזו של התוכנה.");

        // Written whole beside the target, then swapped in: Claude never reads half a skill.
        var parent = System.IO.Path.GetDirectoryName(target)!;
        Directory.CreateDirectory(parent);
        var staging = target + ".installing";
        if (Directory.Exists(staging)) Directory.Delete(staging, recursive: true);

        foreach (var (path, bytes) in files)
        {
            var file = System.IO.Path.Combine(staging, path.Replace('/', System.IO.Path.DirectorySeparatorChar));
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(file)!);
            File.WriteAllBytes(file, bytes);
        }

        File.WriteAllText(System.IO.Path.Combine(staging, StampFile), status.CurrentHash);

        if (Directory.Exists(target)) Directory.Delete(target, recursive: true);
        Directory.Move(staging, target);

        return Check(target);
    }

    /// <summary>Replaces an installed copy of ours that differs from the embedded one. Nothing else.</summary>
    /// <returns>True when it was replaced.</returns>
    public static bool UpdateIfInstalled(string? target = null)
    {
        if (Check(target).State != State.Outdated) return false;
        Install(target);
        return true;
    }

    /// <summary>Removes an installation of ours. A folder that is not ours is refused.</summary>
    public static void Remove(string? target = null)
    {
        target ??= DefaultTarget;
        var status = Check(target);

        if (status.State == State.NotOurs)
            throw new InvalidOperationException($"הסקיל בתיקייה {target} לא הותקן מאהבל המשפט, והוא לא יוסר.");

        if (status.State != State.NotInstalled) Directory.Delete(target, recursive: true);
    }
}
