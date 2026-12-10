using System.Drawing;
using System.Windows;
using System.Windows.Forms;

using Ahabal.Core.Portal;
using Ahabal.Server;

namespace Ahabal.Shell;

/// <summary>
/// Says out loud, through Windows, that a watched case has something new in it.
/// </summary>
/// <remarks>
/// A notification-area balloon rather than a WinRT toast, and the reason is packaging. A toast
/// needs an AppUserModelID registered against a Start-menu shortcut; this application ships as
/// a portable zip that may be run from a downloads folder, from a USB stick, or from the
/// directory the first-run screen offers to copy it into. A notification that works only after
/// a proper install would be a notification that silently does nothing for exactly the people
/// most likely to be trying the program out. Windows routes the balloon into the Action Centre
/// on current versions anyway, so what the user sees is the same thing.
///
/// **What it says is deliberately thin**: the case number, and how many decisions arrived. Not
/// the decision's title, not a word of its content. A notification is drawn over whatever is
/// on screen at the time — a shared screen, a projector, a colleague's desk — and the whole
/// point of watching a case is that somebody cares which one it is.
///
/// The icon is created the first time there is something to say and lives until the window
/// closes. Created at launch it would put a tray icon in front of every user whether or not
/// they watch anything, which is a presence the feature has not earned.
/// </remarks>
public sealed class WatchNotifier(Window owner) : IDisposable
{
    private NotifyIcon? _icon;
    private string? _lastKey;

    /// <summary>
    /// Raises a notification for one case.
    /// </summary>
    /// <remarks>
    /// Never throws. A notification is the last step of a check that has already succeeded and
    /// already been written to disk; losing the check because the shell could not draw a
    /// balloon would be the tail wagging the dog.
    /// </remarks>
    public void Announce(WatchAlert alert)
    {
        try
        {
            _icon ??= Create();
            _lastKey = alert.StorageKey;

            var what = alert.Added == 1 ? "החלטה חדשה" : $"{alert.Added} החלטות חדשות";
            var who = string.IsNullOrWhiteSpace(alert.CaseName)
                ? $"תיק {alert.CaseNumber}"
                : $"תיק {alert.CaseNumber} · {alert.CaseName}";

            _icon.BalloonTipTitle = $"{what} בתיק במעקב";
            _icon.BalloonTipText = who;
            _icon.BalloonTipIcon = ToolTipIcon.Info;
            _icon.ShowBalloonTip(10000);
        }
        catch (Exception ex)
        {
            PortalLog.Write($"התראה: לא ניתן היה להציג — {ex.Message}");
        }
    }

    /// <summary>
    /// Says that the smart card is in and its code is wanted before the cases can sync.
    /// </summary>
    /// <remarks>
    /// Raised once per insertion by the card monitor, not once a minute. It asks for nothing
    /// itself: the PIN dialogs open from the button inside the application, so a notification
    /// clicked by reflex brings the window forward and no further.
    /// </remarks>
    public void AnnounceCardReady()
    {
        try
        {
            _icon ??= Create();

            // Not about a case, so a click must not land on whichever watched case spoke last.
            _lastKey = null;

            _icon.BalloonTipTitle = "הכרטיס החכם מחובר";
            _icon.BalloonTipText = "כדי לסנכרן את התיקים שלכם, פתחו את התוכנה והזינו את קוד הכרטיס — פעמיים.";
            _icon.BalloonTipIcon = ToolTipIcon.Info;
            _icon.ShowBalloonTip(10000);
        }
        catch (Exception ex)
        {
            PortalLog.Write($"התראה: לא ניתן היה להציג — {ex.Message}");
        }
    }

    private NotifyIcon Create()
    {
        var icon = new NotifyIcon
        {
            // The application's own icon where there is one; the system's information icon
            // otherwise. NotifyIcon refuses to appear with no icon at all, so a missing
            // resource would make the notification silently not happen.
            Icon = LoadIcon() ?? SystemIcons.Information,
            Text = "אהבל המשפט",
            Visible = true,
        };

        // Clicking it brings the application forward and lands on the watch list. A
        // notification that cannot be followed anywhere is only an interruption.
        icon.BalloonTipClicked += (_, _) => Show();
        icon.DoubleClick += (_, _) => Show();

        return icon;
    }

    private void Show()
    {
        try
        {
            owner.Dispatcher.Invoke(() =>
            {
                if (owner.WindowState == WindowState.Minimized)
                    owner.WindowState = WindowState.Normal;

                owner.Show();
                owner.Activate();

                if (_lastKey is { } key && owner is MainWindow main) main.NavigateToWatched(key);
            });
        }
        catch (Exception ex)
        {
            PortalLog.Write($"התראה: לא ניתן היה להעלות את החלון — {ex.Message}");
        }
    }

    private static Icon? LoadIcon()
    {
        try
        {
            var exe = Environment.ProcessPath;
            return exe is null ? null : Icon.ExtractAssociatedIcon(exe);
        }
        catch
        {
            return null;
        }
    }

    /// <summary>
    /// A published decision the lawyer asked for, fetched by a later watch pass after the site
    /// refused the first press.
    /// </summary>
    /// <remarks>Never throws, like <see cref="Announce"/>.</remarks>
    public void AnnounceDocument(WatchDocumentAlert alert)
    {
        try
        {
            _icon ??= Create();
            _lastKey = alert.StorageKey;

            var who = string.IsNullOrWhiteSpace(alert.CaseName)
                ? $"תיק {alert.CaseNumber}"
                : $"תיק {alert.CaseNumber} · {alert.CaseName}";

            _icon.BalloonTipTitle = "ההחלטה שביקשתם הורדה";
            _icon.BalloonTipText = $"{alert.Title} · {who}";
            _icon.BalloonTipIcon = ToolTipIcon.Info;
            _icon.ShowBalloonTip(10000);
        }
        catch (Exception ex)
        {
            PortalLog.Write($"התראה: לא ניתן היה להציג — {ex.Message}");
        }
    }

    public void Dispose()
    {
        if (_icon is null) return;

        // Hidden before disposing. A NotifyIcon dropped while visible leaves a dead icon in
        // the notification area until the user hovers over it.
        _icon.Visible = false;
        _icon.Dispose();
        _icon = null;
    }
}
