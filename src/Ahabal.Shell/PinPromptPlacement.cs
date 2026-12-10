using System.Runtime.InteropServices;
using System.Text;

using Ahabal.Core.Portal;
using Ahabal.Core.Storage;

namespace Ahabal.Shell;

/// <summary>
/// Puts the smart card's PIN dialog on the screen the lawyer is looking at, and gives it
/// the keyboard.
/// </summary>
/// <remarks>
/// Two PIN prompts are raised during a sync and only one of them behaved. The first comes
/// from this process while its window is in front, so Windows opens it on that window's
/// monitor with the caret already in the field — type and go. The second comes from the
/// portal's browser engine, whose window is deliberately parked off-screen and created
/// unactivated, and the dialog inherits both of those: it opens on whichever monitor the
/// parked window's corner falls on, and it never takes focus. On a single screen nobody
/// notices. On two, the prompt appears on the other monitor while the pointer and the
/// keyboard stay with the application.
///
/// Parking the window on the right monitor fixes where it opens (see
/// <see cref="WebView2PortalBrowser"/>); this fixes the rest — the dialog is centred on the
/// same monitor as the main window and brought forward, so the next keystroke goes into it.
///
/// What this deliberately does not do is touch the PIN. It moves a window and gives it
/// focus. Nothing here reads the field, fills it, or presses a button — the code never
/// learns the PIN and the lawyer still enters every one by hand.
///
/// It also declines to steal focus. If the user has switched to another application while
/// a sync runs in the background, the prompt is left where it is: a dialog that jumps in
/// front of what someone is typing into is worse than one they have to go and find.
/// </remarks>
internal sealed class PinPromptPlacement : IDisposable
{
    /// <summary>
    /// The credential dialog's window class.
    ///
    /// Matched loosely, on purpose. "Credential Dialog Xaml Host" is what Windows 10 and 11
    /// use today, and a rename in a future build should degrade to the old behaviour rather
    /// than to moving the wrong window.
    /// </summary>
    private const string CredentialClassFragment = "Credential";

    private readonly CancellationTokenSource _stop = new();
    private readonly Task _watching;
    private readonly HashSet<nint> _placed = [];
    private readonly HashSet<nint> _knownAtStart;
    private readonly Dictionary<nint, string> _appeared = [];
    private readonly Dictionary<nint, DateTimeOffset> _openSince = [];
    private readonly Lock _gate = new();

    /// <summary>
    /// Set by the caller when the card was actually used during this navigation.
    ///
    /// It gates the diagnosis below, and only that. A handshake with no prompt is normal
    /// enough — the point is to notice a prompt that appeared and was not recognised.
    /// </summary>
    public bool CardWasUsed { get; set; }

    private PinPromptPlacement(nint anchor)
    {
        _knownAtStart = [.. TopLevelWindows().Keys];
        _watching = Task.Run(() => WatchAsync(anchor, _stop.Token));
    }

    /// <summary>
    /// Watches for a PIN prompt until the returned token is disposed.
    /// </summary>
    /// <param name="anchor">
    /// The window whose monitor the prompt belongs on — the application's main window.
    /// Zero when there is none, as in the headless collect and record modes, in which case
    /// the prompt is brought forward where Windows put it rather than moved.
    /// </param>
    public static PinPromptPlacement Watch(nint anchor)
    {
        // Lets the browser's own process raise its dialog to the front. Without it a child
        // process cannot take the foreground while ours holds it, and the prompt opens
        // behind the application.
        AllowSetForegroundWindow(ASFW_ANY);

        return new PinPromptPlacement(anchor);
    }

