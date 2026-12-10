using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

using Ahabal.Core.Portal;
using Ahabal.Core.Security;
using Ahabal.Core.Storage;
using Ahabal.Core.Updates;
using Ahabal.Server;

using Microsoft.Web.WebView2.Core;

namespace Ahabal.Shell;

public partial class MainWindow : Window
{
    private readonly AhabalHost _host;
    private WebView2PortalBrowser? _portal;

    /// <summary>The engine for the public site. Started on demand, never at launch.</summary>
    private WebView2PortalBrowser? _public;

    /// <summary>The notification-area icon, created the first time there is something to say.</summary>
    private WatchNotifier? _notifier;
    private string? _token;

    public MainWindow()
    {
        InitializeComponent();

        // Demo mode: fixtures instead of the smart card, so the whole UI is usable with no
        // certificate and no reachable server.
        var useFixtures = Environment.GetEnvironmentVariable("AHABAL_FIXTURES") == "1";

        _host = new AhabalHost
        {
            UseFixtures = useFixtures,
            FixtureDirectory = Path.Combine(AppContext.BaseDirectory, "fixtures"),
        };

        Loaded += OnLoaded;
        Closed += async (_, _) =>
        {
            if (_portal is not null) await _portal.DisposeAsync();
            if (_public is not null) await _public.DisposeAsync();
            _notifier?.Dispose();
            await _host.DisposeAsync();
        };
    }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        try
        {
            var webRoot = Path.Combine(AppContext.BaseDirectory, "wwwroot");
            var startup = await _host.StartAsync(webRoot);
            _token = startup.Token;

            var environment = await CoreWebView2Environment.CreateAsync(
                userDataFolder: AppPaths.WebViewDirectory);

            await Web.EnsureCoreWebView2Async(environment);
            ConfigureWebView(startup.BaseUrl);

            Web.CoreWebView2.Navigate(startup.BaseUrl);

            // Only now, with a page on its way: the check contacts a server, and the whole
            // design of it rests on the user being able to see that happening. Starting it
            // before there is a screen would mean a network call with nothing on show to
            // report it — which is the one thing this feature is not allowed to be.
            _host.RequestRestart = RestartForUpdate;
            _host.RequestInstall = OpenInstalledCopy;
            _host.PickFolder = PickFolderAsync;

            // Both PIN dialogs get the same treatment now. The portal browser already
            // watched over its own; the one this process raises had none, so it opened
            // wherever Windows chose to put it — behind the application on one screen, on
            // the other monitor on two — and without the caret in the field. Two dialogs
            // asking the same question and behaving differently is how a legitimate prompt
            // comes to look like something else.
            //
            // The handle is read here, on the thread that owns the window, and captured by
            // value. Reading it inside the callback would touch a WPF object from whatever
            // thread invoked it — and every caller is an ASP.NET request thread, where the
            // getter throws "The calling thread cannot access this object". The warm-up
            // invokes this before it does anything else, so on the wizard's third step that
            // throw was the whole request: a bare 500, no PIN prompt, and an empty
            // portal.log behind it. Same hazard as StartPortal below, one line earlier.
            var pinPromptAnchor = new WindowInteropHelper(this).Handle;
            _host.WatchPinPrompt = () => PinPromptPlacement.Watch(pinPromptAnchor);
            _host.StartUpdateCheck();

            // The portal driver starts after the UI is up. It needs the card certificate,
            // so it can only start once one has been chosen — and it must never delay the
            // window appearing. The host can ask for it again later, which is what makes
            // choosing a certificate in settings take effect without a restart.
            //
            // Marshalled onto the dispatcher, and that is not defensive: WebView2 creates a
            // window, so it can only be constructed on an STA thread. The host calls this
            // from an ASP.NET request thread, which is MTA, and the browser then fails with
            // "The calling thread must be STA" — a message about threading models, shown to
            // a lawyer, in place of their case list.
            //
            // It never appeared until an install with no certificate: with one configured,
            // the launch-time call below already ran on this thread and every later request
            // found the browser ready and returned early. So the one run that hit it was the
            // one that matters most — a first run, on the screen whose whole job is to
            // fetch the cases.
            _host.StartPortal = () => Dispatcher.InvokeAsync(StartPortalAsync).Task.Unwrap();

            // Same dispatcher hop, same reason: WebView2 must be created on an STA thread,
            // and the request that asks for this one arrives on an ASP.NET worker.
            _host.StartPublicBrowser =
                () => Dispatcher.InvokeAsync(StartPublicBrowserAsync).Task.Unwrap();

            // Told when a watch finds something, so Windows can say so while the window is
            // minimised. The notifier is built here and not in the server, which runs
            // headless in the collect and report modes and has no window to notify into.
            //
            // Null-conditional because the runner only exists once the server is up, and a
            // launch that failed before that has already reported the real problem — losing
            // the notifications on top of it would be a second, misleading error.
            if (_host.Jobs is { } jobs)
            {
                jobs.OnWatchArrivals = alert =>
            {
                    Dispatcher.Invoke(() =>
                    {
                        _notifier ??= new WatchNotifier(this);
                        _notifier.Announce(alert);
                    });

                    return Task.CompletedTask;
                };

                // A document the lawyer asked for and the site refused, delivered later by a
                // watch pass. Said the same way, for the same reason: they are not looking.
                jobs.OnWatchDocument = alert =>
                {
                    Dispatcher.Invoke(() =>
                    {
                        _notifier ??= new WatchNotifier(this);
                        _notifier.AnnounceDocument(alert);
                    });

                    return Task.CompletedTask;
                };
            }

            _ = StartPortalAsync();

            // Started here and not from the portal path, because it depends on none of it.
            // A watch needs no card and no certificate, so an installation nobody has set up
            // yet — which is exactly the installation somebody watching public cases might
            // have — would otherwise never check anything.
            _host.StartWatchPass();

            // Once a minute, whether the chosen card is in the reader — asked of Windows' smart-card
            // service and certificate store, never of the card. When it is in and its code has
            // not been entered, the lawyer is told: a row in the strip, and this notification
            // once per insertion. The PIN dialogs themselves open only when they press the button
            // that asks for them. See CardMonitor.
            _host.OnCardNeedsUnlock = () => Dispatcher.Invoke(() =>
            {
                _notifier ??= new WatchNotifier(this);
                _notifier.AnnounceCardReady();
            });
            _host.StartCardMonitor();
        }
        catch (WebView2RuntimeNotFoundException)
        {
            MessageBox.Show(
                "לא נמצא רכיב WebView2 במחשב. יש להתקין את WebView2 Runtime של מיקרוסופט ולהפעיל שוב.",
                "אהבל המשפט", MessageBoxButton.OK, MessageBoxImage.Warning);
            Close();
        }
        catch (Exception ex)
        {
            MessageBox.Show($"האפליקציה לא הצליחה לעלות.\n\n{ex.Message}",
                "אהבל המשפט", MessageBoxButton.OK, MessageBoxImage.Error);
            Close();
        }
    }

    /// <summary>
    /// Brings up the hidden portal browser, if a certificate has been configured.
    ///
    /// Failure here is not fatal: everything the SOAP API can do keeps working, and the
    /// portal-backed features report themselves unavailable with a reason rather than
    /// breaking the application.
    /// </summary>
    private async Task StartPortalAsync()
    {
        try
        {
            // Already up. Asking again is free and common — every portal endpoint does it
            // rather than assuming the browser was started at launch.
            if (_host.Portal is { IsReady: true }) return;

            DiagnosticRecording.Write("אתר", "מעלה את דפדפן אתר נט המשפט.");

            // Demo mode means no card and no network. Starting a browser that carries the
            // lawyer's certificate would contradict exactly what demo mode promises.
            if (_host.UseFixtures)
            {
                _host.PortalProblem = "מצב הדגמה — אין כרטיס ואין גישה לנט המשפט.";
                return;
            }

            // Decided by the mode this run follows, not by whatever is saved now: once an engine
            // exists its profile cannot change, and a mode switched since is owed a restart.
            if (_host.RunningAuthMode == AuthModes.NationalId)
            {
                await StartNationalIdPortalAsync();
                return;
            }

            var settings = Settings.Load();
            if (string.IsNullOrWhiteSpace(settings.CertificateThumbprint))
            {
                _host.PortalProblem = "לא נבחרה תעודה בהגדרות, ולכן אין דרך להתחבר לנט המשפט.";
                DiagnosticRecording.Write("אתר", $"הדפדפן לא הועלה: {_host.PortalProblem}");
                return;
            }

            var card = CertificateResolver.ResolveByThumbprint(settings.CertificateThumbprint);

            if (!card.SupportsClientAuthentication)
            {
                // The signing-only sibling fails at the TLS layer with an error that never
                // mentions certificates, so it is refused here where the reason is known.
                _host.PortalProblem =
                    $"התעודה שנבחרה ({card.DisplayName}) היא תעודת חתימה בלבד ואינה יכולה " +
                    "להתחבר. בחרו בהגדרות את התעודה המסומנת \"מתחברת לנט המשפט\".";
                DiagnosticRecording.Write("אתר", "הדפדפן לא הועלה: התעודה שנבחרה היא תעודת חתימה בלבד.");
                return;
            }

            var started = DateTimeOffset.UtcNow;
            var portal = new WebView2PortalBrowser(Dispatcher);
            await portal.InitialiseAsync(card);

            _host.Portal = portal;
            _portal = portal;
            _host.PortalProblem = null;

            DiagnosticRecording.Write(
                "אתר",
                $"הדפדפן עלה אחרי {(DateTimeOffset.UtcNow - started).TotalSeconds:0.0} שניות.");

            // Only now: the startup sync's second half needs the portal, and it would
            // otherwise fail on the first case for a reason that has nothing to do with
            // נט המשפט.
            _host.StartStartupSync();
        }
        catch (Exception ex)
        {
            // Not fatal, and not silent either. Reported through /api/portal/status and in
            // the error of every portal endpoint, rather than as a dialog over a window the
            // user has just opened — but with the reason attached, because "not available"
            // on its own sent a live user looking at a settings screen that was fine.
            _host.PortalProblem = $"דפדפן הפורטל לא עלה: {ex.Message}";
            PortalLog.Write($"דפדפן הפורטל לא עלה: {ex.GetType().Name} (0x{ex.HResult:X8}): {ex.Message}");
        }
    }

    /// <summary>
    /// Brings up the portal browser for an installation that works without a card.
    /// </summary>
    /// <remarks>
    /// No certificate, and no navigation. The engine comes up parked and empty; the only thing
    /// that ever sends it anywhere first is the sign-in window, and that opens from a button the
    /// lawyer presses — never from here, and never because a session was found to have ended.
    ///
    /// No startup sync either. Nothing collects in this mode until a sign-in has been seen to land
    /// on a verified root, and a sync started now would only fail every case for want of one.
    /// </remarks>
    private async Task StartNationalIdPortalAsync()
    {
        var portal = new WebView2PortalBrowser(Dispatcher, PortalEngineKind.NationalId);
        await portal.InitialiseAsync(card: null);

        _host.ShowSignIn = portal.ShowSignInAsync;
        _host.Portal = portal;
        _portal = portal;
        _host.PortalProblem = null;
    }

    /// <summary>
    /// Opens the watch list, on the case a notification was about.
    /// </summary>
    /// <remarks>
    /// Through the SPA's own route rather than by reloading it: a full navigation would throw
    /// away whatever the lawyer had open, which is a poor answer to a notification they may
    /// have clicked by reflex.
    /// </remarks>
    public void NavigateToWatched(string storageKey)
    {
        try
        {
            var route = "#/watched/" + Uri.EscapeDataString(storageKey);
            Web.CoreWebView2?.ExecuteScriptAsync($"location.hash = {System.Text.Json.JsonSerializer.Serialize(route[1..])}");
        }
        catch (Exception ex)
        {
            PortalLog.Write($"התראה: הניווט לתיק {storageKey} נכשל — {ex.Message}");
        }
    }

    /// <summary>
    /// Brings up the browser for the public site, which carries no certificate.
    /// </summary>
    /// <remarks>
    /// On demand and never at launch. Unlike the portal engine, nothing needs this one until
    /// somebody watches a case — and a browser that comes up regardless would be a network
    /// capability held open for no reason, in an application whose whole posture is that it
    /// reaches out only when asked.
    ///
    /// It works in demo mode too, and that is not an oversight: demo mode promises no card and
    /// no privileged access, and this engine has neither. What it must not do is start
    /// *itself* there, which it does not — nothing in demo mode watches a case.
    /// </remarks>
    private async Task StartPublicBrowserAsync()
    {
        try
        {
            if (_host.PublicBrowser is { IsReady: true }) return;

            if (_host.UseFixtures)
            {
                _host.PublicProblem = "מצב הדגמה — אין גישה לרשת.";
                return;
            }

            var browser = new WebView2PortalBrowser(Dispatcher, anonymous: true);

            // No certificate, deliberately. The engine refuses every client-certificate
            // request outright rather than failing to find a match, so there is nothing here
            // that could ever identify the lawyer to the public site.
            await browser.InitialiseAsync(card: null);

            _host.PublicBrowser = browser;
            _public = browser;
            _host.PublicProblem = null;
        }
        catch (Exception ex)
        {
            _host.PublicProblem = $"הדפדפן לאתר הציבורי לא עלה: {ex.Message}";
            PortalLog.Write($"הדפדפן הציבורי לא עלה: {ex.GetType().Name}: {ex.Message}");
        }
    }

    /// <summary>
    /// Installs the downloaded version now, instead of waiting for the next launch.
    /// </summary>
    /// <remarks>
    /// The same handover the next launch would do, in the other order. The staged executable
    /// is started first and waits for this process id to disappear; then this window closes.
    /// Starting it first is what makes the wait meaningful — reversed, the installer would
    /// be launched by a process that had already gone, and would have nothing to wait for.
    ///
    /// <see cref="Window.Close"/> rather than killing the process, because the shutdown path
    /// matters: two WebView2 browsers, a Kestrel listener and possibly a sync writing into a
    /// case archive all close on the way out. An update that waits is a far better outcome
    /// than a half-written archive.
    ///
    /// A handover that will not start is not an error worth a dialog. The staged version
    /// stays staged and the next launch tries again, which is the behaviour the lawyer was
    /// promised in the first place.
    /// </remarks>
    private void RestartForUpdate() => Dispatcher.InvokeAsync(() =>
    {
        var installDirectory = AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar);

        // An installation in Program Files asks Windows for approval here and waits; if the
        // approval is declined the update stays staged, and closing would only take the
        // window away from someone who chose to keep working.
        if (UpdateApplier.ShouldHandOff(installDirectory, out _) &&
            !UpdateApplier.HandOff(installDirectory) &&
            ElevatedUpdate.NeedsElevation(installDirectory))
        {
            return;
        }

        Close();
    });

    /// <summary>
    /// The Windows folder picker, for choosing where the archive lives.
    /// </summary>
    /// <remarks>
    /// Marshalled onto the dispatcher for the same reason the portal browser is: this is
    /// called from an ASP.NET request thread, which is MTA, and a dialog needs the UI thread.
    /// The lesson is already in the pitfalls table — it cost a release to find the first time.
    /// </remarks>
    private Task<string?> PickFolderAsync(string? startAt) =>
        Dispatcher.InvokeAsync(() =>
        {
            var dialog = new Microsoft.Win32.OpenFolderDialog
            {
                Title = "היכן לשמור את התיקים והמסמכים?",
                Multiselect = false,
            };

            if (!string.IsNullOrWhiteSpace(startAt) && Directory.Exists(startAt))
            {
                dialog.InitialDirectory = startAt;
            }

            return dialog.ShowDialog(this) == true ? dialog.FolderName : null;
        }).Task;

    /// <summary>
    /// Opens the freshly installed copy and closes this one.
    /// </summary>
    /// <remarks>
    /// Shortcuts are made here too. A program the lawyer can only start by finding a folder
    /// is a program they will go on starting from the Downloads folder, which is the thing
    /// this whole step exists to stop — so the move is only finished once it is reachable by
    /// typing its name.
    ///
    /// Failure to create them is not failure to install. The copy is already in place and
    /// runnable; a missing shortcut is worth neither a dialog nor abandoning the move.
    /// </remarks>
    private void OpenInstalledCopy(string executable) => Dispatcher.InvokeAsync(() =>
    {
        TryCreateShortcuts(executable);

        try
        {
            Process.Start(new ProcessStartInfo(executable)
            {
                WorkingDirectory = Path.GetDirectoryName(executable)!,
                UseShellExecute = false,
            })?.Dispose();
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or IOException)
        {
            MessageBox.Show(
                $"התוכנה הועתקה אך לא ניתן היה לפתוח אותה מהמקום החדש.\n\n{executable}\n\n{ex.Message}",
                "אהבל המשפט", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        Close();
    });

    /// <summary>
    /// A Desktop and Start-menu shortcut, through the Windows shell's own COM object.
    /// </summary>
    /// <remarks>
    /// Late-bound rather than a COM reference, so the project takes no new dependency for
    /// two shortcuts. The Desktop is asked of Windows and never assumed: with OneDrive
    /// backup on it is redirected — on this machine to a Hebrew path — and the old folder
    /// still exists on disk while Explorer shows the new one, so writing to the literal path
    /// puts the icon somewhere the user cannot see. install-local.ps1 learned this the
    /// expensive way; the same rule applies here.
    /// </remarks>
    private static void TryCreateShortcuts(string executable)
    {
        try
        {
            var type = Type.GetTypeFromProgID("WScript.Shell");
            if (type is null) return;

            dynamic? shell = Activator.CreateInstance(type);
            if (shell is null) return;

            var targets = new[]
            {
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Desktop), "אהבל המשפט.lnk"),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), "אהבל המשפט.lnk"),
            };

            foreach (var path in targets)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);

                dynamic link = shell.CreateShortcut(path);
                link.TargetPath = executable;
                link.WorkingDirectory = Path.GetDirectoryName(executable)!;
                link.Description = "אהבל המשפט — לקוח שולחני לנט המשפט";
                link.Save();
            }
        }
        catch (Exception ex) when (ex is COMException or IOException or UnauthorizedAccessException
                                       or Microsoft.CSharp.RuntimeBinder.RuntimeBinderException)
        {
            // A missing shortcut is not a failed install. Recorded nowhere on purpose: the
            // application is where it should be and the user is about to see it open.
        }
    }

    private void ConfigureWebView(string baseUrl)
    {
        var core = Web.CoreWebView2;

        // The token is attached here, in native code. Page script never sees it, so an
        // injected or compromised script cannot read it out and cannot replay it elsewhere.
        core.AddWebResourceRequestedFilter($"{baseUrl.TrimEnd('/')}/*", CoreWebView2WebResourceContext.All);
        core.WebResourceRequested += (_, args) =>
        {
            if (_token is not null) args.Request.Headers.SetHeader(LoopbackGuard.TokenHeader, _token);
        };

        var settings = core.Settings;
#if !DEBUG
        settings.AreDevToolsEnabled = false;
#endif
        // This is an application, not a browser. Right-click menus offering "view source"
        // and swipe-to-navigate gestures are confusing at best and destructive mid-form.
        settings.AreDefaultContextMenusEnabled = false;
        settings.IsSwipeNavigationEnabled = false;
        settings.IsStatusBarEnabled = false;
        settings.AreBrowserAcceleratorKeysEnabled = false;

        // Anything that tries to open a window is either a bug or hostile. The application
        // links to nothing outside itself.
        core.NewWindowRequested += (_, args) => args.Handled = true;

        // This window shows this application and nothing else. A link inside a filed document,
        // or a redirect, would otherwise replace the screens with a page from anywhere — one
        // that looks like part of the application, and whose requests back to this address the
        // token above would be attached to. docs/SECURITY-AUDIT.md, S6.
        core.NavigationStarting += (_, args) =>
        {
            if (!NavigationPolicy.ApplicationMayNavigate(args.Uri, baseUrl)) args.Cancel = true;
        };
        core.FrameNavigationStarting += (_, args) =>
        {
            if (!NavigationPolicy.ApplicationFrameMayNavigate(args.Uri, baseUrl)) args.Cancel = true;
        };

        // Nobody here ever asks for a certificate. A page that does is not this application,
        // and answering it — or showing Chromium's chooser with the card in it — is not ours to do.
        core.ClientCertificateRequested += (_, args) =>
        {
            args.Cancel = true;
            args.Handled = true;
        };
    }
}
