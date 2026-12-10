using System.Globalization;
using System.Text;

namespace Ahabal.Core.Models;

/// <summary>
/// Identifies a case to נט המשפט. The API accepts three mutually exclusive forms and
/// silently rejects malformed ones with error 1849, so the type is closed: you get a
/// valid key or a parse failure, never a half-built one.
/// </summary>
public abstract record CaseKey
{
    /// <summary>Renders the &lt;CaseIdentification&gt; element for a request body.</summary>
    public abstract string ToRequestXml();

    /// <summary>Stable identifier used for cache folders, routes and settings.</summary>
    public abstract string StorageKey { get; }

    /// <summary>Human-facing label, e.g. "12345-05-26".</summary>
    public abstract string Display { get; }

    /// <summary>The internal CaseID, once a response has told us what it is.</summary>
    public sealed record Internal(long CaseId) : CaseKey
    {
        public override string ToRequestXml() =>
            $"<CaseIdentification><CaseID>{CaseId}</CaseID></CaseIdentification>";

        public override string StorageKey => $"id-{CaseId}";
        public override string Display => CaseId.ToString(CultureInfo.InvariantCulture);
    }

    /// <summary>The current NNNNN-MM-YY format. This is what users actually type.</summary>
    public sealed record New(int Number, int Month, int Year, int NumeratorGroupId = 1) : CaseKey
    {
        public override string ToRequestXml() =>
            "<CaseIdentification><NewCaseIdentification>" +
            $"<NumeratorGroupID>{NumeratorGroupId}</NumeratorGroupID>" +
            $"<CaseNumber>{Number}</CaseNumber>" +
            $"<CaseMonth>{Month}</CaseMonth>" +
            // Four digits, always. Two digits is the single most common cause of error 1849,
            // and the 2018 spec is wrong about it.
            $"<CaseYear>{Year}</CaseYear>" +
            "</NewCaseIdentification></CaseIdentification>";

        public override string StorageKey => $"{Number}-{Month:00}-{Year}";
        public override string Display => $"{Number}-{Month:00}-{Year % 100:00}";
    }

    /// <summary>Pre-reform case numbering.</summary>
    public sealed record Old(int CourtId, int CaseTypeId, int Year, int Number) : CaseKey
    {
        public override string ToRequestXml() =>
            "<CaseIdentification><OldCaseIdentification>" +
            $"<PreviousCourtID>{CourtId}</PreviousCourtID>" +
            $"<PreviousCaseTypeID>{CaseTypeId}</PreviousCaseTypeID>" +
            $"<PreviousCaseYear>{Year}</PreviousCaseYear>" +
            $"<PreviousCaseNumber>{Number}</PreviousCaseNumber>" +
            "</OldCaseIdentification></CaseIdentification>";

        public override string StorageKey => $"old-{CourtId}-{CaseTypeId}-{Year}-{Number}";
        public override string Display => $"{CaseTypeId}/{Number}-{Year}";
    }

    /// <summary>
    /// Parses the NNNNN-MM-YY form a user types. Accepts a two-digit year for input
    /// convenience and normalises it to four digits, because that normalisation is
    /// exactly what stops the server returning 1849.
    /// </summary>
    public static bool TryParseNew(string? input, out New? key, out string? error)
    {
        key = null;
        error = null;

        if (string.IsNullOrWhiteSpace(input))
        {
            error = "יש להזין מספר תיק.";
            return false;
        }

        // Users paste from many places; normalise the dash variants and strip bidi marks.
        var cleaned = new StringBuilder();
        foreach (var c in input.Trim())
        {
            if (char.IsDigit(c)) cleaned.Append(c);
            else if (c is '-' or '‐' or '‑' or '‒' or '–' or '—' or '/') cleaned.Append('-');
            else if (c is '‎' or '‏' or '؜' or ' ') continue;
            else
            {
                error = "מספר תיק מכיל תווים שאינם ספרות או מקפים.";
                return false;
            }
        }

        var parts = cleaned.ToString().Split('-', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length != 3)
        {
            error = "מספר תיק צריך להיות בתבנית מספר-חודש-שנה, למשל 12345-05-26.";
            return false;
        }

        if (!int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out var number) || number <= 0)
        {
            error = "מספר התיק אינו תקין.";
            return false;
        }

        if (!int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var month) || month is < 1 or > 12)
        {
            error = "החודש בתיק צריך להיות בין 1 ל‑12.";
            return false;
        }

        if (!int.TryParse(parts[2], NumberStyles.None, CultureInfo.InvariantCulture, out var year))
        {
            error = "השנה בתיק אינה תקינה.";
            return false;
        }

        year = NormaliseYear(year);
        if (year is < 1980 or > 2100)
        {
            error = "השנה בתיק מחוץ לטווח הסביר.";
            return false;
        }

        key = new New(number, month, year);
        return true;
    }

    /// <summary>
    /// Expands a two-digit year. Court case numbers are never far in the future, so a
    /// two-digit year more than one year ahead of today belongs to the previous century.
    /// </summary>
    internal static int NormaliseYear(int year, int? todayYear = null)
    {
        if (year >= 1000) return year;

        var now = todayYear ?? DateTime.Now.Year;
        var century = now / 100 * 100;
        var candidate = century + year % 100;
        return candidate > now + 1 ? candidate - 100 : candidate;
    }
}
