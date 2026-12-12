using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;

namespace Ahabal.Core.Updates;

/// <summary>
/// Installing an update into a folder only an administrator may write — Program Files.
/// </summary>
/// <remarks>
/// The ordinary update (<c>UpdateApplier</c>) runs the *new* build out of the staging
/// folder and lets it copy itself into place. That is fine while the install folder belongs to
/// the user, and wrong the moment it needs an administrator: the staging folder is in the
/// user's profile, writable by anything running as the user, and elevating an executable from
/// there hands administrator rights to whatever replaced it between the download's check and
/// the approval window. That is the textbook way out of a user account.
///
/// So what is elevated here is the *installed* executable — the one in Program Files, which
/// nothing below an administrator could have changed — and it trusts nothing it is handed. It
/// copies the package into the install folder first, where the user cannot reach it, and only
/// then checks the signed manifest and the package's digest against that copy, exactly as the
/// download did. Only a package that passes both is unpacked. The arguments, the staging folder
/// and everything in it are treated as hostile input, because to this process they are.
///
/// The elevated process does the file work and nothing else: no data directory (which, when an
/// administrator's credentials were typed in for a standard user, would be the administrator's
/// and not the lawyer's), no log, no window, no network. The process that asked for it waits,
/// records the outcome in the lawyer's own state file, and starts the new version *without*
/// administrator rights — a court archive and a WebView2 profile written by an elevated process
/// would belong to the wrong account.
/// </remarks>
public static class ElevatedUpdate
{
    /// <summary>The flag that makes a launch of the installed executable this install.</summary>
    public const string Flag = "--apply-update-elevated";

    /// <summary>Tells a fresh launch to wait for the process that started it to exit.</summary>
    /// <remarks>
    /// The integration listener is on a fixed port, and two instances fight over it. The
    /// version that has just been installed must not start while the old one is still closing.
    /// </remarks>
    public const string AfterFlag = "--after";

    /// <summary>The application's executable, in the install folder and in every package.</summary>
    public const string InstalledExecutableName = "AhabalHaMishpat.exe";

    /// <summary>
    /// The update helper: a small native executable beside the application that does this step
    /// and nothing else, and is the only thing an update ever asks to run as administrator.
    /// </summary>
    /// <remarks>
    /// The application itself is a .NET single-file bundle, and such a bundle takes part of its
    /// start-up from places the user controls: native libraries it extracts to the user's
    /// temporary folder and loads from there, and runtime switches read from the environment
    /// (<c>DOTNET_STARTUP_HOOKS</c>, <c>CORECLR_PROFILER_PATH</c>) that load code before
    /// <c>Main</c>. Elevated, either one runs whatever the user — or malware running as the
    /// user — put there, as administrator, before a single check below has run.
    /// docs/SECURITY-AUDIT.md, S2. The helper is compiled ahead of time to native code: there
    /// is no runtime to configure, nothing extracted, and nothing loaded that is not in Program
    /// Files.
    /// </remarks>
    public const string HelperExecutableName = "AhabalUpdater.exe";

    /// <summary>The names of the files the download leaves for this step, under the updates folder.</summary>
    public const string PackageFileName = "staged.zip";
    public const string ManifestFileName = "staged-manifest.json";
    public const string SignatureFileName = "staged-manifest.json.sig";

    private const string WorkFolderName = ".update";
    private const string WorkPackageName = ".update.zip";

    /// <summary>Largest package accepted, the same ceiling the manifest itself enforces.</summary>
    private const long MaxPackageBytes = 400L * 1024 * 1024;

    private const int ErrorCancelled = 1223;

    /// <summary>What an exit code from the elevated process means, in words for the settings screen.</summary>
    public static string Describe(int exitCode) => exitCode switch
    {
        0 => "הגרסה החדשה הותקנה.",
        2 => "קובצי העדכון לא נמצאו במקום שבו הורדו.",
        3 => "החתימה על קובץ הגרסה לא אומתה, ולכן העדכון לא הותקן.",
        4 => "החבילה אינה תואמת לטביעת האצבע החתומה, ולכן העדכון לא הותקן.",
        5 => "הגרסה בחבילה אינה חדשה מזו המותקנת.",
        6 => "החבילה אינה מכילה תוכנית להרצה.",
        7 => "החלפת הקבצים בתיקיית ההתקנה נכשלה. הגרסה הקודמת נשארה במקומה.",
        8 => "הגרסה החדשה אינה חתומה בידי מי שחתם על הגרסה המותקנת, ולכן העדכון לא הותקן.",
        _ => $"ההתקנה נכשלה (קוד {exitCode}).",
    };

