using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;

using Ahabal.Core.Portal;
using Ahabal.Core.Security;
using Ahabal.Core.Storage;

using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

using Brushes = System.Windows.Media.Brushes;
using Color = System.Windows.Media.Color;

namespace Ahabal.Shell;

/// <summary>Which of the three engines a browser is.</summary>
public enum PortalEngineKind
{
    /// <summary>The secured portal, through the smart card's certificate.</summary>
    Card,

    /// <summary>
    /// The secured portal, through a הזדהות לאומית sign-in the lawyer performs in a window of
    /// its own. Carries no certificate, and keeps a profile nobody else shares.
    /// </summary>
    NationalId,

    /// <summary>The public site, carrying no identity of any kind.</summary>
    Public,
}

/// <summary>
/// Drives the נט המשפט portal through a hidden WebView2.
///
/// Why a browser engine and not an HttpClient: tested live with the same smart-card
/// certificate on the same host, a plain HttpClient had every page request reset by the F5
/// WAF while a download endpoint answered. It fingerprints non-browser clients. Chromium
/// carries a real TLS fingerprint and real browser behaviour, and this application already
/// ships it. docs/PORTAL-ROUTE.md has the evidence.
///
/// Two details that are easy to get wrong:
///
/// **The certificate must be selected in code.** WebView2 raises
/// ClientCertificateRequested and, unhandled, shows a picker dialog — from a hidden
/// control, which means an invisible modal and an application that appears to hang.
///
/// **It needs its own user data folder.** Sharing the UI's would let portal cookies and
/// the application's own session sit in one profile, and a corrupt profile would take
/// both down at once.
/// </summary>
public sealed class WebView2PortalBrowser : IPortalBrowser, IAsyncDisposable
{
    private readonly Dispatcher _dispatcher;
    private readonly Window _host;
    private readonly WebView2 _web;
    private readonly SemaphoreSlim _oneAtATime = new(1, 1);
    private CardCertificate? _card;
    private readonly bool _visible;

    /// <summary>
    /// Which engine this is.
    /// </summary>
    /// <remarks>
    /// <see cref="PortalEngineKind.Public"/> is for the public site (<c>www.court.gov.il</c>),
    /// which is the same NGCS application in a build that asks nobody who they are. Everything
    /// below — the postback navigation, the ag-Grid reading, the windows-1255 decoding — applies
    /// to it unchanged, so it is this engine with the identity taken out rather than a second one.
    ///
    /// Taking the identity out is the whole point of it, not an optimisation:
    ///
    /// * it can never raise a PIN prompt, so a check may run on a timer;
    /// * the public site states it logs access to case files, and a lawyer watching a case
    ///   they are not party to should not have that written down in their name;
    /// * and the identity the secured collection depends on cannot be changed underneath it
    ///   by a request that has nothing to do with it.
    ///
    /// <see cref="PortalEngineKind.NationalId"/> carries no certificate either, but it does
    /// carry an identity — the one the lawyer signs in with, in <see cref="ShowSignInAsync"/>.
    /// </remarks>
    private readonly PortalEngineKind _kind;

    private CoreWebView2Environment? _environment;
    private PortalRecorder? _recorder;
    private readonly List<Window> _popups = [];

    /// <summary>
    /// The strip above the page while signing in, saying what the application does and does not
    /// do with the sign-in. Present only on the national-identity engine.
    /// </summary>
    private readonly Border? _signInNotice;

    /// <summary>
    /// True for as long as the sign-in window is open.
    /// </summary>
    /// <remarks>
    /// While it is, nothing the rest of the application asks of this browser runs: no script, no
    /// postback, no navigation. The credentials are typed into a page this engine is showing,
    /// and the promise that the application never reads them is only worth something if no code
    /// path can run against that page while they are.
    /// </remarks>
    private volatile bool _signingIn;

    /// <summary>The address <see cref="DownloadAsync"/> is fetching, or null when no download is
    /// expected — in which case one that starts anyway is cancelled.</summary>
    private volatile string? _expectedDownload;

    /// <summary>
    /// Set when the navigation guard cancelled a navigation away from נט המשפט — the session is
    /// gone and the site sent the browser to sign in again. Read and cleared by the navigation
    /// that caused it.
    /// </summary>
    private int _sentToSignIn;

    /// <summary>
    /// The application's main window, which decides the monitor a PIN prompt belongs on.
    /// Zero in the headless collect and record modes, where there is no main window.
    /// </summary>
    private nint _anchor;

    public bool IsReady { get; private set; }

    /// <inheritdoc />
    public string ApplicationRoot => _kind switch
    {
        PortalEngineKind.NationalId => PortalRoots.NationalIdRoot,
        PortalEngineKind.Public => PortalRoots.PublicRoot,
        _ => PortalRoots.CardRoot,
    };

    private volatile bool _signInRequired;

    /// <inheritdoc />
    public bool SignInRequired => _signInRequired;

    /// <param name="visible">
    /// Show the window and let a person drive it.
    ///
    /// Used for recording: rather than guessing at postback targets from the DOM, the
    /// lawyer opens the screens they actually want and the network underneath is written
    /// down. Automation built from a recording is built from what the portal did, not from
    /// what its markup suggested it might do.
    /// </param>
    /// <param name="anonymous">
    /// Drive the public site instead, carrying no certificate. See <see cref="_kind"/>.
    /// </param>
    public WebView2PortalBrowser(Dispatcher dispatcher, bool visible = false, bool anonymous = false)
        : this(dispatcher, anonymous ? PortalEngineKind.Public : PortalEngineKind.Card, visible)
    {
    }

    public WebView2PortalBrowser(Dispatcher dispatcher, PortalEngineKind kind, bool visible = false)
    {
        _dispatcher = dispatcher;
        _visible = visible;
        _kind = kind;
        _web = new WebView2();

        // The national-identity engine's page sits under a strip that is shown only while the
        // lawyer signs in. Built now rather than when the window opens: moving a live WebView2
        // into a new parent re-creates its window handle, which is not a thing to do mid-sign-in.
        object content = _web;

        if (kind == PortalEngineKind.NationalId)
        {
            _signInNotice = new Border
            {
                // #044E66 on white: 9.18:1, the application's own AAA pair.
                Background = new SolidColorBrush(Color.FromRgb(0x04, 0x4E, 0x66)),
                Padding = new Thickness(16, 10, 16, 10),
                Visibility = Visibility.Collapsed,
                Child = new TextBlock
                {
                    Text =
                        "הכניסה מתבצעת מול שירות ההזדהות הלאומי. התוכנה אינה קוראת, ממלאת או שומרת " +
                        "את פרטי הכניסה. לחצו בדף על \"הזדהות לאומית\" והיכנסו כרגיל — החלון ייסגר " +
                        "מעצמו כשהכניסה תסתיים.",
                    Foreground = Brushes.White,
                    FontSize = 16,
                    TextWrapping = TextWrapping.Wrap,
                    FlowDirection = FlowDirection.RightToLeft,
                },
            };

            var panel = new DockPanel();
            DockPanel.SetDock(_signInNotice, Dock.Top);
            panel.Children.Add(_signInNotice);
            panel.Children.Add(_web);
            content = panel;
        }

        // WebView2 will not initialise without a window, and this one must stay out of
        // sight without ever stopping rendering.
        //
        // That second half is the constraint that rules out the obvious options. Minimising
        // or hiding the window sets the WebView invisible, and Chromium then throttles or
        // suspends compositing — but ag-Grid is virtualised, rendering only the rows in its
        // viewport, so a portal grid read from a window that never lays out returns far
        // fewer rows than the page holds, or none. Collapsed is worse still: a collapsed
        // control is never laid out and never gets a surface, so WebView2 does not
        // initialise at all.
        //
        // So it stays full size and actively rendering, parked below the bottom of the
        // virtual desktop where nothing can composite it into view.
        //
        // Where it is parked horizontally is not arbitrary either. The PIN prompt this
        // window raises is placed by Windows relative to it, and Left = 0 is the left edge
        // of the *virtual* desktop — which on a multi-monitor setup is whichever screen
        // happens to be leftmost, not the one the application is on. The prompt opened on
        // the wrong monitor for exactly that reason. It is moved onto the main window's
        // monitor once that window exists; see ParkBesideAsync.
        _host = visible
            ? new Window
            {
                Title = "נט המשפט — הקלטה",
                Width = 1400,
                Height = 950,
                Left = 40,
                Top = 40,
                Content = content,
            }
            : new Window
            {
                Width = 1280,
                Height = 900,
                WindowStyle = WindowStyle.None,
                ShowInTaskbar = false,
                ShowActivated = false,
                Left = 0,
                Top = SystemParameters.VirtualScreenHeight + 200,
                Content = content,
            };
    }

