using System.Diagnostics;

using Ahabal.Core.Storage;

namespace Ahabal.Core.Updates;

/// <summary>
/// Putting a staged version in place of the installed one.
/// </summary>
/// <remarks>
/// Windows will not let a running executable be overwritten, so an application cannot
/// replace itself from inside. The usual answer is a second, separate updater program; this
/// uses the *new build itself* instead, run out of the staging folder with
/// <see cref="Flag"/>. That folder is not the folder being replaced, so nothing in it is
/// locked, and it needs no second executable to sign, ship and keep in step.
///
/// The sequence, and why each step is where it is:
///
///   1. The installed application starts, finds a staged version, and launches the staged
///      executable with the install directory and its own process id. Then it exits — it has
///      to, because it is holding the file about to be replaced.
///   2. The staged executable waits for that process id to disappear, then mirrors itself
///      into the install directory.
///   3. It launches the installed executable, now the new version, and exits.
///
/// If step 2 or 3 fails, the installed application is either untouched or restored, and the
/// staged version is credited with an attempt. After
/// <see cref="UpdateState.MaxApplyAttempts"/> it is abandoned and the reason is put on the
/// settings screen — because the failure mode to design against here is not a botched copy,
/// it is a launch loop in which the window never appears and nothing ever says why.
/// </remarks>
public static class UpdateApplier
{
    /// <summary>The command-line flag that turns a launch into an install.</summary>
    public const string Flag = "--apply-update";

    /// <summary>How long to wait for the process that handed over to actually exit.</summary>
    private static readonly TimeSpan ExitWait = TimeSpan.FromSeconds(30);

    /// <summary>
    /// Whether a staged version is ready to take over, and this launch should hand it control.
    /// </summary>
    /// <param name="installDirectory">Where this executable is installed.</param>
    /// <param name="reason">Why not, when the answer is no and it is worth saying.</param>
    public static bool ShouldHandOff(string installDirectory, out string? reason)
    {
        reason = null;

        var state = UpdateState.Load();

        if (state.StagedVersion is null)
        {
            // Nothing waiting — and this is the launch that has to sweep up after the one
            // before it. The install leaves the unpacked package behind because the process
            // doing the installing is *running out of it* and cannot delete its own
            // executable; by now that process is gone and the folder is 76MB of a version
            // already installed. Left alone it would accumulate one copy per update, in the
            // same data directory as the case archive.
            //
            // Best effort. A copy still held open just stays for one more launch.
            if (System.IO.Directory.Exists(UpdatePackage.StagingDirectory)) UpdatePackage.Discard();
            return false;
        }

        if (state.ApplyAttempts >= UpdateState.MaxApplyAttempts)
        {
            // The loop stops here, and it stops *loudly*. A staged version that has failed
            // twice is discarded rather than retried, and the reason is written where the
            // settings screen reads it — an update that silently stopped trying is
            // indistinguishable from one that was never offered.
            Abandon(
                state,
                $"ההתקנה של גרסה {state.StagedVersion} נכשלה {state.ApplyAttempts} פעמים.");
            reason = state.ApplyProblem;
            return false;
        }

        if (!System.Version.TryParse(state.StagedVersion, out var staged))
        {
            Abandon(state, $"מספר הגרסה שהוכנה ('{state.StagedVersion}') אינו תקין.");
            reason = state.ApplyProblem;
            return false;
        }

        if (ReleaseManifest.Normalise(staged) <= CurrentVersion())
        {
            // Already installed — the usual case being the launch immediately after a
            // successful apply, before the staging folder has been cleared.
            state.ClearStaged();
            state.Save();
            UpdatePackage.Discard();
            return false;
        }

        var executable = Path.Combine(UpdatePackage.StagingDirectory, UpdateService.InstalledExecutableName);

        if (!File.Exists(executable))
        {
            Abandon(state, "הגרסה שהוכנה נעלמה מהדיסק לפני שהותקנה.");
            reason = state.ApplyProblem;
            return false;
        }

        if (!Directory.Exists(installDirectory))
        {
            Abandon(state, $"תיקיית ההתקנה ('{installDirectory}') לא נמצאה.");
            reason = state.ApplyProblem;
            return false;
        }

        return true;
    }