    /// <summary>
    /// Whether this folder can be written without an administrator.
    /// </summary>
    /// <remarks>
    /// Asked of the file system by trying, not inferred from the path. Program Files is the
    /// usual answer, but a lawyer's IT department may have locked some other folder down, and
    /// a folder under Program Files may have been opened up — only a write says which.
    /// </remarks>
    public static bool NeedsElevation(string directory)
    {
        var probe = Path.Combine(directory, $".write-test-{Guid.NewGuid():N}");
        try
        {
            using (File.Create(probe, 1, FileOptions.DeleteOnClose))
            {
            }
            return false;
        }
        catch (UnauthorizedAccessException)
        {
            return true;
        }
        catch (IOException)
        {
            // Not a permissions answer: a full disk, a locked folder. The ordinary path will
            // report the real failure in words, which an approval window would not.
            return false;
        }
    }

    /// <summary>
    /// Keeps what the elevated step needs to verify the package for itself.
    /// </summary>
    /// <remarks>
    /// Called by the download, after it has verified all three. They are kept rather than the
    /// verdict, because a verdict written to the user's folder is something anything running
    /// as the user could write too.
    /// </remarks>
    public static void KeepForVerification(
        string updatesDirectory, string downloadedPackage, byte[] manifestBytes, string signature)
    {
        var package = Path.Combine(updatesDirectory, PackageFileName);
        if (File.Exists(package)) File.Delete(package);
        File.Move(downloadedPackage, package);

        File.WriteAllBytes(Path.Combine(updatesDirectory, ManifestFileName), manifestBytes);
        File.WriteAllText(Path.Combine(updatesDirectory, SignatureFileName), signature);
    }

    /// <summary>Removes what <see cref="KeepForVerification"/> kept. Best effort.</summary>
    public static void Discard(string updatesDirectory)
    {
        foreach (var name in new[] { PackageFileName, ManifestFileName, SignatureFileName })
        {
            try
            {
                File.Delete(Path.Combine(updatesDirectory, name));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
            }
        }
    }

    /// <summary>
    /// Asks Windows for administrator approval and installs, from the process that is running.
    /// </summary>
    /// <param name="installDirectory">The folder being updated.</param>
    /// <param name="updatesDirectory">Where the download kept the package and its manifest.</param>
    /// <returns>The elevated process's exit code, or <see cref="ErrorCancelled"/> when the approval was declined.</returns>
    public static int RequestElevated(string installDirectory, string updatesDirectory)
    {
        // The helper when the installation has one, which every installation from 0.7.0 on
        // does. The application itself only for an installation older than that, which is
        // updated once this way and from then on has the helper.
        var helper = Path.Combine(installDirectory, HelperExecutableName);
        var executable = File.Exists(helper)
            ? helper
            : Path.Combine(installDirectory, InstalledExecutableName);

        try
        {
            using var process = Process.Start(new ProcessStartInfo(executable)
            {
                Arguments = $"{Flag} \"{installDirectory}\" \"{updatesDirectory}\"",
                WorkingDirectory = installDirectory,
                // Runas needs the shell: it is the shell, not CreateProcess, that shows the
                // approval window.
                UseShellExecute = true,
                Verb = "runas",
            });

            if (process is null) return -1;
            process.WaitForExit();
            return process.ExitCode;
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == ErrorCancelled)
        {
            return ErrorCancelled;
        }
    }

    /// <summary>Whether an exit code from <see cref="RequestElevated"/> means the approval was declined.</summary>
    public static bool WasDeclined(int exitCode) => exitCode == ErrorCancelled;

