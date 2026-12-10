using System.Globalization;

namespace Ahabal.Core.Portal;

/// <summary>
/// A case as the portal lists it — with the case *name*, which the SOAP API never returns.
/// </summary>
public sealed record PortalCase
{
    public required string CaseNumber { get; init; }
    public string? CaseName { get; init; }
    public string? CaseType { get; init; }

    /// <summary>The "בעניין" column: what the case is about.</summary>
    public string? Subject { get; init; }

    public string? Court { get; init; }
    public string? Status { get; init; }

    /// <summary>How to open this case in the portal, when the row offered a way.</summary>
    public PortalPostback? Open { get; init; }

    /// <summary>
    /// When this was read from the portal.
    ///
    /// Every portal-sourced record carries its own timestamp rather than inheriting the
    /// case's API sync time. The two happen at different moments and can disagree, and a
    /// screen that shows one time for both would be claiming a freshness it does not have.
    /// </summary>
    public required DateTimeOffset CollectedAt { get; init; }

    /// <summary>
    /// Which נט המשפט identity this was collected under.
    ///
    /// One card can be several people there, and each sees a different set of cases — so a
    /// case list is never simply "my cases", it is one identity's cases. Stamping each
    /// record is what lets two identities' lists live side by side on disk instead of the
    /// newer collection erasing the older one.
    ///
    /// Null on records written before identities were understood, and on collections made
    /// without pinning one.
    /// </summary>
    public string? Identity { get; init; }
}

/// <summary>
/// A hearing as the portal lists it, across every case.
///
/// The API has no operation that returns this at all: MeetingSI is locked, and the
/// protocol-derived fallback yields only hearings that already happened. This is the only
/// route to a hearing that has not sat yet — which is the one a lawyer actually needs.
/// </summary>
public sealed record PortalHearing
{
    public required string CaseNumber { get; init; }
    public string? CaseName { get; init; }
    public string? Court { get; init; }
    public string? SittingType { get; init; }
    public string? Judge { get; init; }
    public string? Status { get; init; }

    /// <summary>The "היוועדות חזותית" column: whether the hearing sits by video.</summary>
    public string? VideoConference { get; init; }

    /// <summary>
    /// When the hearing sits. Null when the portal's date or time could not be read as a
    /// date — kept null rather than defaulted, because a hearing shown on the wrong day is
    /// worse than one shown as unknown.
    /// </summary>
    public DateTimeOffset? StartsAt { get; init; }

    /// <summary>The date and time exactly as the portal printed them.</summary>
    public required string RawDate { get; init; }
    public string? RawTime { get; init; }

    /// <summary>Opens the case this hearing belongs to.</summary>
    public PortalPostback? OpenCase { get; init; }

    /// <summary>Opens the hearing's incoming documents.</summary>
    public PortalPostback? OpenDocuments { get; init; }

    public required DateTimeOffset CollectedAt { get; init; }

    /// <summary>
    /// Which נט המשפט identity this was collected under. See <see cref="PortalCase.Identity"/>.
    /// </summary>
    public string? Identity { get; init; }
}

/// <summary>
/// Turns portal grid rows into typed records.
///
/// Every field is looked up by the grid's column id *and* by its Hebrew label. The ids
/// (CaseName, StartTime) are what נט המשפט calls its own fields and are the stable key;
/// the labels are what was actually observed on the secured screens. Carrying both means a
/// column renamed on one side still resolves through the other.
/// </summary>
public static class PortalMapper
{
    private static readonly string[] DateFormats =
        ["dd/MM/yyyy", "d/M/yyyy", "dd/MM/yy", "dd.MM.yyyy"];

    public static PortalCase? ToCase(PortalRow row, DateTimeOffset collectedAt)
    {
        var number = row.Get("CaseDisplayIdentifier", "מספר תיק");

        // Without a case number the row identifies nothing and cannot be merged with
        // anything. Dropped rather than stored as a case with no identity.
        if (string.IsNullOrWhiteSpace(number)) return null;

        return new PortalCase
        {
            CaseNumber = number,
            CaseName = row.Get("CaseName", "שם התיק", "שם תיק"),
            CaseType = row.Get("CaseTypeName", "סוג תיק"),
            Subject = row.Get("Subject", "בעניין"),
            Court = row.Get("CourtName", "בית משפט"),
            Status = row.Get("CaseStatusName", "מצב"),
            Open = row.Actions.Values.FirstOrDefault(),
            CollectedAt = collectedAt,
        };
    }