    /// <summary>
    /// Hands control to the staged executable. The caller must exit immediately afterwards.
    /// </summary>
    /// <returns>False when the handover could not be started; nothing has changed then.</returns>
    public static bool HandOff(string installDirectory)
    {
        var state = UpdateState.Load();

        // Counted before the attempt, not after it. An attempt that ends by killing this
        // process — which is what a bad staged executable looks like — would never reach a
        // line that counted it afterwards, and the loop it creates is the one thing that
        // makes a failed update unrecoverable without a support call.
        state.ApplyAttempts++;

        // Written here rather than in the installing process, because here is the only place
        // that knows it: the installer *is* the new build, and asking it for its own version
        // would record the version being installed as the one it replaced.
        state.PreviousVersion = CurrentVersion().ToString(3);
        state.Save();

        // Program Files. The staged executable cannot write there, and must not be the one
        // given the rights to — see ElevatedUpdate for why the installed one is.
        if (ElevatedUpdate.NeedsElevation(installDirectory)) return HandOffElevated(installDirectory, state);

        var executable = Path.Combine(UpdatePackage.StagingDirectory, UpdateService.InstalledExecutableName);

        try
        {
            using var process = Process.Start(new ProcessStartInfo(executable)
            {
                // Quoted: the install path contains the user's account name, which is
                // routinely a Hebrew name with spaces in it.
                Arguments = $"{Flag} \"{installDirectory}\" {Environment.ProcessId}",
                WorkingDirectory = UpdatePackage.StagingDirectory,
                UseShellExecute = false,
            });

            return process is not null;
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or IOException)
        {
            Abandon(state, $"לא ניתן היה להפעיל את הגרסה החדשה: {ex.Message}");
            return false;
        }
    }

    /// <summary>
    /// The same handover, for an installation only an administrator may write.
    /// </summary>
    /// <remarks>
    /// This process waits rather than exiting: the elevated one does only the file work, and
    /// everything that belongs to the lawyer — the state file, the log, starting the new
    /// version without administrator rights — is done here, as them.
    /// </remarks>
    /// <returns>True when the new version was installed and started; the caller then exits.</returns>
    private static bool HandOffElevated(string installDirectory, UpdateState state)
    {
        // This process runs from the same executable the elevated one renames aside, and has
        // the outcome to record and the new version to start once it is gone.
        ElevatedUpdate.LoadDependencies();

        var code = ElevatedUpdate.RequestElevated(installDirectory, AppPaths.UpdatesDirectory);

        if (ElevatedUpdate.WasDeclined(code))
        {
            // Not abandoned outright: declining once may be "not now". The attempt was counted
            // before the window opened, so declining again ends it, and says so.
            state.ApplyProblem =
                $"גרסה {state.StagedVersion} לא הותקנה: לא אושרה הרשאת מנהל בחלון של ווינדוס. " +
                "התוכנה מותקנת ב‑Program Files, ולכן כל עדכון מבקש אישור כזה.";
            state.Save();
            return false;
        }

        if (code != 0)
        {
            Abandon(state, ElevatedUpdate.Describe(code));
            return false;
        }

        state.AppliedVersion = state.StagedVersion;
        state.AppliedAt = DateTimeOffset.Now;
        state.ApplyProblem = null;
        state.ClearStaged();
        state.Save();
        UpdatePackage.Discard();
        UpdateAccessLog.Record("(מקומי)", $"הותקנה גרסה {state.AppliedVersion} (באישור מנהל)");

        var installed = Path.Combine(installDirectory, UpdateService.InstalledExecutableName);
        try
        {
            using var process = Process.Start(new ProcessStartInfo(installed)
            {
                Arguments = $"{ElevatedUpdate.AfterFlag} {Environment.ProcessId}",
                WorkingDirectory = installDirectory,
                UseShellExecute = false,
            });
            return process is not null;
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or IOException)
        {
            // Installed, not started. The next launch by hand opens the new version.
            return false;
        }
    }