    private async Task WatchAsync(nint anchor, CancellationToken cancellationToken)
    {
        // Only what was raised while we were the foreground application is ours to move.
        // A prompt that belonged to something the user opened in the meantime is not.
        var ours = IsOurForeground();

        DiagnosticRecording.Write(
            "קוד",
            $"מעקב חלונות הקוד התחיל · התוכנה בחזית: {(ours ? "כן" : "לא")}.");

        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                var windows = TopLevelWindows();

                // A dialog that has gone: answered, cancelled, or closed. For a diagnostic
                // recording, which otherwise sees a prompt open and never learns its end.
                lock (_gate)
                {
                    foreach (var (handle, at) in _openSince.ToArray())
                    {
                        if (windows.ContainsKey(handle)) continue;

                        _openSince.Remove(handle);
                        DiagnosticRecording.Write(
                            "קוד",
                            $"חלון הקוד נסגר אחרי {(DateTimeOffset.UtcNow - at).TotalSeconds:0.0} שניות.");
                    }
                }

                foreach (var (handle, className) in windows)
                {
                    if (className.Contains(CredentialClassFragment, StringComparison.OrdinalIgnoreCase))
                    {
                        // Moved once. After that the window is the user's to place.
                        lock (_gate)
                        {
                            if (!_placed.Add(handle)) continue;
                            _openSince[handle] = DateTimeOffset.UtcNow;
                        }

                        DiagnosticRecording.Write("קוד", $"נפתח חלון קוד ({className}).");
                        Place(handle, anchor, focus: ours);
                        continue;
                    }

                    // Kept so that a prompt we failed to recognise can be named rather than
                    // guessed at next time. See the diagnosis in Dispose.
                    lock (_gate)
                    {
                        if (!_knownAtStart.Contains(handle)) _appeared.TryAdd(handle, className);
                    }
                }

                await Task.Delay(TimeSpan.FromMilliseconds(200), cancellationToken)
                    .ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
            // The navigation finished. Nothing to do.
        }
        catch (Exception ex)
        {
            // Placement is a courtesy. Losing it must never fail the navigation it was
            // watching over.
            PortalLog.Write($"מיקום חלון ה-PIN נכשל: {ex.GetType().Name}: {ex.Message}");
        }
    }

    /// <summary>Centres the dialog on the anchor's monitor and brings it to the front.</summary>
    private static void Place(nint dialog, nint anchor, bool focus)
    {
        try
        {
            var where = "לא הוזז";

            if (anchor != 0 && GetWindowRect(dialog, out var dialogRect))
            {
                var monitor = MonitorFromWindow(anchor, MONITOR_DEFAULTTONEAREST);
                var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };

                if (GetMonitorInfo(monitor, ref info))
                {
                    var width = dialogRect.Right - dialogRect.Left;
                    var height = dialogRect.Bottom - dialogRect.Top;

                    var left = info.Work.Left + ((info.Work.Right - info.Work.Left) - width) / 2;
                    var top = info.Work.Top + ((info.Work.Bottom - info.Work.Top) - height) / 2;

                    SetWindowPos(dialog, 0, left, top, 0, 0, SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE);

                    // Logged with coordinates, because "moved" and "moved somewhere the
                    // user can see" are not the same claim and the first one is what a
                    // silent failure looks like.
                    where = $"{left},{top}";
                }
            }

            Raise(dialog, focus);

            PortalLog.Write(
                $"בקשת PIN: החלון מוקם ({where}){(focus ? ", הועלה לחזית ולפוקוס" : ", הועלה לחזית")}.");
        }
        catch (Exception ex)
        {
            PortalLog.Write($"מיקום חלון ה-PIN נכשל: {ex.Message}");
        }
    }

    /// <summary>
    /// Lifts the dialog above everything else on screen, and gives it the keyboard.
    /// </summary>
    /// <remarks>
    /// <c>SetForegroundWindow</c> on its own is not enough and a live run proved it: the
    /// log recorded the prompt as moved and focused while it sat buried under other
    /// windows. Windows refuses the call from a process that does not currently hold the
    /// foreground — and when it refuses, it flashes the taskbar instead of raising the
    /// window, which is indistinguishable from success at the call site.
    ///
    /// So the z-order is set explicitly rather than asked for. The topmost-then-not dance
    /// puts the window above every other window without leaving it permanently pinned
    /// there, and attaching to the dialog's input queue for the moment of the call is what
    /// makes the foreground request legal. This is the long-standing way to raise another
    /// process's window, and none of it types into the dialog or dismisses it.
    /// </remarks>
    private static void Raise(nint dialog, bool focus)
    {
        SetWindowPos(dialog, HWND_TOPMOST, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_SHOWWINDOW);
        SetWindowPos(dialog, HWND_NOTOPMOST, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_SHOWWINDOW);
        BringWindowToTop(dialog);

        if (!focus) return;

        var dialogThread = GetWindowThreadProcessId(dialog, out _);
        var ourThread = GetCurrentThreadId();

        var attached = dialogThread != ourThread && AttachThreadInput(ourThread, dialogThread, true);
        try
        {
            SetForegroundWindow(dialog);
        }
        finally
        {
            if (attached) AttachThreadInput(ourThread, dialogThread, false);
        }
    }

    /// <summary>Whether the window in front belongs to this application.</summary>
    private static bool IsOurForeground()
    {
        var foreground = GetForegroundWindow();
        if (foreground == 0) return false;

        _ = GetWindowThreadProcessId(foreground, out var processId);
        return processId == Environment.ProcessId;
    }

    /// <summary>Every visible top-level window, by handle and window class.</summary>
    private static Dictionary<nint, string> TopLevelWindows()
    {
        var found = new Dictionary<nint, string>();
        var buffer = new StringBuilder(256);

        EnumWindows((handle, _) =>
        {
            if (!IsWindowVisible(handle)) return true;

            buffer.Clear();
            if (GetClassName(handle, buffer, buffer.Capacity) == 0) return true;

            found[handle] = buffer.ToString();
            return true;
        }, 0);

        return found;
    }

    public void Dispose()
    {
        _stop.Cancel();

        lock (_gate)
        {
            // In a diagnostic recording, said whether or not the card was marked as used: the
            // report this exists for is a second prompt nobody saw, and the windows that opened
            // instead are the only trace of where it went.
            DiagnosticRecording.Write(
                "קוד",
                $"מעקב חלונות הקוד הסתיים · חלונות קוד שזוהו: {_placed.Count}" +
                (_openSince.Count > 0 ? $" · עדיין פתוחים: {_openSince.Count}" : "") +
                (_appeared.Count > 0
                    ? $" · חלונות אחרים שנפתחו: {string.Join(" · ", _appeared.Values.Distinct().Take(8))}"
                    : ""));

            // A prompt that appeared and was not recognised is the one failure mode here
            // that would otherwise be silent: the dialog opens on the wrong screen exactly
            // as before, and nothing says why. Naming the windows that did appear turns the
            // next occurrence into a class name to match rather than another guess.
            if (CardWasUsed && _placed.Count == 0 && _appeared.Count > 0)
            {
                var classes = _appeared.Values
                    .Distinct()
                    .Where(c => !c.StartsWith("HwndWrapper[AhabalHaMishpat", StringComparison.Ordinal))
                    .Take(6);

                var listed = string.Join(" · ", classes);

                if (listed.Length > 0)
                {
                    PortalLog.Write(
                        $"בקשת PIN: לא זוהה חלון אישורים למיקום. חלונות שנפתחו בינתיים: {listed}");
                }
            }
        }

        // Not awaited: the watcher only polls, and a navigation should not wait on it.
        _ = _watching.ContinueWith(_ => _stop.Dispose(), TaskScheduler.Default);
    }

    // ---- Win32 -----------------------------------------------------------------------

    private const uint ASFW_ANY = unchecked((uint)-1);
    private const uint MONITOR_DEFAULTTONEAREST = 2;
    private const uint SWP_NOSIZE = 0x0001;
    private const uint SWP_NOMOVE = 0x0002;
    private const uint SWP_NOZORDER = 0x0004;
    private const uint SWP_NOACTIVATE = 0x0010;
    private const uint SWP_SHOWWINDOW = 0x0040;
    private static readonly nint HWND_TOPMOST = -1;
    private static readonly nint HWND_NOTOPMOST = -2;

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect
    {
        public int Left, Top, Right, Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MonitorInfo
    {
        public int Size;
        public Rect Monitor;
        public Rect Work;
        public uint Flags;
    }

    private delegate bool EnumWindowsProc(nint handle, nint parameter);

    [DllImport("user32.dll")]
    private static extern bool EnumWindows(EnumWindowsProc callback, nint parameter);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetClassName(nint handle, StringBuilder text, int count);

    [DllImport("user32.dll")]
    private static extern bool IsWindowVisible(nint handle);

    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(nint handle, out Rect rect);

    [DllImport("user32.dll")]
    private static extern bool SetWindowPos(
        nint handle, nint insertAfter, int x, int y, int cx, int cy, uint flags);

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(nint handle);

    [DllImport("user32.dll")]
    private static extern bool BringWindowToTop(nint handle);

    [DllImport("user32.dll")]
    private static extern bool AttachThreadInput(uint attachTo, uint attachFrom, bool attach);

    [DllImport("kernel32.dll")]
    private static extern uint GetCurrentThreadId();

    [DllImport("user32.dll")]
    private static extern bool AllowSetForegroundWindow(uint processId);

    [DllImport("user32.dll")]
    private static extern nint GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(nint handle, out uint processId);

    [DllImport("user32.dll")]
    private static extern nint MonitorFromWindow(nint handle, uint flags);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool GetMonitorInfo(nint monitor, ref MonitorInfo info);
}
