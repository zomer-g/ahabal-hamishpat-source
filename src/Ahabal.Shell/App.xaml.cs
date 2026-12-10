using System.IO;
using System.Runtime.InteropServices;
using System.Windows;

using Ahabal.Core.Updates;

namespace Ahabal.Shell;

public partial class App : System.Windows.Application
{
    // DllImport rather than LibraryImport: the source-generated form requires
    // AllowUnsafeBlocks, and relaxing that project-wide for one P/Invoke is a poor trade.
    [DllImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AttachConsole(int processId);

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        // Installing a downloaded version. This launch is the *staged* executable, started
        // by the installed one, and its whole job is to copy itself into place and start the
        // result. Checked before every other mode because it must never open a window, never
        // touch the card and never reach the network — see UpdateApplier.
        if (e.Args.Length > 0 && e.Args[0] == ApplyUpdateMode.Flag)
        {
            AttachConsole(-1);
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            var applied = await ApplyUpdateMode.RunAsync(e.Args);
            Shutdown(applied);
            return;
        }

        // Installing an update into Program Files, with the administrator rights Windows has
        // just been asked for. This launch is the *installed* executable, and the only thing
        // it does is check the package for itself and put it in place — see ElevatedUpdate.
        if (e.Args.Length > 0 && e.Args[0] == ElevatedUpdate.Flag)
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            Shutdown(ElevatedUpdate.Run(e.Args));
            return;
        }

        // Started by the version this one replaced, which may still be closing. Two instances
        // fight over the integration port, so this one waits its turn.
        ElevatedUpdate.WaitForPredecessor(e.Args, TimeSpan.FromSeconds(30));

        // The setup program says which installation was chosen, once. See SetupMode.
        Ahabal.Core.Storage.SetupMode.RememberFrom(e.Args);

        // A reader, not a run: prints what happened to each tracked case and exits. Reaches
        // no network and touches no card, so it is safe to run while the application is open —
        // which is exactly when someone is trying to work out what it just did.
        if (e.Args.Length > 0 && e.Args[0] == SessionReportMode.Flag)
        {
            AttachConsole(-1);
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            var reported = await SessionReportMode.RunAsync(e.Args);
            Shutdown(reported);
            return;
        }

        // A version downloaded on an earlier run, waiting for a launch to put it in place.
        // This is that launch: control passes to the staged build and this process exits,
        // because it is holding the executable that is about to be replaced.
        if (TryHandOffToStagedVersion())
        {
            Shutdown(0);
            return;
        }

        // Diagnostic mode: walk portal pages, report their structure, exit. Runs without
        // showing the main window, but still needs the WPF Application and its dispatcher
        // because WebView2 requires a UI thread.
        if (e.Args.Length > 0 && e.Args[0] == PortalDescribeMode.Flag)
        {
            // A WinExe has no console of its own; attaching to the parent's is what makes
            // progress visible when this is launched from a terminal.
            AttachConsole(-1);

            // The portal browser opens and closes a window of its own. Under the default
            // OnLastWindowClose, closing it would shut the process down mid-run — before
            // the report is written.
            ShutdownMode = ShutdownMode.OnExplicitShutdown;

            var exitCode = await PortalDescribeMode.RunAsync(e.Args);
            Shutdown(exitCode);
            return;
        }

        if (e.Args.Length > 0 && e.Args[0] == PortalCollectMode.Flag)
        {
            AttachConsole(-1);
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            var exitCode = await PortalCollectMode.RunAsync(e.Args);
            Shutdown(exitCode);
            return;
        }

        // One look at the public site, from a browser carrying no certificate. The counterpart
        // to the collect mode above, and deliberately not a variant of it: that one begins by
        // resolving a certificate and waiting for a PIN, and this one never mentions the card
        // at all. "It works without a card" cannot be checked from inside the running
        // application, where a card may be present and a session already warm — so it is
        // checked from here, where there is nothing else it could have been using.
        if (e.Args.Length > 0 && e.Args[0] == PublicWatchMode.Flag)
        {
            AttachConsole(-1);
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            var exitCode = await PublicWatchMode.RunAsync(e.Args);
            Shutdown(exitCode);
            return;
        }

        // One national-identity sign-in, in a window the lawyer drives, and a record of where
        // נט המשפט landed. The card-free mode collects nothing until that landing has been seen,
        // and this is where it is seen.
        if (e.Args.Length > 0 && e.Args[0] == NationalIdCheckMode.Flag)
        {
            AttachConsole(-1);
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            var exitCode = await NationalIdCheckMode.RunAsync(e.Args);
            Shutdown(exitCode);
            return;
        }

        // A visible browser the lawyer drives, with the network written down. Automation
        // for a screen is then built from what the portal actually did, rather than from
        // what its markup suggested it might do.
        if (e.Args.Length > 0 && e.Args[0] == PortalRecordMode.Flag)
        {
            AttachConsole(-1);
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            var exitCode = await PortalRecordMode.RunAsync(e.Args);
            Shutdown(exitCode);
            return;
        }

        new MainWindow().Show();
    }

    /// <summary>
    /// Whether this launch handed control to a downloaded version instead of opening.
    /// </summary>
    /// <remarks>
    /// Two guards, both of which matter more than they look.
    ///
    /// Demo mode never installs anything. It promises no card and no network and runs
    /// against its own data root, and a demo launch that quietly replaced the real
    /// application would be the loudest possible violation of that promise.
    ///
    /// A launch from anywhere but an install directory is left alone as well. Running out of
    /// a build output while developing is the case: mirroring a released package over
    /// <c>bin\Release\net10.0-windows\win-x64</c> would replace a developer's working build
    /// with a shipped one, and the first thing they would know about it is that their change
    /// had disappeared.
    /// </remarks>
    private static bool TryHandOffToStagedVersion()
    {
        try
        {
            if (Environment.GetEnvironmentVariable("AHABAL_FIXTURES") == "1") return false;

            var installDirectory = AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar);

            if (!File.Exists(Path.Combine(installDirectory, UpdateService.InstalledExecutableName)))
            {
                return false;
            }

            return UpdateApplier.ShouldHandOff(installDirectory, out _)
                   && UpdateApplier.HandOff(installDirectory);
        }
        catch (Exception ex)
        {
            // Never fatal, and never silent. An update that cannot be installed must cost
            // the update and nothing else — the application opens on the version already
            // installed — but it is written down where the settings screen reads it, because
            // an update that stopped happening for an unnamed reason is exactly the kind of
            // quiet failure this application is built to refuse.
            var state = UpdateState.Load();
            state.ApplyProblem = $"התקנת העדכון לא יצאה לדרך: {ex.Message}";
            state.Save();
            return false;
        }
    }
}
