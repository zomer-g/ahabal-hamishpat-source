namespace Ahabal.Core.Storage;

/// <summary>
/// Where the app keeps its data.
///
/// LocalApplicationData, deliberately not Roaming: the cache holds court documents, which
/// are privileged client material. Roaming would sync them to a domain profile or to
/// OneDrive, putting confidential files somewhere the lawyer never chose to put them.
/// </summary>
public static class AppPaths
{
    /// <summary>The location every installation falls back to, and where the pointer lives.</summary>
    public static string DefaultRoot { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Ahabal");

    /// <summary>
    /// The one file that says where the data actually is.
    /// </summary>
    /// <remarks>
    /// At the default location and never anywhere else, because it is the fixed point the
    /// lookup starts from — a pointer that moved with the thing it points at would point at
    /// nothing. It holds a path and nothing else, so it is not privileged material even
    /// though everything it leads to is.
    ///
    /// Local rather than roaming, like the data itself: a synced pointer would send one
    /// machine looking for an archive that only exists on another.
    /// </remarks>
    public static string LocationFile { get; } = Path.Combine(DefaultRoot, "location.txt");

    /// <summary>
    /// The data directory.
    /// </summary>
    /// <remarks>
    /// Resolved once, in this order: the <c>AHABAL_DATA_ROOT</c> environment variable, then
    /// the pointer file, then the default.
    ///
    /// The environment override exists because the test suite had none, and so ran against
    /// the lawyer's real archive: a test that added a tracked case added it to their case
    /// list, and one that wrote a nickname overwrote theirs. Tests that read live data are
    /// merely flaky; tests that write it are a hazard, and this application's data is a
    /// court file.
    ///
    /// The pointer file exists because the archive is the lawyer's own material and can be
    /// large, and where it lives is their decision — an encrypted volume, a drive with room
    /// on it, somewhere their backup already covers. Crucially it is **not derived from
    /// where the executable happens to sit**: an application run out of the Downloads folder
    /// must not keep a court archive in the Downloads folder.
    /// </remarks>
    public static string Root { get; } = ResolveRoot();

    private static string ResolveRoot()
    {
        if (Environment.GetEnvironmentVariable("AHABAL_DATA_ROOT") is { Length: > 0 } overridden)
        {
            return overridden;
        }

        try
        {
            if (File.Exists(LocationFile))
            {
                var chosen = File.ReadAllText(LocationFile).Trim();

                // Checked rather than trusted. A pointer to a disconnected drive or a
                // deleted folder would otherwise take the whole application down at startup,
                // for a reason no screen could explain — the screens live in the data
                // directory's absence. Falling back keeps the application openable, and the
                // settings screen reports which location is in force.
                if (chosen.Length > 0 && Path.IsPathFullyQualified(chosen)) return chosen;
            }
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }

        return DefaultRoot;
    }

    /// <summary>Whether the data is where it would be if nobody had chosen.</summary>
    public static bool IsDefaultRoot =>
        string.Equals(
            Path.TrimEndingDirectorySeparator(Root),
            Path.TrimEndingDirectorySeparator(DefaultRoot),
            StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Records where the data should live from the next launch onwards.
    /// </summary>
    /// <remarks>
    /// Takes effect on restart, and says so on screen rather than pretending otherwise:
    /// <see cref="Root"/> is resolved once and handed to a case store, an archive, a log and
    /// a browser profile that are all already open on it.
    ///
    /// It deliberately does not move existing data. Moving this directory is a known trap —
    /// the archive marks its documents read-only on purpose, so a move transfers what it can
    /// and leaves the rest behind, including <c>settings.json</c>. A half-moved court
    /// archive is worse than one that stayed put, so the choice is offered where there is
    /// nothing to move yet, and anything already collected is named on screen.
    /// </remarks>
    /// <returns>Null on success; the reason it could not be written otherwise.</returns>
    public static string? SetRoot(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path))
        {
            return "יש לציין נתיב מלא, למשל D:\\Ahabal.";
        }

        try
        {
            // Created now, not at the next launch. A path that cannot be created — a drive
            // that is not there, a folder the account cannot write — has to fail here, while
            // there is a screen to say so, rather than at a startup that would silently fall
            // back to the default and look like the choice was ignored.
            Directory.CreateDirectory(path);

            var probe = Path.Combine(path, ".ahabal-write-test");
            File.WriteAllText(probe, "");
            File.Delete(probe);

            Directory.CreateDirectory(DefaultRoot);

            if (string.Equals(
                    Path.TrimEndingDirectorySeparator(path),
                    Path.TrimEndingDirectorySeparator(DefaultRoot),
                    StringComparison.OrdinalIgnoreCase))
            {
                // Back to the default is the absence of a pointer, not a pointer to the
                // default — otherwise a later change to where the default is would be
                // silently overridden by a file nobody remembers writing.
                if (File.Exists(LocationFile)) File.Delete(LocationFile);
                return null;
            }

            File.WriteAllText(LocationFile, path);
            return null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return $"לא ניתן לכתוב ל־{path}: {ex.Message}";
        }
    }

