using System.Text.Json;

namespace Ahabal.Core.Portal;

/// <summary>
/// The opening-date range "התיקים שלי" is searched with.
/// </summary>
/// <remarks>
/// The screen's search form starts at one year back from today, and every collection here used to
/// submit it untouched — so the list was the last year's cases and nothing older. Seen on 13.9:
/// three identities listing 2, 2 and 6 cases, where the lawyer has dozens.
/// </remarks>
public static class PortalCaseListRange
{
    /// <summary>The earliest opening date searched when nothing narrower is known.</summary>
    /// <remarks>
    /// Measured on 13.9: from 01/01/2000 the form listed 2, 11 and 197 cases under three identities,
    /// where its own one-year range listed 2, 2 and 6. The site took the 26-year range as it is.
    /// </remarks>
    public static readonly DateOnly DefaultFrom = new(2000, 1, 1);

    /// <summary>
    /// Where to search from for one case: the first day of the month before the one its number
    /// was opened in. "36001-09-25" searches from 01/08/2025.
    /// </summary>
    /// <remarks>
    /// Opening one case used to read the whole list to find its row, and the whole list is now
    /// hundreds of rows over several pages. The number already says when the case was opened, so
    /// the search can start there. A month earlier, as a margin: nothing has confirmed that the
    /// form's opening date and the number's month always agree to the day.
    ///
    /// Null for a number not in the NNNNN-MM-YY form — the caller then searches from
    /// <see cref="DefaultFrom"/>.
    /// </remarks>
    public static DateOnly? SearchFromFor(string caseNumber)
    {
        var match = System.Text.RegularExpressions.Regex.Match(
            PortalCaseCollector.CoreNumber(caseNumber), @"^\d+-(\d{2})-(\d{2})$");

        if (!match.Success) return null;

        var month = int.Parse(match.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture);
        var year = 2000 + int.Parse(match.Groups[2].Value, System.Globalization.CultureInfo.InvariantCulture);

        if (month is < 1 or > 12) return null;

        // A two-digit year ahead of this one belongs to the last century: "-05-99" is 1999.
        if (year > DateTime.Today.Year) year -= 100;

        return new DateOnly(year, month, 1).AddMonths(-1);
    }

    /// <summary>
    /// Writes <paramref name="from"/>–<paramref name="to"/> into the open case-list form.
    /// </summary>
    /// <returns>Null when the range was set; otherwise why it was not.</returns>
    /// <remarks>
    /// Not fatal when it fails. The search still runs on the form's own range, which lists fewer
    /// cases than wanted but lists them correctly — and the reason is written down, so a short list
    /// is never mistaken for a complete one.
    /// </remarks>
    public static async Task<string?> ApplyAsync(
        IPortalBrowser browser, DateOnly from, DateOnly to, CancellationToken cancellationToken)
    {
        string json;

        try
        {
            json = await browser.EvaluateAsync(PortalScripts.SetCaseListDateRange(from, to), cancellationToken)
                .ConfigureAwait(false);
        }
        catch (PortalUnavailableException ex)
        {
            return Report($"טווח התאריכים לא נקבע: {ex.Message}");
        }

        try
        {
            using var parsed = JsonDocument.Parse(json);
            var root = parsed.RootElement;

            var before = root.TryGetProperty("before", out var b) && b.ValueKind == JsonValueKind.String
                ? b.GetString()
                : null;

            if (root.TryGetProperty("ok", out var ok) && ok.ValueKind == JsonValueKind.True)
            {
                PortalLog.Write(
                    $"התיקים שלי: טווח תאריכי הפתיחה נקבע ל‑{from:dd/MM/yyyy}–{to:dd/MM/yyyy}" +
                    (before is not null ? $" (בטופס היה {before})." : "."));
                return null;
            }

            var reason = root.TryGetProperty("reason", out var r) && r.ValueKind == JsonValueKind.String
                ? r.GetString()
                : null;

            return Report(
                $"טווח התאריכים לא נקבע ({(reason == "no-fields" ? "שדות התאריך לא נמצאו בטופס" : "הטופס לא שמר את הערכים")})" +
                (before is not null ? $"; החיפוש ירוץ על הטווח שבטופס, {before}." : "; החיפוש ירוץ על הטווח שבטופס."));
        }
        catch (JsonException)
        {
            return Report("טווח התאריכים לא נקבע: תשובת הדף לא נקראה; החיפוש ירוץ על הטווח שבטופס.");
        }

        static string Report(string problem)
        {
            PortalLog.Write($"התיקים שלי: {problem}");
            return problem;
        }
    }
}