    /// <summary>
    /// The install itself, running elevated as the installed executable.
    /// </summary>
    /// <returns>A process exit code; see <see cref="Describe"/>.</returns>
    public static int Run(string[] args)
    {
        var currentVersion = typeof(ElevatedUpdate).Assembly.GetName().Version is { } v
            ? ReleaseManifest.Normalise(v)
            : new System.Version(0, 0, 0, 0);

        if (args.Length < 3) return 2;

        var installDirectory = Path.TrimEndingDirectorySeparator(Path.GetFullPath(args[1]));
        var updatesDirectory = Path.GetFullPath(args[2]);

        // Only the folder this executable is installed in. An elevated process told to write
        // somewhere else is being used to write somewhere else.
        var here = Path.TrimEndingDirectorySeparator(Path.GetFullPath(AppContext.BaseDirectory));
        if (!string.Equals(installDirectory, here, StringComparison.OrdinalIgnoreCase)) return 2;

        var work = Path.Combine(installDirectory, WorkFolderName);
        var workPackage = Path.Combine(installDirectory, WorkPackageName);

        try
        {
            var manifestPath = Path.Combine(updatesDirectory, ManifestFileName);
            var signaturePath = Path.Combine(updatesDirectory, SignatureFileName);
            var packagePath = Path.Combine(updatesDirectory, PackageFileName);

            if (!File.Exists(manifestPath) || !File.Exists(signaturePath) || !File.Exists(packagePath))
            {
                return 2;
            }

            // Read once, into this process, and only then judged. Checking a file in the
            // user's folder and then reading it again would let it change in between.
            var manifestBytes = ReadBounded(manifestPath, 64 * 1024);
            var signature = System.Text.Encoding.ASCII.GetString(ReadBounded(signaturePath, 4 * 1024));

            if (!ManifestSignature.Verify(manifestBytes, signature).Verified) return 3;
            if (!ReleaseManifest.TryParse(manifestBytes, out var manifest, out _)) return 3;
            if (manifest.ParsedVersion is not { } offered || offered <= currentVersion) return 5;

            // The package is copied to where only an administrator can write, and the copy is
            // what gets checked and unpacked.
            if (File.Exists(workPackage)) File.Delete(workPackage);
            CopyBounded(packagePath, workPackage, Math.Min(manifest.Package.SizeBytes, MaxPackageBytes));

            string digest;
            using (var stream = File.OpenRead(workPackage))
            {
                digest = Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();
            }

            if (!CryptographicOperations.FixedTimeEquals(
                    System.Text.Encoding.ASCII.GetBytes(digest),
                    System.Text.Encoding.ASCII.GetBytes(manifest.Package.Sha256)))
            {
                return 4;
            }

            PackageArchive.Unpack(workPackage, work);
            if (!PackageArchive.LooksInstallable(work, InstalledExecutableName)) return 6;
            if (!KeepsTheSigner(installDirectory, work)) return 8;

            return Replace(work, installDirectory) ? 0 : 7;
        }
        catch (InvalidDataException)
        {
            return 6;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return 7;
        }
        finally
        {
            TryDeleteDirectory(work);
            TryDelete(workPackage);
        }
    }

    /// <summary>
    /// Whether the unpacked executables are signed by whoever signed the installed application.
    /// </summary>
    /// <remarks>
    /// The installed application is the reference, not this process: it is in the install folder,
    /// which only an administrator can write, and an installation from before 0.7.0 runs this
    /// step as the application itself. Both executables in the package are checked, because both
    /// will run, and the helper runs as administrator. See <see cref="AuthenticodeSigner"/>.
    /// </remarks>
    internal static bool KeepsTheSigner(string installDirectory, string unpacked)
    {
        var installed = AuthenticodeSigner.Of(Path.Combine(installDirectory, InstalledExecutableName));
        if (installed is null) return true;

        foreach (var name in new[] { InstalledExecutableName, HelperExecutableName })
        {
            var offered = Path.Combine(unpacked, name);
            if (name == HelperExecutableName && !File.Exists(offered)) continue;
            if (!AuthenticodeSigner.Continues(installed, AuthenticodeSigner.Of(offered))) return false;
        }

        return true;
    }

#if !AHABAL_UPDATER
    /// <summary>
    /// Loads now every assembly this code could still need, while the executable is where the
    /// runtime expects it.
    /// </summary>
    /// <remarks>
    /// The executable is a single-file bundle, and the runtime loads the assemblies inside it
    /// lazily, by the bundle's path. Once <see cref="Replace"/> has renamed the executable aside,
    /// the first assembly not yet loaded can no longer be found: in 0.6.0 that was System.Linq,
    /// on the first line of <c>UpdateApplier.Mirror</c>, and every update into Program
    /// Files ended in "החלפת הקבצים נכשלה" with nothing copied. Loaded up front, an assembly is in
    /// memory whole and the file is not read again.
    ///
    /// The whole closure of this assembly's references rather than a list of what Replace
    /// happens to use today: a list is right until the next edit adds a type from somewhere new,
    /// and the failure shows only in an installed, elevated update.
    /// </remarks>
    public static void LoadDependencies()
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var pending = new Stack<System.Reflection.Assembly>();
        pending.Push(typeof(ElevatedUpdate).Assembly);