    /// <param name="card">
    /// The certificate to answer client-certificate requests with. Null for the public and the
    /// national-identity engines, which never answer one — see <see cref="_kind"/>.
    /// </param>
    public async Task InitialiseAsync(CardCertificate? card)
    {
        _card = _kind == PortalEngineKind.Card ? card : null;

        await _dispatcher.InvokeAsync(async () =>
        {
            _host.Show();

            if (!_visible)
            {
                // Re-applied after Show(): WPF can reposition a window as it is realised.
                _host.Top = SystemParameters.VirtualScreenHeight + 200;

                // Parked under the application's own monitor rather than under the virtual
                // desktop's origin, so the PIN prompt it raises opens on the screen the
                // lawyer is actually looking at. Still below every monitor's bottom edge,
                // so it is no more visible than it was.
                var main = Application.Current?.MainWindow;
                if (main is not null && main != _host && main.ActualWidth > 0)
                {
                    _host.Left = main.Left;
                    _anchor = new WindowInteropHelper(main).Handle;
                }
            }
            else
            {
                _host.Activate();
            }

            // Its own profile, always. Sharing the UI's would put portal cookies and the
            // application's own session in one place, and a corrupt profile would take both
            // down at once. The anonymous engine is kept apart again for a second reason: a
            // profile that has never held an authenticated session cannot leak one. And the
            // national-identity engine apart from both, so a session signed in one way is
            // never the session another way believes it has.
            var profile = _kind switch
            {
                PortalEngineKind.Public => "WebView2-Public",
                PortalEngineKind.NationalId => "WebView2-NationalId",
                _ => "WebView2-Portal",
            };

            _environment = await CoreWebView2Environment.CreateAsync(
                userDataFolder: Path.Combine(AppPaths.Root, profile));

            await _web.EnsureCoreWebView2Async(_environment);
            var core = _web.CoreWebView2;

            // Answer the certificate request ourselves. Left alone, Chromium opens a
            // chooser — from a window parked off the desktop, which is an invisible modal.
            core.ClientCertificateRequested += (_, args) =>
            {
                // The public and national-identity engines answer "none", every time, without
                // looking.
                //
                // Not "no match found" — refused on purpose. The public site does not ask,
                // but if some path on it ever did, offering the lawyer's certificate would
                // silently turn an anonymous read into an identified one and write it into
                // the court's own access log under their name. A national-identity installation
                // promised to work with no card at all, and a certificate picked here would be a
                // card it did not know it was using. There is nothing here that could ever select
                // a certificate, which is stronger than there being nothing that happens to.
                if (_kind != PortalEngineKind.Card)
                {
                    args.Cancel = true;
                    args.Handled = true;
                    return;
                }

                // Only נט המשפט. A server elsewhere that asks for a client certificate and names
                // the CA that issued the card would otherwise be handed it — silently, if the
                // middleware still holds the PIN — and learn the lawyer's name and ID number
                // from it. docs/SECURITY-AUDIT.md, S5.
                if (!NavigationPolicy.MayPresentCard(args.Host))
                {
                    PortalLog.Write($"שרת שאינו נט המשפט ({args.Host}) ביקש את תעודת הכרטיס — הבקשה סורבה.");
                    args.Cancel = true;
                    args.Handled = true;
                    return;
                }

                var match = FindOurCertificate(args.MutuallyTrustedCertificates);

                // The moment just before the site's PIN prompt: the site asked for a certificate
                // and was handed ours, and the key provider is about to ask for the code. A
                // recording without this line cannot tell "the second prompt never came" from
                // "the site never asked".
                DiagnosticRecording.Write(
                    "אתר",
                    $"האתר ביקש תעודה ({args.Host}) · הוצעו {args.MutuallyTrustedCertificates.Count}" +
                    $" · {(match is not null ? "נמסרה התעודה שנבחרה — כאן אמור להיפתח חלון הקוד השני" : "התעודה שנבחרה לא נמצאה ביניהן — הבקשה בוטלה")}.");

                if (match is not null)
                {
                    args.SelectedCertificate = match;
                    args.Handled = true;
                    CertificateRequests++;
                }
                else
                {
                    // Cancelling beats an invisible dialog: the caller gets a failed
                    // navigation it can report rather than a silent hang. But it is worth
                    // saying what was on offer — a cancelled request fails the handshake
                    // instantly with no status, which reads as a network fault.
                    LastCertificateProblem =
                        $"התעודה לא נמצאה מבין {args.MutuallyTrustedCertificates.Count} שהשרת קיבל: " +
                        // Issuers, not subjects: a subject names a person and carries an ID number,
                        // and this line ends up in diagnostics that get shared. Which authority
                        // issued what was on offer is the part that explains the failure.
                        // docs/SECURITY-AUDIT.md, S14.
                        string.Join(" | ", args.MutuallyTrustedCertificates.Select(c => $"מנפיק: {c.Issuer}"));

                    args.Cancel = true;
                    args.Handled = true;
                }
            };

            // The card and public engines never leave נט המשפט either. A redirect, a link or a
            // script on a page there could otherwise take an engine holding a session — or the
            // card — anywhere, and the collectors that read the next page would store whatever
            // it said as if נט המשפט had said it. The national-identity engine has its own
            // guard, below, because leaving means something more specific for it.
            if (_kind != PortalEngineKind.NationalId)
            {
                core.NavigationStarting += (_, args) =>
                {
                    if (NavigationPolicy.EngineMayNavigate(args.Uri)) return;

                    args.Cancel = true;
                    PortalLog.Write($"ניווט אל {HostOf(args.Uri)} נחסם — המנוע אינו יוצא מנט המשפט.");
                };
            }

            // Nothing downloads unless DownloadAsync asked for it. Left to WebView2, a download a
            // page starts by itself is saved silently into the lawyer's Downloads folder, from a
            // window nobody can see.
            core.DownloadStarting += (_, args) =>
            {
                if (_expectedDownload is not null) return;

                args.Cancel = true;
                args.Handled = true;
                PortalLog.Write($"הורדה שלא התבקשה מ־{HostOf(args.DownloadOperation.Uri)} בוטלה.");
            };

            // The national-identity engine never leaves נט המשפט on its own.
            //
            // A session that has ended is answered with a redirect to the sign-in service, and a
            // hidden browser that followed it would land, by itself, on a page that can raise a
            // passkey or Windows Hello prompt out of nowhere — the unrequested prompt this
            // application refuses to make for the card's PIN, in another form. So the redirect is
            // cancelled, the navigation that caused it throws PortalSignInRequiredException, and
            // the sign-in window opens only when the lawyer presses the button that asks for it.
            if (_kind == PortalEngineKind.NationalId)
            {
                core.NavigationStarting += (_, args) =>
                {
                    if (_signingIn) return;

                    if (Uri.TryCreate(args.Uri, UriKind.Absolute, out var target)
                        && (target.Scheme == "about" || PortalRoots.IsCourtHost(target)))
                    {
                        return;
                    }

                    args.Cancel = true;
                    Interlocked.Exchange(ref _sentToSignIn, 1);

                    // Known now, not at the next navigation. The redirect can come after the
                    // navigation that caused it has already completed — my.policy loads, then
                    // sends the browser on — so a flag read only by that navigation was left
                    // behind for the next one. On 13.9 the next one was the first page after a
                    // successful sign-in, which was then reported as needing another.
                    _signInRequired = true;

                    PortalLog.Write(
                        $"הזדהות לאומית: ניווט אל {HostOf(args.Uri)} נחסם — הכניסה אינה בתוקף, " +
                        "וחלון כניסה נפתח רק בלחיצה.");
                };
            }

            core.Settings.AreDevToolsEnabled = _visible;
            core.Settings.AreDefaultContextMenusEnabled = _visible;
            // A dialog from a window nobody can see would block forever with nobody able
            // to dismiss it. When a person is driving, they can answer it.
            core.Settings.AreDefaultScriptDialogsEnabled = _visible;
            // Take a new window into this one — but only when nobody is watching.
            //
            // Headless, a refused popup makes a click look like a screen that silently
            // failed to load, so the target is loaded here instead and there is no user to
            // own a second window anyway.
            //
            // With a person driving, that same redirect is destructive: opening a document
            // replaces the list they were working through, and they cannot get back to it
            // to open the next one. A live recording session was cut short by exactly
            // that. Visible, a popup stays a popup.
            if (!_visible)
            {
                core.NewWindowRequested += (_, args) =>
                {
                    args.Handled = true;

                    // Loaded into this engine only when it is נט המשפט; otherwise refused
                    // outright, with no window at all.
                    if (!NavigationPolicy.EngineMayOpen(args.Uri))
                    {
                        PortalLog.Write($"חלון אל {HostOf(args.Uri)} נחסם — המנוע אינו יוצא מנט המשפט.");
                        return;
                    }

                    args.NewWindow = core;
                    NewWindowsRedirected++;
                };
            }
            else
            {
                // A real second window, and one we can still see into.
                //
                // Letting Chromium open the popup by itself gives the lawyer their window
                // back but puts the popup outside the recording: a popup gets its own
                // engine, and the recorder is attached to this one. That is exactly how a
                // live session captured the click that opens a document and none of the
                // traffic that actually fetches it.
                core.NewWindowRequested += async (_, args) =>
                {
                    var deferral = args.GetDeferral();
                    try
                    {
                        args.NewWindow = await OpenRecordedPopupAsync();
                        args.Handled = true;
                        NewWindowsRedirected++;
                    }
                    catch
                    {
                        // Better an unrecorded popup than none: the lawyer keeps working,
                        // and the gap shows up as missing traffic rather than as a click
                        // that appears to do nothing.
                    }
                    finally
                    {
                        deferral.Complete();
                    }
                };
            }

            IsReady = true;
        }).Task.Unwrap().ConfigureAwait(false);
    }