    public static string SettingsFile => Path.Combine(Root, "settings.json");
    public static string CasesFile => Path.Combine(Root, "cases.json");

    /// <summary>
    /// The cases followed through the public record, with no standing in them.
    ///
    /// A file of its own rather than a column in cases.json: the two lists behave differently
    /// everywhere that matters — one is read with a certificate and an identity, the other
    /// with neither — and the sync path assumes a card for everything it finds in the first.
    /// </summary>
    public static string WatchedFile => Path.Combine(Root, "watched.json");
    public static string DocumentsDirectory => Path.Combine(Root, "documents");
    public static string CacheDirectory => Path.Combine(Root, "cache");
    public static string LogDirectory => Path.Combine(Root, "logs");
    public static string AuditDirectory => Path.Combine(Root, "audit");
    public static string WebViewDirectory => Path.Combine(Root, "WebView2");

    /// <summary>
    /// Where a downloaded application update is kept until it is applied.
    ///
    /// Under the data root rather than beside the installed program, and deliberately: the
    /// program directory is the thing being replaced, so a staged copy living inside it
    /// would be the one file the replacement cannot safely walk over. It also means an
    /// update in flight survives an install done by hand.
    ///
    /// Under the *default* root, though, and not under a root the lawyer moved. A staged
    /// version is an executable that the next launch runs, on the word of a state file beside
    /// it. In the profile, only this account can change it. On a folder the lawyer chose —
    /// <c>D:\Ahabal</c>, say — it inherits that drive's permissions, and a second drive usually
    /// lets every local account write: anyone else on the machine could replace the staged
    /// executable and have it run as the lawyer, with the card. The archive can live anywhere;
    /// the code that runs cannot. docs/SECURITY-AUDIT.md, S10.
    ///
    /// The test override still moves it, so a test never touches a real installation's updates.
    /// </summary>
    public static string UpdatesDirectory => Path.Combine(
        Environment.GetEnvironmentVariable("AHABAL_DATA_ROOT") is { Length: > 0 } ? Root : DefaultRoot,
        "updates");

    /// <summary>
    /// Where every anonymous look at the public site is written down.
    ///
    /// The same obligation the update channel carries, for the same reason. This application
    /// reaches נט המשפט when it is asked to; a watch on a public case is the second thing
    /// that goes out on a timer, at moments when nobody is watching the screen. So it owes
    /// both halves of the same debt: a banner while the request is open, and a plain text
    /// line that survives whether or not anyone saw it.
    /// </summary>
    public static string PublicDirectory => Path.Combine(Root, "public");

    public static void EnsureCreated()
    {
        foreach (var dir in new[]
                 {
                     Root, DocumentsDirectory, CacheDirectory,
                     LogDirectory, AuditDirectory, WebViewDirectory, UpdatesDirectory,
                     PublicDirectory,
                 })
        {
            Directory.CreateDirectory(dir);
        }
    }
}
