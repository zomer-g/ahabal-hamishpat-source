using System.Text.RegularExpressions;

namespace Ahabal.Core.Models;

/// <summary>
/// Finds a case number inside text somebody pasted.
/// </summary>
/// <remarks>
/// <see cref="CaseKey.TryParseNew"/> reads a whole string as a number and refuses anything
/// else, which is right for an API contract and wrong for a person. What a lawyer actually
/// has in their hand is a line copied out of a decision, a mail or a court diary:
///
///     ת"פ 21001-08-21 מדינת ישראל נ' פלוני ואח' 13 נו
///
/// Rejecting that with "מספר תיק מכיל תווים שאינם ספרות או מקפים" is technically true and
/// practically useless — the number is right there, and the reader is being asked to do the
/// deleting by hand.
///
/// So this looks for the number instead. What it will not do is guess between two of them:
/// text with more than one candidate is reported with all of them named, because picking the
/// first would silently watch the wrong case, and a watch on the wrong case looks exactly
/// like a watch on the right one that never has any news.
/// </remarks>
public static class CaseNumberText
{
    /// <summary>
    /// The shape of a case number: number, month, two- or four-digit year.
    /// </summary>
    /// <remarks>
    /// Hyphens only — deliberately narrower than <see cref="CaseKey.TryParseNew"/>, which also
    /// accepts a slash. In a whole string given as a number, "12345/05/26" is unambiguous. In a
    /// sentence, every date written 14/04/2026 has exactly that shape, and accepting slashes
    /// here would turn the date in a pasted decision into a case number.
    ///
    /// The boundaries matter as much as the digits: without them "1234512-08-2199" yields a
    /// match out of its middle, which is a number nobody wrote.
    /// </remarks>
    private static readonly Regex Pattern = new(
        @"(?<![0-9])(?<number>[0-9]{1,6})[-‐-―](?<month>[0-9]{1,2})[-‐-―](?<year>[0-9]{2}|[0-9]{4})(?![0-9])",
        RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));

    /// <summary>One candidate found in the text.</summary>
    /// <param name="Core">The number in canonical NNNNN-MM-YY form.</param>
    /// <param name="Confident">
    /// Whether this looks like a case number rather than a date.
    ///
    /// A case number's first group is three to six digits; a date's is one or two. That is the
    /// whole difference between "21001-08-21" and "14-04-2026", and it is why a line holding
    /// both still resolves rather than giving up.
    /// </param>
    public sealed record Candidate(string Core, bool Confident);

    /// <summary>
    /// Pulls the case number out of free text.
    /// </summary>
    /// <param name="core">The number in canonical NNNNN-MM-YY form, when exactly one is found.</param>
    /// <param name="error">Why nothing could be taken, in words for the person who typed it.</param>
    public static bool TryFind(string? input, out string? core, out string? error)
    {
        core = null;
        error = null;

        if (string.IsNullOrWhiteSpace(input))
        {
            error = "יש להזין מספר תיק.";
            return false;
        }

        var found = Find(input);

        if (found.Count == 0)
        {
            error = "לא נמצא מספר תיק בטקסט. מספר תיק נכתב בתבנית מספר-חודש-שנה, למשל 12345-05-26.";
            return false;
        }

        if (found.Count == 1)
        {
            core = found[0].Core;
            return true;
        }

        // More than one. A date beside a case number is the ordinary case and resolves
        // cleanly; two things that both look like case numbers is a real ambiguity and is
        // handed back rather than decided.
        var confident = found.Where(c => c.Confident).ToList();

        if (confident.Count == 1)
        {
            core = confident[0].Core;
            return true;
        }

        var names = string.Join(" · ", found.Select(c => c.Core));

        error = confident.Count > 1
            ? $"נמצא יותר ממספר תיק אחד בטקסט ({names}). הזינו את המספר המבוקש בלבד."
            : $"לא ברור איזה מהמספרים בטקסט הוא מספר התיק ({names}). הזינו אותו בלבד.";

        return false;
    }

    /// <summary>Every distinct case-number-shaped run in the text, in the order they appear.</summary>
    public static IReadOnlyList<Candidate> Find(string input)
    {
        // Bidi marks first. Hebrew text carrying a Latin-digit number is full of them, and
        // one sitting between the digits and the hyphen breaks the match with nothing visible
        // to explain why.
        var clean = new string([.. input.Where(c => c is not ('‎' or '‏' or '؜'
            or '‪' or '‫' or '‬' or '‭' or '‮'))]);

        var seen = new HashSet<string>(StringComparer.Ordinal);
        var found = new List<Candidate>();

        foreach (Match match in Pattern.Matches(clean))
        {
            var number = match.Groups["number"].Value;
            var month = int.Parse(match.Groups["month"].Value);
            var year = match.Groups["year"].Value;

            // A month outside 1–12 is not a case number and not a date either.
            if (month is < 1 or > 12) continue;

            var core = $"{int.Parse(number)}-{month:00}-{(year.Length == 4 ? year[2..] : year)}";

            if (!seen.Add(core)) continue;

            found.Add(new Candidate(core, number.TrimStart('0').Length >= 3));
        }

        return found;
    }
}