    /// <summary>
    /// Opens the sign-in window, waits for the lawyer to sign in with הזדהות לאומית, and parks the
    /// window again.
    /// </summary>
    /// <remarks>
    /// The window opens on the public home page, and **the lawyer presses "הזדהות לאומית"
    /// themselves** — the one route into the sign-in service that has been seen working. The
    /// application does not click it, does not fill anything in, and runs no script while the
    /// window is on the sign-in service: <see cref="EnsureReady"/> refuses every other call for
    /// as long as it is open.
    ///
    /// It completes when the window settles on a court application page that is not the public
    /// site — three quiet seconds after the last navigation, so a chain of redirects on the way
    /// back is not mistaken for its end. Only then is the page asked one thing: whether the
    /// identity selector is there, and how many identities it offers. What that means is decided
    /// by <see cref="PortalSessionClassifier"/>, not here.
    ///
    /// Closing the window, the timeout and cancellation all end it as not completed.
    /// </remarks>
    public async Task<NationalIdSignInOutcome> ShowSignInAsync(
        TimeSpan timeout, CancellationToken cancellationToken = default)
    {
        if (_kind != PortalEngineKind.NationalId)
        {
            throw new InvalidOperationException("חלון כניסה קיים רק במנוע ההזדהות הלאומית.");
        }

        if (!IsReady)
        {
            throw new PortalUnavailableException("הדפדפן לנט המשפט אינו מוכן.");
        }

        // Exclusive: no collection may navigate this browser while the lawyer is signing in on it.
        await _oneAtATime.WaitAsync(cancellationToken).ConfigureAwait(false);

        var route = new List<string>();

        // Whether the page the window last settled on belongs to a verified application root.
        // Touched only on the dispatcher.
        var onVerifiedRoot = false;
        var result = new TaskCompletionSource<NationalIdSignInOutcome>(
            TaskCreationOptions.RunContinuationsAsynchronously);

        CoreWebView2? core = null;
        DispatcherTimer? settle = null;
        EventHandler<CoreWebView2NavigationStartingEventArgs>? starting = null;
        EventHandler<CoreWebView2NavigationCompletedEventArgs>? completed = null;
        System.ComponentModel.CancelEventHandler? closing = null;

        IReadOnlyList<string> RouteSoFar()
        {
            lock (route) return [.. route];
        }

        try
        {
            await _dispatcher.InvokeAsync(() =>
            {
                core = _web.CoreWebView2;
                _signingIn = true;

                settle = new DispatcherTimer(DispatcherPriority.Normal, _dispatcher)
                {
                    Interval = TimeSpan.FromSeconds(3),
                };

                settle.Tick += async (_, _) =>
                {
                    settle.Stop();

                    // Only on a court page. The sign-in service's own pages are never asked
                    // anything — the settle timer is started only from a court page, and a
                    // navigation away from it stops the timer before it can fire.
                    if (!PortalRoots.IsCourtHost(core.Source)) return;

                    // Settled on a court page that is not the application: an SSO hop that
                    // stopped. Seen live on 13.9 — securesso/ssoauth answering with F5's own
                    // "Error Page" — and it used to be reported as a completed sign-in three
                    // seconds later. It is what it is: a sign-in that did not finish, said in
                    // words, with the page named, and nothing read from it.
                    if (!onVerifiedRoot)
                    {
                        var title = core.DocumentTitle;

                        result.TrySetResult(new NationalIdSignInOutcome(
                            false, core.Source, title, null, null, RouteSoFar(),
                            $"הכניסה נעצרה בדף של נט המשפט שאינו האפליקציה ({HostAndPathOf(core.Source)}" +
                            (string.IsNullOrWhiteSpace(title) ? ")" : $", \"{title}\")") +
                            ". נסו להיכנס שוב."));
                        return;
                    }

                    bool? present = null;
                    int? options = null;

                    try
                    {
                        var raw = await core.ExecuteScriptAsync(
                            "(() => { const s = [...document.querySelectorAll('select')].find((x) => " +
                            "(x.id || '').indexOf('ddlUserIdentityType') > -1 || " +
                            "(x.name || '').indexOf('ddlUserIdentityType') > -1); " +
                            "return JSON.stringify({ present: !!s, options: s ? s.options.length : 0 }); })()");

                        using var parsed = JsonDocument.Parse(JsonSerializer.Deserialize<string>(raw) ?? "{}");
                        present = parsed.RootElement.GetProperty("present").GetBoolean();
                        options = present == true ? parsed.RootElement.GetProperty("options").GetInt32() : null;
                    }
                    catch
                    {
                        // Could not ask. Left null — which the classifier reads as unknown, not
                        // as present and not as absent.
                    }

                    result.TrySetResult(new NationalIdSignInOutcome(
                        true, core.Source, core.DocumentTitle, present, options, RouteSoFar(), null));
                };

                starting = (_, args) =>
                {
                    lock (route) route.Add(args.Uri);
                    settle.Stop();
                };

                completed = (_, _) =>
                {
                    if (!PortalRoots.IsCourtHost(core.Source)) return;

                    var root = PortalSessionClassifier.LandingRoot(core.Source);

                    // Still on the public site: the sign-in has not begun, or it came back
                    // refused. Nothing to settle on.
                    if (string.Equals(
                            root,
                            PortalSessionClassifier.LandingRoot(PortalRoots.PublicRoot),
                            StringComparison.OrdinalIgnoreCase))
                    {
                        return;
                    }

                    // The application answers in three quiet seconds. Anything else on a court
                    // host is given longer before it counts as stopped, because the SSO hops pass
                    // through court pages on their way to and from the sign-in service.
                    onVerifiedRoot = root is not null && PortalRoots.VerifiedNationalIdRoots.Any(v =>
                        string.Equals(PortalSessionClassifier.LandingRoot(v), root, StringComparison.OrdinalIgnoreCase));

                    settle.Stop();
                    settle.Interval = onVerifiedRoot ? TimeSpan.FromSeconds(3) : TimeSpan.FromSeconds(15);
                    settle.Start();
                };

                closing = (_, e) =>
                {
                    // The window belongs to the engine and outlives this sign-in, so it is parked
                    // rather than closed.
                    e.Cancel = true;
                    result.TrySetResult(new NationalIdSignInOutcome(
                        false, core.Source, core.DocumentTitle, null, null, RouteSoFar(),
                        "החלון נסגר לפני שהכניסה הסתיימה."));
                };

                core.NavigationStarting += starting;
                core.NavigationCompleted += completed;
                _host.Closing += closing;

                // Every sign-in starts from no session at all.
                //
                // A session that has ended leaves its cookies behind, and a navigation that was
                // stopped on its way to the sign-in service leaves F5's access policy half
                // started on the server. The next sign-in then never reaches the sign-in service:
                // securesso/ssoauth answers with its own "Error Page" instead. Seen live on 13.9,
                // right after a check had tried the old session. A window is only ever opened
                // because there is no usable session, so there is nothing here worth keeping.
                core.CookieManager.DeleteAllCookies();

                ShowForSignIn();
                core.Navigate(PortalRoots.PublicHome);
            }).Task.ConfigureAwait(false);

            using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            limit.CancelAfter(timeout);

            await using var registration = limit.Token.Register(() =>
                result.TrySetResult(new NationalIdSignInOutcome(
                    false, null, null, null, null, RouteSoFar(),
                    cancellationToken.IsCancellationRequested
                        ? "הכניסה בוטלה."
                        : "הכניסה לא הסתיימה בזמן שהוקצב.")));

            var outcome = await result.Task.ConfigureAwait(false);

            // Only a window that came back clears it. Closing the window over an ended session
            // leaves the session ended.
            if (outcome.Completed)
            {
                _signInRequired = false;
                Interlocked.Exchange(ref _sentToSignIn, 0);
            }

            PortalLog.Write(
                $"הזדהות לאומית: חלון הכניסה {(outcome.Completed ? "הסתיים" : "לא הושלם")} — " +
                $"{PortalAddress.WithoutQuery(outcome.LandingUrl) ?? "אין דף"}" +
                (outcome.IdentitySelectorPresent is { } s ? $"; בורר זהויות: {(s ? $"{outcome.IdentityOptions} אפשרויות" : "אין")}" : "") +
                (outcome.Problem is not null ? $"; {outcome.Problem}" : ""));

            return outcome;
        }
        finally
        {
            await _dispatcher.InvokeAsync(() =>
            {
                settle?.Stop();

                if (core is not null)
                {
                    if (starting is not null) core.NavigationStarting -= starting;
                    if (completed is not null) core.NavigationCompleted -= completed;
                }

                if (closing is not null) _host.Closing -= closing;

                ParkAfterSignIn();
                _signingIn = false;
            }).Task.ConfigureAwait(false);

            _oneAtATime.Release();
        }
    }

