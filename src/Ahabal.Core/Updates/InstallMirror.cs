namespace Ahabal.Core.Updates;

/// <summary>
/// Copying an unpacked version over an installation.
/// </summary>
/// <remarks>
/// Its own file, with nothing but the file system under it, because it is compiled twice: into
/// the application, and into the small update helper that does this as an administrator
/// (src/Ahabal.Updater). See <see cref="ElevatedUpdate"/>.
/// </remarks>
public static class InstallMirror
{
    /// <summary>
    /// The subtrees the package owns completely, and may therefore delete from.
    /// </summary>
    /// <remarks>
    /// The rule is mirror-inside, add-at-the-root, and it is not squeamishness. The web
    /// bundles are named by a hash of their contents, so every release brings new file names
    /// and leaves the previous ones behind — a folder that accumulates orphans, and worse, a
    /// folder in which nothing but <c>index.html</c> says which bundle is the live one. That
    /// is a diagnosis-wrecking state and it is why these directories are mirrored.
    ///
    /// The install root is not, because this program does not know everything that is in it.
    /// A README from an older install, a shortcut, something the lawyer put there — none of
    /// it is ours to remove on the strength of not recognising it.
    /// </remarks>
    private static readonly string[] MirroredSubtrees = ["wwwroot", "fixtures"];

    /// <summary>
    /// Copies the package over the installation: everything replaced, subtrees mirrored.
    /// </summary>
    /// <remarks>
    /// Separated from the process handling above so it can be tested with two ordinary
    /// directories, which is the half where a wrong rule shows up as a missing file rather
    /// than as an exception.
    /// </remarks>
    public static void Mirror(string source, string destination)
    {
        Directory.CreateDirectory(destination);

        foreach (var file in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories))
        {
            var relative = Path.GetRelativePath(source, file);
            var target = Path.Combine(destination, relative);

            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            CopyWithRetry(file, target);
        }

        foreach (var subtree in MirroredSubtrees)
        {
            var packaged = Path.Combine(source, subtree);
            var installed = Path.Combine(destination, subtree);

            if (!Directory.Exists(packaged) || !Directory.Exists(installed)) continue;

            var kept = Directory
                .EnumerateFiles(packaged, "*", SearchOption.AllDirectories)
                .Select(f => Path.GetRelativePath(packaged, f))
                .ToHashSet(StringComparer.OrdinalIgnoreCase);

            foreach (var file in Directory.EnumerateFiles(installed, "*", SearchOption.AllDirectories))
            {
                if (!kept.Contains(Path.GetRelativePath(installed, file))) TryDelete(file);
            }
        }
    }

    /// <summary>
    /// Copies a file, giving up handles time to be released.
    /// </summary>
    /// <remarks>
    /// The process that handed over has exited, but a file it had open is not necessarily
    /// closed the instant it does — and a virus scanner reading a freshly written 75MB
    /// executable holds it for a moment as a matter of course. Both look identical to a
    /// single failed copy, and both are gone a second later.
    /// </remarks>
    private static void CopyWithRetry(string source, string target)
    {
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                File.Copy(source, target, overwrite: true);
                return;
            }
            catch (IOException) when (attempt < 5)
            {
                Thread.Sleep(300 * (attempt + 1));
            }
            catch (UnauthorizedAccessException) when (attempt < 5)
            {
                // The archive marks its documents read-only on purpose; a file in the
                // install directory carrying that attribute is the same shape of problem.
                TryClearReadOnly(target);
                Thread.Sleep(300 * (attempt + 1));
            }
        }
    }

    private static void TryClearReadOnly(string path)
    {
        try
        {
            if (File.Exists(path)) File.SetAttributes(path, FileAttributes.Normal);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    private static void TryDelete(string path)
    {
        try
        {
            TryClearReadOnly(path);
            File.Delete(path);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }
}