        while (pending.Count > 0)
        {
            foreach (var reference in pending.Pop().GetReferencedAssemblies())
            {
                if (reference.Name is not { } name || !seen.Add(name)) continue;

                try
                {
                    pending.Push(System.Reflection.Assembly.Load(reference));
                }
                catch (Exception ex) when (ex is IOException or BadImageFormatException)
                {
                    // Referenced but not shipped (a facade nothing calls into). Nothing here
                    // can use it either, before or after the rename.
                }
            }
        }
    }
#endif

    /// <summary>
    /// Puts the unpacked version over the installed one, the executable last to move and first
    /// to be put back.
    /// </summary>
    /// <remarks>
    /// The installed executable is running — this process is it, and so is the one waiting for
    /// it — so it is renamed aside rather than overwritten, which Windows allows. The renamed
    /// file cannot be deleted while either process runs, so it is left for Windows to remove at
    /// the next restart. Renaming it takes it away from the runtime too, which is why
    /// <see cref="LoadDependencies"/> runs first.
    /// </remarks>
    private static bool Replace(string unpacked, string installDirectory)
    {
        // Only where there is a runtime that loads assemblies lazily. The helper is native,
        // and has none.
#if !AHABAL_UPDATER
        LoadDependencies();
#endif

        // Everything in the install folder that is running right now and that the package
        // brings a new copy of: the application (the process that asked for this is it), and
        // the helper when this is the helper. A running executable can be renamed but not
        // overwritten.
        var running = new List<string> { InstalledExecutableName };
        if (Environment.ProcessPath is { } self
            && string.Equals(Path.GetDirectoryName(Path.GetFullPath(self)), installDirectory, StringComparison.OrdinalIgnoreCase)
            && !running.Contains(Path.GetFileName(self), StringComparer.OrdinalIgnoreCase))
        {
            running.Add(Path.GetFileName(self));
        }

        var displacedFiles = new List<(string Installed, string Displaced)>();
        foreach (var name in running)
        {
            var installed = Path.Combine(installDirectory, name);
            if (!File.Exists(installed) || !File.Exists(Path.Combine(unpacked, name))) continue;

            var displaced = installed + ".old";
            if (File.Exists(displaced))
            {
                try
                {
                    File.Delete(displaced);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    displaced = $"{installed}.{Guid.NewGuid():N}.old";
                }
            }

            File.Move(installed, displaced);
            displacedFiles.Add((installed, displaced));
        }

        void PutBack()
        {
            foreach (var (installed, displaced) in displacedFiles)
            {
                if (!File.Exists(installed) && File.Exists(displaced)) File.Move(displaced, installed);
            }
        }

        try
        {
            InstallMirror.Mirror(unpacked, installDirectory);
        }
        catch
        {
            PutBack();
            throw;
        }

        if (!File.Exists(Path.Combine(installDirectory, InstalledExecutableName)))
        {
            PutBack();
            return false;
        }

        foreach (var (_, displaced) in displacedFiles) MoveFileEx(displaced, null, MoveFileDelayUntilReboot);
        return true;
    }

    /// <summary>
    /// Waits for the process named by <see cref="AfterFlag"/>, when this launch was given one.
    /// </summary>
    public static void WaitForPredecessor(string[] args, TimeSpan limit)
    {
        var at = Array.IndexOf(args, AfterFlag);
        if (at < 0 || at + 1 >= args.Length || !int.TryParse(args[at + 1], out var pid)) return;

        try
        {
            using var process = Process.GetProcessById(pid);
            process.WaitForExit(limit);
        }
        catch (ArgumentException)
        {
            // Already gone.
        }
        catch (InvalidOperationException)
        {
        }
    }

    private static byte[] ReadBounded(string path, int limit)
    {
        using var stream = File.OpenRead(path);
        if (stream.Length > limit) throw new IOException("קובץ הגרסה גדול מהצפוי.");
        var buffer = new byte[stream.Length];
        stream.ReadExactly(buffer);
        return buffer;
    }

    private static void CopyBounded(string source, string destination, long limit)
    {
        using var input = File.OpenRead(source);
        if (input.Length > limit) throw new IOException("החבילה גדולה ממה שהוצהר.");
        using var output = File.Create(destination);
        input.CopyTo(output);
    }

    private static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path)) File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    private static void TryDeleteDirectory(string path)
    {
        try
        {
            if (Directory.Exists(path)) Directory.Delete(path, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    private const int MoveFileDelayUntilReboot = 0x4;

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool MoveFileEx(string existing, string? replacement, int flags);
}