    /// <summary>Brings the parked window on screen, framed, over the application.</summary>
    private void ShowForSignIn()
    {
        if (_signInNotice is not null) _signInNotice.Visibility = Visibility.Visible;

        _host.Title = "כניסה לנט המשפט — הזדהות לאומית";
        _host.WindowStyle = WindowStyle.SingleBorderWindow;
        _host.ShowInTaskbar = true;
        _host.Width = 1100;
        _host.Height = 860;

        var main = Application.Current?.MainWindow;

        if (main is not null && main != _host && main.ActualWidth > 0)
        {
            _host.Left = main.Left + Math.Max(0, (main.ActualWidth - _host.Width) / 2);
            _host.Top = main.Top + Math.Max(0, (main.ActualHeight - _host.Height) / 2);
        }
        else
        {
            var area = SystemParameters.WorkArea;
            _host.Left = area.Left + Math.Max(0, (area.Width - _host.Width) / 2);
            _host.Top = area.Top + Math.Max(0, (area.Height - _host.Height) / 2);
        }

        _host.Activate();
    }

    /// <summary>Puts the window back where the hidden engine lives: framed-less, off every screen.</summary>
    private void ParkAfterSignIn()
    {
        if (_signInNotice is not null) _signInNotice.Visibility = Visibility.Collapsed;

        _host.WindowStyle = WindowStyle.None;
        _host.ShowInTaskbar = false;
        _host.Width = 1280;
        _host.Height = 900;
        _host.Top = SystemParameters.VirtualScreenHeight + 200;

        var main = Application.Current?.MainWindow;
        if (main is not null && main != _host && main.ActualWidth > 0) _host.Left = main.Left;
    }

