using System.Text.Json;

namespace Ahabal.Core.Portal;

/// <summary>One of the identities the card can act as in נט המשפט.</summary>
/// <param name="Value">The portal's own value for it, which is what a switch posts back.</param>
/// <param name="Label">What the portal calls it — the only name a person would recognise.</param>
public sealed record PortalIdentity(string Value, string Label, bool Selected);

/// <summary>What the header's identity picker offered, and which one was active.</summary>
public sealed class PortalIdentityList
{
    public List<PortalIdentity> Identities { get; init; } = [];
    public string? Selected { get; init; }

    /// <summary>Set when the picker could not be read. Never an empty list standing in for it.</summary>
    public string? Problem { get; init; }

    public DateTimeOffset CollectedAt { get; init; } = DateTimeOffset.Now;
}

/// <summary>
/// Reads and switches the identity נט המשפט is acting under.
/// </summary>
/// <remarks>
/// One smart card can be several people. A lawyer who also represents an association, and
/// who is a private person besides, holds three identities in נט המשפט behind one
/// certificate — and the portal shows a different set of cases under each. Everything this
/// application collects is therefore collected *as* somebody, and until now that somebody
/// was whichever identity the portal happened to default to.
///
/// The portal's own header carries the picker, so switching is done the way a person does
/// it: choose the option, let the page post back, and check the page came back showing the
/// identity that was asked for. It is never assumed — an identity switch that silently did
/// not happen would file one identity's cases under another's name, which is the same
/// class of failure as opening the wrong case.
/// </remarks>
public sealed class PortalIdentities(IPortalBrowser browser)
{
    /// <summary>What the picker on the current page offers.</summary>
    public async Task<PortalIdentityList> ReadAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            var json = await browser.EvaluateAsync(PortalScripts.ReadIdentities, cancellationToken)
                .ConfigureAwait(false);

            using var parsed = JsonDocument.Parse(json);
            var root = parsed.RootElement;

            if (!root.GetProperty("found").GetBoolean())
            {
                return new PortalIdentityList
                {
                    Problem = "לא נמצא בורר זהויות בדף. ייתכן שמבנה הדף השתנה.",
                };
            }

            var identities = root.GetProperty("identities").EnumerateArray()
                .Select(i => new PortalIdentity(
                    i.GetProperty("value").GetString() ?? string.Empty,
                    i.GetProperty("label").GetString() ?? string.Empty,
                    i.GetProperty("selected").GetBoolean()))
                .Where(i => i.Value.Length > 0 && i.Label.Length > 0)
                .ToList();

            if (identities.Count == 0)
            {
                return new PortalIdentityList
                {
                    Problem = "בורר הזהויות נמצא אך לא הכיל אף אפשרות.",
                };
            }

            var selected = root.TryGetProperty("selected", out var s) ? s.GetString() : null;

            PortalLog.Write(
                $"זהויות: {identities.Count} — " +
                string.Join(" · ", identities.Select(i => $"{i.Value}={i.Label}")) +
                $"; פעילה: {selected}");

            return new PortalIdentityList { Identities = identities, Selected = selected };
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            return new PortalIdentityList { Problem = ex.Message };
        }
    }

    /// <summary>
    /// Switches to one identity, and confirms the portal came back under it.
    /// </summary>
    /// <returns>Null when the identity is active; otherwise why it is not.</returns>
    public async Task<string?> SelectAsync(string value, CancellationToken cancellationToken = default)
    {
        var current = await ReadAsync(cancellationToken).ConfigureAwait(false);

        if (current.Problem is not null) return current.Problem;

        var wanted = current.Identities.FirstOrDefault(i => i.Value == value);

        if (wanted is null)
        {
            return $"הזהות המבוקשת אינה ברשימה שהפורטל מציג. הזהויות הקיימות: " +
                   string.Join(" · ", current.Identities.Select(i => i.Label));
        }

        // Already there. Switching anyway would cost a postback and a page load for nothing.
        if (current.Selected == value)
        {
            PortalLog.Write($"זהות: כבר פעילה — {wanted.Label}.");
            return null;
        }

        var json = await browser.EvaluateAsync(
            PortalScripts.SelectIdentity(value), cancellationToken).ConfigureAwait(false);

        using (var set = JsonDocument.Parse(json))
        {
            if (!set.RootElement.GetProperty("ok").GetBoolean())
            {
                return $"לא ניתן היה לבחור את הזהות '{wanted.Label}' בדף.";
            }
        }

        var target = await TargetAsync(cancellationToken).ConfigureAwait(false);
        if (target is null) return "בורר הזהויות אינו נושא יעד postback.";

        PortalLog.Write($"זהות: מחליף ל-{wanted.Label} דרך {target}.");

        PortalPage page;
        try
        {
            page = await browser.PostBackAsync(target, string.Empty, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (PortalUnavailableException ex)
        {
            // The underlying message names a control id and a timeout, which is the right
            // detail for a log and the wrong thing to put in front of a lawyer. What they
            // need is which identity failed and what it means for the case they opened.
            PortalLog.Write($"זהות: ההחלפה ל-{wanted.Label} נכשלה — {ex.Message}");

            return $"נט המשפט לא השלים את המעבר לזהות '{wanted.Label}'. " +
                   "התיק הזה נאסף תחת הזהות הזו, ולכן האיסוף נעצר כדי לא לשמור מידע " +
                   "של זהות אחרת תחת שמו. אפשר לנסות שוב.";
        }

        if (page.Title?.Trim() == "שגיאה")
            return $"הפורטל החזיר דף שגיאה בהחלפת הזהות ל'{wanted.Label}'.";

        // Verified, not assumed. Collecting under the wrong identity produces another
        // person's case list under this one's name.
        var after = await ReadAsync(cancellationToken).ConfigureAwait(false);

        if (after.Problem is not null) return after.Problem;

        if (after.Selected != value)
        {
            var actual = after.Identities.FirstOrDefault(i => i.Value == after.Selected)?.Label
                         ?? after.Selected;

            return $"הזהות לא הוחלפה. התבקשה '{wanted.Label}' והפורטל נשאר על '{actual}'.";
        }

        PortalLog.Write($"זהות: הוחלפה בהצלחה ל-{wanted.Label}.");
        return null;
    }

    /// <summary>The postback target of the picker on the page as it is right now.</summary>
    private async Task<string?> TargetAsync(CancellationToken cancellationToken)
    {
        var json = await browser.EvaluateAsync(PortalScripts.ReadIdentities, cancellationToken)
            .ConfigureAwait(false);

        using var parsed = JsonDocument.Parse(json);
        var root = parsed.RootElement;

        if (!root.GetProperty("found").GetBoolean()) return null;

        var target = root.TryGetProperty("target", out var t) ? t.GetString() : null;
        return string.IsNullOrWhiteSpace(target) ? null : target;
    }
}