    /// <summary>
    /// The install itself, running as the staged executable.
    /// </summary>
    /// <returns>A process exit code: 0 when the new version was launched.</returns>
    public static async Task<int> RunAsync(string[] args)
    {
        if (args.Length < 3)
        {
            return Fail("קריאה להתקנה בלי תיקיית יעד ובלי מזהה תהליך.");
        }

        var installDirectory = args[1];

        if (!int.TryParse(args[2], out var previousPid))
        {
            return Fail($"מזהה התהליך שנמסר ('{args[2]}') אינו מספר.");
        }

        await WaitForExitAsync(previousPid).ConfigureAwait(false);

        var state = UpdateState.Load();
        var installed = Path.Combine(installDirectory, UpdateService.InstalledExecutableName);
        var displaced = installed + ".old";

        try
        {
            // The executable moves aside first, and is moved back if anything after this
            // fails. Windows allows a file to be renamed while it is locked but not
            // overwritten, so this is the one operation that turns "replace the running
            // program" into something that can be undone. Everything else in the package is
            // recoverable by re-running the update; a missing executable is not.
            if (File.Exists(installed))
            {
                if (File.Exists(displaced)) File.Delete(displaced);
                File.Move(installed, displaced);
            }

            try
            {
                Mirror(UpdatePackage.StagingDirectory, installDirectory);
            }
            catch
            {
                if (File.Exists(displaced) && !File.Exists(installed)) File.Move(displaced, installed);
                throw;
            }

            if (File.Exists(displaced)) TryDelete(displaced);

            state.AppliedVersion = state.StagedVersion;
            state.AppliedAt = DateTimeOffset.Now;
            state.ApplyProblem = null;
            state.ClearStaged();
            state.Save();

            UpdateAccessLog.Record(
                "(מקומי)", $"הותקנה גרסה {state.AppliedVersion}");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // The attempt counter was raised before the handover, so this simply runs out.
            // The installed application is intact either way, which is what makes relaunching
            // it the right recovery rather than a gamble.
            state.ApplyProblem = $"החלפת הקבצים נכשלה: {ex.Message}";
            state.Save();
        }

        return Relaunch(installed) ? 0 : 1;
    }

    /// <inheritdoc cref="InstallMirror.Mirror"/>
    public static void Mirror(string source, string destination) => InstallMirror.Mirror(source, destination);

    private static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path)) File.SetAttributes(path, FileAttributes.Normal);
            File.Delete(path);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    private static async Task WaitForExitAsync(int pid)
    {
        try
        {
            using var process = Process.GetProcessById(pid);
            await process.WaitForExitAsync(new CancellationTokenSource(ExitWait).Token)
                .ConfigureAwait(false);
        }
        catch (ArgumentException)
        {
            // Already gone, which is the common case: the handover exits immediately and
            // this process spends longer starting up than that takes.
        }
        catch (OperationCanceledException)
        {
            // Still running after the wait. The copy below will fail on the locked
            // executable and restore what was there, which is a better outcome than killing
            // a process that may be mid-write to a case archive.
        }
        catch (InvalidOperationException)
        {
        }
    }

    private static bool Relaunch(string executable)
    {
        try
        {
            if (!File.Exists(executable)) return false;

            using var process = Process.Start(new ProcessStartInfo(executable)
            {
                WorkingDirectory = Path.GetDirectoryName(executable)!,
                UseShellExecute = false,
            });

            return process is not null;
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or IOException)
        {
            return false;
        }
    }

    private static int Fail(string message)
    {
        var state = UpdateState.Load();
        state.ApplyProblem = message;
        state.Save();
        return 1;
    }

    private static void Abandon(UpdateState state, string problem)
    {
        state.ApplyProblem =
            $"{problem} הגרסה שהוכנה נזנחה, והתוכנה ממשיכה לרוץ בגרסה המותקנת. " +
            "אפשר לנסות לבדוק עדכונים שוב במסך ההגדרות.";
        state.ClearStaged();
        state.Save();
        UpdatePackage.Discard();
    }

    private static System.Version CurrentVersion() =>
        typeof(UpdateApplier).Assembly.GetName().Version is { } v
            ? ReleaseManifest.Normalise(v)
            : new System.Version(0, 0, 0, 0);
}