    /// <summary>Starts recording the network, and returns the recorder.</summary>
    public async Task<PortalRecorder> StartRecordingAsync()
    {
        EnsureReady();

        return await _dispatcher.InvokeAsync(async () =>
        {
            _recorder = new PortalRecorder();
            await _recorder.AttachAsync(_web.CoreWebView2);
            return _recorder;
        }).Task.Unwrap().ConfigureAwait(false);
    }

    /// <summary>
    /// Opens a popup in its own window, wired to the same certificate and the same
    /// recording.
    /// </summary>
    private async Task<CoreWebView2> OpenRecordedPopupAsync()
    {
        var web = new WebView2();
        var window = new Window
        {
            Title = "נט המשפט — מסמך",
            Width = 1200,
            Height = 900,
            Content = web,
        };

        window.Show();
        _popups.Add(window);

        await web.EnsureCoreWebView2Async(_environment);
        var core = web.CoreWebView2;

        // The popup does its own TLS and so raises its own certificate request. Left
        // unanswered it opens a chooser, and the document never arrives.
        //
        // The same rules as the main engine: only the card engine, only נט המשפט, and always
        // answered. Returning without handling it would show Chromium's own certificate
        // chooser, listing the lawyer's certificates to whatever page asked.
        core.ClientCertificateRequested += (_, args) =>
        {
            args.Handled = true;

            var match = _kind == PortalEngineKind.Card && NavigationPolicy.MayPresentCard(args.Host)
                ? FindOurCertificate(args.MutuallyTrustedCertificates)
                : null;

            if (match is null)
            {
                args.Cancel = true;
                return;
            }

            args.SelectedCertificate = match;
            CertificateRequests++;
        };

        core.NavigationStarting += (_, args) =>
        {
            if (NavigationPolicy.EngineMayNavigate(args.Uri)) return;
            args.Cancel = true;
            PortalLog.Write($"ניווט בחלון קופץ אל {HostOf(args.Uri)} נחסם.");
        };

        if (_recorder is not null) await _recorder.AttachAsync(core);

        return core;
    }

    /// <summary>
    /// Waits until the person closes the window.
    ///
    /// The window is the control during a recording: only the lawyer knows when they have
    /// opened everything worth recording, so closing it is how they say "done".
    /// </summary>
    public Task WaitForCloseAsync()
    {
        var closed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        _dispatcher.Invoke(() => _host.Closed += (_, _) =>
        {
            // Popups go with it. Otherwise closing the main window ends the recording
            // while document windows are still open, and the session appears to hang.
            foreach (var popup in _popups.ToArray())
            {
                try { popup.Close(); } catch { }
            }

            closed.TrySetResult();
        });

        return closed.Task;
    }

    /// <summary>
    /// How long a script, or a hand-off to the browser's thread, may take before the page is
    /// called stuck.
    /// </summary>
    /// <remarks>
    /// The navigation timeouts below only ever covered the wait for the page to load — never
    /// the call that starts it. On 21.10 a postback's click script did not come back, and with
    /// nothing timing it the sync sat inside it for five minutes with not a line in the log,
    /// holding the card lock, until the lawyer closed the application. A script that has not
    /// answered in a minute is not going to.
    /// </remarks>
    internal static readonly TimeSpan ScriptLimit = TimeSpan.FromSeconds(60);