    public static PortalHearing? ToHearing(PortalRow row, DateTimeOffset collectedAt)
    {
        var number = row.Get("CaseDisplayIdentifier", "מספר תיק");
        if (string.IsNullOrWhiteSpace(number)) return null;

        var date = row.Get("SittingDate", "StartDate", "תאריך דיון");
        var time = row.Get("StartTime", "שעת דיון");

        return new PortalHearing
        {
            CaseNumber = number,
            CaseName = row.Get("CaseName", "שם התיק"),
            Court = row.Get("CourtName", "בית משפט"),
            SittingType = row.Get("SittingTypeName", "סוג דיון"),
            Judge = row.Get("UserList", "JudgeName", "בפני"),
            Status = row.Get("SittingActivityStatusName", "סטטוס הדיון"),
            VideoConference = row.Get("VideoConference", "היוועדות חזותית"),
            StartsAt = ParseWhen(date, time),
            RawDate = date ?? string.Empty,
            RawTime = time,
            OpenCase = Action(row, "CaseDisplayIdentifier", "מספר תיק"),
            OpenDocuments = Action(row, "Documents", "מסמכים נכנסים"),
            CollectedAt = collectedAt,
        };
    }

    /// <summary>
    /// Combines the portal's date and time columns.
    /// </summary>
    /// <returns>
    /// Null when the date will not parse. Deliberately not "today" or MinValue: a hearing
    /// placed on the wrong day in a calendar is worse than one the calendar admits it
    /// could not place, and both defaults would look like real appointments.
    /// </returns>
    public static DateTimeOffset? ParseWhen(string? date, string? time)
    {
        if (string.IsNullOrWhiteSpace(date)) return null;

        if (!DateTime.TryParseExact(
                date.Trim(), DateFormats, CultureInfo.InvariantCulture,
                DateTimeStyles.None, out var day))
        {
            return null;
        }

        // A hearing with a date but no readable time is still a hearing on that date. It
        // keeps midnight, and the caller can tell because the raw time came back empty.
        if (!string.IsNullOrWhiteSpace(time) &&
            TimeSpan.TryParse(time.Trim(), CultureInfo.InvariantCulture, out var clock))
        {
            day = day.Add(clock);
        }

        // Israeli court times are local wall-clock times; the offset is this machine's,
        // which is the same jurisdiction the user practises in.
        return new DateTimeOffset(day, TimeZoneInfo.Local.GetUtcOffset(day));
    }

    /// <summary>
    /// A readable name for what a row is about, taken from the row itself.
    /// </summary>
    /// <remarks>
    /// The folder screens do not share columns — a plea carries DocumentDesc, a motion
    /// EntityName — so this takes the longest text in the row rather than naming a column
    /// that exists on only one of them. It becomes a file name and a heading, never data:
    /// nothing is stored under a field name this picked.
    /// </remarks>
    public static string? RowTitle(PortalRow row) =>
        row.Fields
            .Where(f => !f.Key.All(char.IsDigit))
            .Select(f => f.Value?.Trim())
            .Where(v => !string.IsNullOrEmpty(v) && v.Length > 2
                        && !System.Text.RegularExpressions.Regex.IsMatch(v, @"^\d{2}/\d{2}/\d{4}$"))
            .OrderByDescending(v => v!.Length)
            .FirstOrDefault();

    private static PortalPostback? Action(PortalRow row, params string[] candidates)
    {
        foreach (var candidate in candidates)
        {
            if (row.Actions.TryGetValue(candidate, out var direct)) return direct;

            var byLabel = row.Labels.FirstOrDefault(l =>
                l.Value.Replace(" ", "").Contains(candidate.Replace(" ", ""), StringComparison.Ordinal));

            if (byLabel.Key is not null && row.Actions.TryGetValue(byLabel.Key, out var found))
                return found;
        }

        return null;
    }
}