    public async Task<PortalPage> NavigateAsync(string url, CancellationToken cancellationToken = default)
    {
        EnsureReady();
        await _oneAtATime.WaitAsync(cancellationToken).ConfigureAwait(false);

        // A navigation is where the card handshake happens, and the handshake is what
        // raises the PIN prompt. Watched for its duration so the prompt lands on the
        // application's monitor with the keyboard in it.
        using var pin = PinPromptPlacement.Watch(_anchor);
        var certificatesBefore = CertificateRequests;

        try
        {
            BeginNationalIdNavigation();

            var completion = new TaskCompletionSource<PortalPage>(
                TaskCreationOptions.RunContinuationsAsynchronously);

            await _dispatcher.InvokeAsync(() =>
            {
                var core = _web.CoreWebView2;

                void OnCompleted(object? _, CoreWebView2NavigationCompletedEventArgs args)
                {
                    core.NavigationCompleted -= OnCompleted;
                    completion.TrySetResult(new PortalPage(
                        core.Source,
                        (int)args.HttpStatusCode,
                        Blocked: false,
                        Title: core.DocumentTitle,
                        ErrorStatus: args.IsSuccess ? null : args.WebErrorStatus.ToString()));
                }

                core.NavigationCompleted += OnCompleted;
                core.Navigate(url);
            }).Task.WaitAsync(ScriptLimit, cancellationToken).OrStuck($"ניווט אל {url}").ConfigureAwait(false);

            // The portal is slow and WebForms pages postback more than once; a navigation
            // that has not settled in two minutes is not going to.
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromMinutes(2));
            await using var registration = timeout.Token.Register(() =>
                completion.TrySetException(new PortalUnavailableException(
                    $"הדף בפורטל לא נטען בזמן סביר: {url}")));

            var page = await completion.Task.ConfigureAwait(false);

            ThrowIfSentToSignIn(page.Url);

            // Whether the card was reached at all, which is what decides if a missing PIN
            // prompt is worth reporting.
            pin.CardWasUsed = CertificateRequests > certificatesBefore;

            // The WAF answers a rejection with a normal-looking page and a 200, so status
            // alone cannot tell content from refusal.
            var blocked = await IsBlockedAsync().ConfigureAwait(false);
            return page with { Blocked = blocked };
        }
        finally
        {
            _oneAtATime.Release();
        }
    }

    public async Task<PortalPage> PostBackAsync(
        string target, string argument = "", CancellationToken cancellationToken = default)
    {
        EnsureReady();
        await _oneAtATime.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            BeginNationalIdNavigation();

            var completion = new TaskCompletionSource<PortalPage>(
                TaskCreationOptions.RunContinuationsAsynchronously);

            // Both values reach the page as JSON literals, so a target carrying a quote
            // cannot break out of the script it is embedded in.
            var targetLiteral = JsonSerializer.Serialize(target);
            var argumentLiteral = JsonSerializer.Serialize(argument);

            // Clicks the real element in preference to calling __doPostBack ourselves.
            //
            // Calling __doPostBack directly runs only the postback and skips everything
            // else the element's own handler does first — retargeting the form, opening a
            // window, setting hidden fields. A live run showed the cost: the postback
            // fired, the server answered, and the browser came back to the home page
            // having gone nowhere. Clicking runs what the page actually intends.
            //
            // __doPostBack remains the fallback for a target with no element behind it,
            // and a direct form submit the fallback after that.
            //
            // The element is matched on target AND argument, and this is not a nicety.
            // A grid renders one anchor per row, every one of them carrying the same
            // target — SearchResultsDG:btnCase — and differing only in the argument,
            // which is the row's own id. Matching on the target alone found the first
            // anchor in the document, which is the first row, whichever case that was:
            // a live sync asked for 80001-05-26 and opened 11001-01-26, and the screens
            // that followed were filled with the wrong case's data, correctly labelled.
            // When an argument is given and no element carries exactly that pair, the
            // postback is issued directly rather than by clicking a near-miss — the
            // server reads __EVENTARGUMENT and opens the right row; the wrong anchor
            // opens the wrong case.
            var script =
                "(() => {" +
                $"  const target = {targetLiteral};" +
                $"  const argument = {argumentLiteral};" +
                "  const docs = [];" +
                "  const walk = (w, d) => {" +
                "    if (d > 4) return;" +
                "    let doc = null;" +
                "    try { doc = w.document; } catch (e) { return; }" +
                "    if (!doc) return;" +
                "    docs.push({ doc, win: w });" +
                "    for (let i = 0; i < w.frames.length; i++) { try { walk(w.frames[i], d + 1); } catch (e) {} }" +
                "  };" +
                "  walk(window, 0);" +
                // What a candidate's own handler would post. Parsed rather than
                // substring-matched, so spacing and quote style in the markup do not
                // matter and an argument that happens to be a prefix of another cannot
                // match it.
                "  const parse = (e) => {" +
                "    const src = (e.getAttribute('href') || '') + ' ' + (e.getAttribute('onclick') || '');" +
                "    const m = src.match(/__doPostBack\\(\\s*['\"]([^'\"]+)['\"]\\s*(?:,\\s*['\"]([^'\"]*)['\"])?\\s*\\)/);" +
                "    return m ? { target: m[1], argument: m[2] || '' } : null;" +
                "  };" +
                "  const anchors = docs.flatMap(({ doc }) =>" +
                "    [...doc.querySelectorAll('[href*=\"__doPostBack\"], [onclick*=\"__doPostBack\"]')]);" +
                "  const exact = anchors.find((e) => {" +
                "    const p = parse(e); return p && p.target === target && p.argument === argument;" +
                "  });" +
                "  if (exact) { exact.click(); return 'click'; }" +
                "  if (!argument) {" +
                // With no argument to tell rows apart, the target alone identifies the
                // control — a menu item, a search button.
                "    const byTarget = anchors.find((e) => { const p = parse(e); return p && p.target === target; });" +
                "    if (byTarget) { byTarget.click(); return 'click'; }" +
                // A submit input is not a __doPostBack anchor. The case list's search
                // button is exactly that, so a target has to be resolvable by name too.
                // ASP.NET renders a control's UniqueID (Header1$UpperMenu1$btnMyCases)
                // into the DOM as its ClientID with underscores. The same menu comes back
                // as anchors carrying __doPostBack on one render and as plain buttons
                // carrying only an id on another, so both spellings have to resolve.
                "    const clientId = target.split('$').join('_');" +
                "    for (const { doc } of docs) {" +
                "      const named = [...doc.querySelectorAll('[name], [id]')]" +
                "        .find((e) => e.name === target || e.id === target || e.id === clientId);" +
                // Only what a click actually activates. A <select> matches its control by
                // id like anything else, and clicking one does nothing at all: the page
                // posts back from its change handler, so the click returned "delivered",
                // no navigation ever followed, and the caller waited out the full two
                // minutes before reporting that the page had not responded. Anything that
                // is not clickable falls through to __doPostBack below, which is what the
                // element's own handler would have called.
                "      const clickable = named && /^(a|button)$/i.test(named.tagName)" +
                "        || (named && named.tagName === 'INPUT'" +
                "            && /^(submit|button|image)$/i.test(named.type || ''));" +
                "      if (clickable) { named.click(); return 'click-named'; }" +
                "    }" +
                "  }" +
                "  for (const { win } of docs) {" +
                "    if (typeof win.__doPostBack === 'function') { win.__doPostBack(target, argument); return 'postback'; }" +
                "  }" +
                "  const form = document.forms[0];" +
                "  if (!form) return 'no-form';" +
                "  const t = document.getElementById('__EVENTTARGET');" +
                "  const a = document.getElementById('__EVENTARGUMENT');" +
                "  if (t) t.value = target;" +
                "  if (a) a.value = argument;" +
                "  form.submit();" +
                "  return 'form-submit';" +
                "})()";

            await _dispatcher.InvokeAsync(async () =>
            {
                var core = _web.CoreWebView2;

                void OnCompleted(object? _, CoreWebView2NavigationCompletedEventArgs args)
                {
                    core.NavigationCompleted -= OnCompleted;
                    completion.TrySetResult(new PortalPage(
                        core.Source, (int)args.HttpStatusCode, Blocked: false, Title: core.DocumentTitle,
                        ErrorStatus: args.IsSuccess ? null : args.WebErrorStatus.ToString()));
                }

                core.NavigationCompleted += OnCompleted;

                // How the postback was actually delivered. "click" means the element's own
                // handler ran; "postback" means we called __doPostBack past it. When a
                // screen fails to appear, that difference is the first thing to check.
                LastPostBackMethod = (await core.ExecuteScriptAsync(script))?.Trim('"');
            }).Task.Unwrap().WaitAsync(ScriptLimit, cancellationToken).OrStuck($"postback {target}").ConfigureAwait(false);

            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromMinutes(2));
            await using var registration = timeout.Token.Register(() =>
                completion.TrySetException(new PortalUnavailableException(
                    $"הדף לא הגיב ל-postback בזמן סביר: {target}")));

            var page = await completion.Task.ConfigureAwait(false);

            ThrowIfSentToSignIn(page.Url);

            return page with { Blocked = await IsBlockedAsync().ConfigureAwait(false) };
        }
        finally
        {
            _oneAtATime.Release();
        }
    }

    public async Task<string> EvaluateAsync(string script, CancellationToken cancellationToken = default)
    {
        EnsureReady();
        cancellationToken.ThrowIfCancellationRequested();

        var result = await _dispatcher.InvokeAsync(
            () => _web.CoreWebView2.ExecuteScriptAsync(script)).Task.Unwrap()
            .WaitAsync(ScriptLimit, cancellationToken).OrStuck("קריאת הדף").ConfigureAwait(false);

        // ExecuteScriptAsync returns the value JSON-encoded, so a string result arrives
        // as a quoted, escaped JSON string. Callers want the value, not its encoding.
        return JsonSerializer.Deserialize<string>(result) ?? result;
    }

    /// <inheritdoc />
    public async Task<string> EvaluateAsyncScript(
        string script, TimeSpan timeout, CancellationToken cancellationToken = default)
    {
        EnsureReady();

        // A slot named from here, not from the page. Two collections running against one
        // browser must not read each other's answers, and a name the page could predict is
        // a name the page could occupy.
        var slot = "ahabal_" + Guid.NewGuid().ToString("N");

        // The script's promise is started and its outcome parked on the slot. Errors are
        // captured rather than thrown into a void: an XHR that fails inside a detached
        // async function otherwise leaves the caller waiting out the whole timeout with
        // nothing to say about why.
        var starter =
            "(() => {" +
            $"  window['{slot}'] = {{ settled: false }};" +
            "  (async () => {" +
            "    try {" +
            $"      const value = await ({script});" +
            $"      window['{slot}'] = {{ settled: true, ok: true, value }};" +
            "    } catch (e) {" +
            $"      window['{slot}'] = {{ settled: true, ok: false, error: String(e) }};" +
            "    }" +
            "  })();" +
            "  return 'started';" +
            "})()";

        await _dispatcher.InvokeAsync(
            () => _web.CoreWebView2.ExecuteScriptAsync(starter)).Task.Unwrap()
            .WaitAsync(ScriptLimit, cancellationToken).OrStuck("הפעלת בקשה מתוך הדף").ConfigureAwait(false);

        var deadline = DateTimeOffset.UtcNow + timeout;

        while (DateTimeOffset.UtcNow < deadline)
        {
            cancellationToken.ThrowIfCancellationRequested();
            await Task.Delay(TimeSpan.FromMilliseconds(250), cancellationToken).ConfigureAwait(false);

            var raw = await _dispatcher.InvokeAsync(() => _web.CoreWebView2.ExecuteScriptAsync(
                $"JSON.stringify(window['{slot}'] || {{ settled: false }})")).Task.Unwrap()
                .WaitAsync(ScriptLimit, cancellationToken).OrStuck("בדיקת בקשה מתוך הדף").ConfigureAwait(false);

            var json = JsonSerializer.Deserialize<string>(raw) ?? raw;
            using var parsed = JsonDocument.Parse(json);
            var root = parsed.RootElement;

            if (!root.GetProperty("settled").GetBoolean()) continue;

            // Freed as soon as it is read. A page that navigates loses these anyway, but a
            // long-lived page collecting many documents would otherwise accumulate them.
            await _dispatcher.InvokeAsync(() => _web.CoreWebView2.ExecuteScriptAsync(
                $"delete window['{slot}']")).Task.Unwrap()
                .WaitAsync(ScriptLimit, cancellationToken).OrStuck("ניקוי בקשה מתוך הדף").ConfigureAwait(false);

            if (!root.GetProperty("ok").GetBoolean())
            {
                throw new PortalUnavailableException(
                    $"הסקריפט בדף נכשל: {root.GetProperty("error").GetString()}");
            }

            return root.TryGetProperty("value", out var value)
                ? value.GetRawText()
                : "null";
        }

        throw new PortalUnavailableException("הבקשה מתוך הדף לא הסתיימה בזמן שהוקצב.");
    }

    /// <inheritdoc />
    public async Task<PortalDownload> DownloadAsync(
        string url, string destinationPath, CancellationToken cancellationToken = default)
    {
        EnsureReady();
        await _oneAtATime.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            BeginNationalIdNavigation();

            var completion = new TaskCompletionSource<PortalDownload>(
                TaskCreationOptions.RunContinuationsAsynchronously);

            Directory.CreateDirectory(Path.GetDirectoryName(destinationPath)!);

            await _dispatcher.InvokeAsync(() =>
            {
                var core = _web.CoreWebView2;

                void OnDownloadStarting(object? _, CoreWebView2DownloadStartingEventArgs args)
                {
                    core.DownloadStarting -= OnDownloadStarting;
                    _expectedDownload = null;

                    // The next download is not necessarily the one asked for. Only a file from
                    // נט המשפט is written into the archive.
                    if (!NavigationPolicy.IsExpectedDownload(args.DownloadOperation.Uri))
                    {
                        args.Cancel = true;
                        args.Handled = true;
                        completion.TrySetResult(new PortalDownload(
                            false, null, 0, $"התקבלה הורדה ממקור לא צפוי ({HostOf(args.DownloadOperation.Uri)})."));
                        return;
                    }

                    // Where it goes is ours to decide, not the browser's downloads folder:
                    // these are privileged court documents and they belong in the archive.
                    args.ResultFilePath = destinationPath;
                    args.Handled = true;   // no download UI from a window nobody can see

                    var operation = args.DownloadOperation;

                    operation.StateChanged += (_, _) =>
                    {
                        switch (operation.State)
                        {
                            case CoreWebView2DownloadState.Completed:
                                var path = operation.ResultFilePath;
                                var bytes = File.Exists(path) ? new FileInfo(path).Length : 0;

                                // A zero-byte result is a failure wearing a document's
                                // name. Reported as one rather than filed in the archive.
                                completion.TrySetResult(bytes > 0
                                    ? new PortalDownload(true, path, bytes, null)
                                    : new PortalDownload(false, null, 0, "ההורדה הסתיימה ריקה."));
                                break;

                            case CoreWebView2DownloadState.Interrupted:
                                completion.TrySetResult(new PortalDownload(
                                    false, null, 0,
                                    $"ההורדה נקטעה: {operation.InterruptReason}."));
                                break;
                        }
                    };
                }

                _expectedDownload = url;
                core.DownloadStarting += OnDownloadStarting;
                core.Navigate(url);
            }).Task.ConfigureAwait(false);

            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromMinutes(5));
            await using var registration = timeout.Token.Register(() =>
                completion.TrySetResult(new PortalDownload(
                    false, null, 0, "ההורדה לא הסתיימה בזמן שהוקצב.")));

            return await completion.Task.ConfigureAwait(false);
        }
        finally
        {
            // A download that timed out is no longer expected, whatever arrives later.
            _expectedDownload = null;
            _oneAtATime.Release();
        }
    }

    public async Task<int> WaitForRowsAsync(TimeSpan timeout, CancellationToken cancellationToken = default)
    {
        EnsureReady();

        var deadline = DateTimeOffset.UtcNow + timeout;
        var lastRowCount = 0;
        var stableFor = 0;

        while (DateTimeOffset.UtcNow < deadline)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var json = await EvaluateAsync(PortalScripts.CountRows, cancellationToken).ConfigureAwait(false);
            using var parsed = JsonDocument.Parse(json);
            var root = parsed.RootElement;

            var rows = root.GetProperty("rows").GetInt32();

            // "No records" is a real answer. Waiting it out to a timeout would turn a
            // correct empty result into an error.
            if (root.GetProperty("empty").GetBoolean() && rows == 0) return 0;

            if (rows > 0)
            {
                // Rows arrive in batches, so the first non-zero count is not the final
                // one. Wait for it to hold still before reading.
                if (rows == lastRowCount)
                {
                    if (++stableFor >= 2) return rows;
                }
                else
                {
                    stableFor = 0;
                }
                lastRowCount = rows;
            }

            await Task.Delay(500, cancellationToken).ConfigureAwait(false);
        }

        // Timed out with rows still arriving, or none ever did. Returning what we saw
        // lets the caller decide; it must not be mistaken for a settled empty page.
        throw new PortalUnavailableException(
            lastRowCount > 0
                ? $"הרשת עדיין נטענה בתום ההמתנה ({lastRowCount} שורות). ייתכן שהמידע חלקי."
                : "הרשת לא התמלאה בזמן שהוקצב. ייתכן שמבנה הדף השתנה.");
    }

    public Task<string> DescribeAsync(CancellationToken cancellationToken = default) =>
        EvaluateAsync(PortalScripts.Describe, cancellationToken);

    /// <summary>
    /// Set when a certificate request had to be cancelled, naming what was on offer.
    /// A cancelled request fails the handshake instantly and with no HTTP status, which
    /// otherwise reads as a network fault rather than a certificate mismatch.
    /// </summary>
    public string? LastCertificateProblem { get; private set; }

    /// <summary>
    /// How many times the engine has asked for a client certificate. More than one per
    /// navigation points at the browser process negotiating separately from ours.
    /// </summary>
    public int CertificateRequests { get; private set; }

    /// <summary>
    /// How many times a page asked to open a new window and was brought into this one
    /// instead. Portal menu items do this, and refusing them makes a click look like a
    /// screen that silently failed to load.
    /// </summary>
    public int NewWindowsRedirected { get; private set; }

    /// <summary>How the last postback was delivered: a real click, or __doPostBack.</summary>
    public string? LastPostBackMethod { get; private set; }

    /// <inheritdoc />
    public string? Diagnostics
    {
        get
        {
            if (_kind == PortalEngineKind.NationalId)
            {
                return $"מנוע הזדהות לאומית, ללא תעודה. אופן הלחיצה: {LastPostBackMethod ?? "—"}. " +
                       $"חלונות שהופנו פנימה: {NewWindowsRedirected}.";
            }

            var certificate = LastCertificateProblem is not null
                ? $"בקשות תעודה: {CertificateRequests}. {LastCertificateProblem}"
                : CertificateRequests == 0
                    ? "השרת לא ביקש תעודת לקוח כלל — הכשל אירע לפני שלב האימות."
                    : $"בקשות תעודה: {CertificateRequests}, כולן נענו בתעודה שלנו.";

            return $"{certificate} אופן הלחיצה: {LastPostBackMethod ?? "—"}. " +
                   $"חלונות שהופנו פנימה: {NewWindowsRedirected}.";
        }
    }

    /// <summary>
    /// Picks our card certificate out of what the server offered.
    ///
    /// Matched by thumbprint, computed from each candidate's PEM. Comparing Subject
    /// strings does not work: WebView2 formats the distinguished name differently from
    /// X509Certificate2 — different separators and component order for the same
    /// certificate — so the comparison silently never matched, every request was
    /// cancelled, and all four page loads failed instantly with HTTP 0.
    /// </summary>
    private CoreWebView2ClientCertificate? FindOurCertificate(
        IReadOnlyList<CoreWebView2ClientCertificate> offered)
    {
        var wanted = _card?.Thumbprint;
        if (string.IsNullOrEmpty(wanted)) return null;

        foreach (var candidate in offered)
        {
            try
            {
                using var parsed = System.Security.Cryptography.X509Certificates.X509Certificate2
                    .CreateFromPem(candidate.ToPemEncoding());

                if (string.Equals(parsed.Thumbprint, wanted, StringComparison.OrdinalIgnoreCase))
                {
                    return candidate;
                }
            }
            catch
            {
                // An unparseable candidate is simply not ours.
            }
        }

        return null;
    }

    private async Task<bool> IsBlockedAsync()
    {
        try
        {
            var probe = await _dispatcher.InvokeAsync(() => _web.CoreWebView2.ExecuteScriptAsync(
                "(() => /חסימת בקשה|Request Rejected/.test(document.body ? document.body.innerText : ''))()"))
                .Task.Unwrap().WaitAsync(ScriptLimit).ConfigureAwait(false);
            return probe == "true";
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// Starts a navigation of the national-identity engine clean: nothing an earlier one left
    /// behind counts against it, and none starts against a session already known to be gone.
    /// </summary>
    /// <remarks>
    /// Refusing is not caution for its own sake. A navigation sent while signed out is answered
    /// with a redirect to the sign-in service, the guard stops it halfway, and F5 is left with an
    /// access policy started and never finished — which is what turned the next sign-in into
    /// securesso's "Error Page" on 13.9. Nothing is gained by asking נט המשפט again.
    /// </remarks>
    private void BeginNationalIdNavigation()
    {
        if (_kind != PortalEngineKind.NationalId) return;

        if (_signInRequired)
        {
            throw new PortalSignInRequiredException(
                "הכניסה לנט המשפט בהזדהות לאומית אינה בתוקף. לחצו \"היכנסו\" כדי להיכנס מחדש.");
        }

        Interlocked.Exchange(ref _sentToSignIn, 0);
    }

    /// <summary>
    /// Throws when the navigation just completed was one the guard stopped from leaving נט המשפט.
    /// </summary>
    private void ThrowIfSentToSignIn(string? landedAt)
    {
        if (_kind != PortalEngineKind.NationalId) return;

        var redirected = Interlocked.Exchange(ref _sentToSignIn, 0) == 1;

        // Or it landed on a court page that is not the application at all. An ended session
        // first shows securesso's own policy page and only then, after that page has loaded,
        // sends the browser on to login.gov.il — measured on 13.9. A collector handed that
        // intermediate page would read it as a case screen that failed to load, and the case
        // would be recorded as failed for a reason that has nothing to do with it.
        var root = PortalSessionClassifier.LandingRoot(landedAt);
        var offApplication = root is not null && !PortalRoots.VerifiedNationalIdRoots.Any(v =>
            string.Equals(PortalSessionClassifier.LandingRoot(v), root, StringComparison.OrdinalIgnoreCase));

        if (!redirected && !offApplication) return;

        _signInRequired = true;

        throw new PortalSignInRequiredException(
            "נט המשפט ביקש כניסה מחדש בהזדהות לאומית. לחצו \"היכנסו\" כדי לפתוח את חלון הכניסה.");
    }

    private void EnsureReady()
    {
        if (!IsReady)
        {
            throw new PortalUnavailableException(
                _kind == PortalEngineKind.NationalId
                    ? "הדפדפן לנט המשפט אינו מוכן."
                    : "דפדפן הפורטל אינו מוכן. ודאו שהתעודה נבחרה בהגדרות ושהכרטיס מחובר.");
        }

        // See _signingIn. Nothing runs against a page the lawyer is typing credentials into.
        if (_signingIn)
        {
            throw new PortalUnavailableException(
                "כניסה לנט המשפט מתבצעת כעת בחלון נפרד. הפעולה תתאפשר כשהכניסה תסתיים.");
        }
    }

    private static string HostOf(string? address) =>
        Uri.TryCreate(address, UriKind.Absolute, out var uri) ? uri.Host : "כתובת לא מוכרת";

    /// <summary>Host and path, never the query — for words a screen shows.</summary>
    private static string HostAndPathOf(string? address) =>
        Uri.TryCreate(address, UriKind.Absolute, out var uri) ? uri.Host + uri.AbsolutePath : "כתובת לא מוכרת";

    public async ValueTask DisposeAsync()
    {
        await _dispatcher.InvokeAsync(() =>
        {
            _web.Dispose();
            _host.Close();
        }).Task.ConfigureAwait(false);

        _oneAtATime.Dispose();
    }
}

/// <summary>Turns a browser call that ran out of time into a stated failure.</summary>
internal static class StuckPage
{
    public static async Task<T> OrStuck<T>(this Task<T> task, string what)
    {
        try
        {
            return await task.ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            throw Stuck(what);
        }
    }

    public static async Task OrStuck(this Task task, string what)
    {
        try
        {
            await task.ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            throw Stuck(what);
        }
    }

    private static PortalUnavailableException Stuck(string what)
    {
        var seconds = (int)WebView2PortalBrowser.ScriptLimit.TotalSeconds;
        PortalLog.Write($"דפדפן הפורטל: לא ענה תוך {seconds} שניות — {what}.");
        return new PortalUnavailableException(
            $"הדף בנט המשפט לא הגיב תוך {seconds} שניות. אפשר לנסות שוב.");
    }
}
