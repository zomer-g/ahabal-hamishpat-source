using System.Globalization;
using System.Text;

using Ahabal.Core.Models;
using Ahabal.Core.Portal;

namespace Ahabal.Core.Export;

/// <summary>Everything the application holds that a motion's header could be built from.</summary>
public sealed class MotionExportInput
{
    /// <summary>The case number as a lawyer writes it — 80001-05-26.</summary>
    public required string CaseDisplay { get; init; }

    /// <summary>What נט המשפט lists about the case: its name, type and court.</summary>
    public PortalCase? Portal { get; init; }

    /// <summary>The case's hearings, pleas and motions, as collected from the portal.</summary>
    public PortalCaseDetail? Detail { get; init; }

    public List<Decision> Decisions { get; init; } = [];
    public List<ProcessEntity> Processes { get; init; } = [];
    public List<Protocol> Protocols { get; init; } = [];

    /// <summary>The filing lawyer, from settings. Never derived from the case.</summary>
    public string? LawyerName { get; init; }
    public string? LawyerLicence { get; init; }
    public string? LawyerAddress { get; init; }
    public string? LawyerPhone { get; init; }
    public string? LawyerFax { get; init; }

    /// <summary>Today, as the export should date itself. Passed in so the output is testable.</summary>
    public required DateTimeOffset Today { get; init; }
}

/// <summary>
/// Exports what is known about a case into the shape a motion is drafted from.
/// </summary>
/// <remarks>
/// The template is a contract, not a suggestion: whatever reads this expects these exact
/// keys in this exact order, so every field is emitted even when it is empty. An absent
/// line and an empty line mean different things to a reader — one says "this application
/// does not produce that field", the other says "fill this in".
///
/// **Nothing here is inferred.** The parties are the clearest case: נט המשפט gives a case
/// name like "פלוני נ' אלמוני", and it is obvious which two names are involved and not at
/// all obvious which of them is the client — a lawyer can appear for either side. Guessing
/// would put the wrong party in a document filed with a court, and it would look right. So
/// the name is reproduced as a comment for the drafter to read, and לקוח and משיבה are
/// left blank.
///
/// The same rule decides the rest. A field is filled only where a single source states it
/// plainly: the court and case type come from the portal's own case list, the judge from
/// the sittings it returned, the hearing from the next one scheduled, and the background
/// from the case's own process entities, in their own words rather than reworded here.
/// </remarks>
public static class MotionTemplate
{
    /// <summary>The date format the template uses — 19.10.2025.</summary>
    private const string DateFormat = "d.M.yyyy";

    public static string Build(MotionExportInput input)
    {
        var text = new StringBuilder();

        Provenance(text, input);

        text.AppendLine("# ---- פרטי התיק — קבועים, נשלחים בכל בקשה בתיק ----");
        Field(text, "בית משפט", input.Portal?.Court);
        Field(text, "שופט", Judge(input));
        Field(text, "תיק", CaseLine(input));
        // Which side is the client is not something any source states. See the note above.
        Field(text, "לקוח", null);
        Field(text, "עו\"ד", Lawyer(input));
        Field(text, "כתובת", input.LawyerAddress);
        Field(text, "טלפון", input.LawyerPhone);
        Field(text, "פקס", input.LawyerFax);
        Field(text, "משיבה", null);
        Field(text, "ב\"כ משיבה", null);
        List(text, "נאשמים נוספים", []);

        text.AppendLine();
        text.AppendLine("# ---- הבקשה ----");
        Field(text, "סוג", null);
        Field(text, "תאריך הגשה", input.Today.ToString(DateFormat, CultureInfo.InvariantCulture));
        Field(text, "דחוף", null);
        Field(text, "בהסכמה", null);
        Field(text, "דיון", Hearing(input));
        Field(text, "החלטה קודמת", LastDecision(input));
        List(text, "רקע", Background(input));
        Field(text, "נימוק", null);
        Field(text, "אסמכתא", null);
        List(text, "דיונים מקבילים", []);
        Field(text, "הסכמה", null);
        Field(text, "ציטוט", null);
        List(text, "הסכמות נוספות", []);
        List(text, "מועדים", []);
        Field(text, "אורך דחייה", null);
        Field(text, "תואם עם כולם", null);
        List(text, "פסקאות", []);
        List(text, "מצ\"ב", Attachments(input));

        return text.ToString();
    }

    /// <summary>
    /// Says where this came from and what it deliberately did not fill.
    /// </summary>
    /// <remarks>
    /// A half-filled form handed to a drafter is dangerous precisely because the filled
    /// parts look authoritative. Naming the sources, the collection time, and the fields
    /// nobody could know turns "these blanks are a bug" into "these blanks are yours".
    /// </remarks>
    private static void Provenance(StringBuilder text, MotionExportInput input)
    {
        text.AppendLine($"# יוצא מאהבל המשפט · תיק {input.CaseDisplay} · " +
                        $"{input.Today.ToString("d.M.yyyy HH:mm", CultureInfo.InvariantCulture)}");

        if (input.Portal?.CaseName is { Length: > 0 } name)
        {
            // Reproduced, not split. "פלוני נ' אלמוני" names both sides and says nothing
            // about which one is represented here.
            text.AppendLine($"# שם התיק בנט המשפט: {name}");
        }

        text.AppendLine(
            "# שדות ריקים לא נוצרו כאן ואינם תקלה: לקוח, משיבה, ב\"כ משיבה ובעלי דין נוספים");
        text.AppendLine(
            "# אינם נמסרים על ידי נט המשפט בצורה שמאפשרת לדעת מי מהצדדים הוא הלקוח.");
        text.AppendLine();
    }

    /// <summary>The case type and number as one line: ת"פ 58001-03-25.</summary>
    private static string CaseLine(MotionExportInput input)
    {
        var type = Clean(input.Portal?.CaseType);
        return type is null ? input.CaseDisplay : $"{type} {input.CaseDisplay}";
    }

    /// <summary>
    /// The lawyer's name and licence, as the signature block writes them.
    /// </summary>
    private static string? Lawyer(MotionExportInput input)
    {
        var name = Clean(input.LawyerName);
        var licence = Clean(input.LawyerLicence);

        if (name is null) return licence is null ? null : $"מ.ר. {licence}";
        return licence is null ? name : $"{name}, מ.ר. {licence}";
    }

    /// <summary>
    /// Who is hearing the case, from the sittings the portal returned.
    /// </summary>
    /// <remarks>
    /// The sittings are preferred over the protocols because a protocol names whoever
    /// signed it, which is the judge who sat that day and not necessarily the one the case
    /// is before now. The most recent sitting that names anybody is the closest thing to a
    /// current answer, and if none does, the field stays empty rather than reaching for the
    /// older source.
    /// </remarks>
    private static string? Judge(MotionExportInput input)
    {
        var fromSittings = input.Detail?.Sittings
            .Where(s => !string.IsNullOrWhiteSpace(s.Judges))
            .OrderByDescending(s => s.StartsAt ?? DateTimeOffset.MinValue)
            .Select(s => s.Judges)
            .FirstOrDefault();

        return Clean(fromSittings);
    }

    /// <summary>
    /// The hearing a request would be about: the next one scheduled.
    /// </summary>
    /// <remarks>
    /// Future first, because a motion is almost always about a hearing that has not
    /// happened. When every sitting is in the past the latest one is offered instead and
    /// marked as such — a date presented bare would be read as upcoming.
    /// </remarks>
    private static string? Hearing(MotionExportInput input)
    {
        var sittings = input.Detail?.Sittings;
        if (sittings is null || sittings.Count == 0) return null;

        var upcoming = sittings
            .Where(s => s.StartsAt is not null && s.StartsAt >= input.Today)
            .OrderBy(s => s.StartsAt)
            .FirstOrDefault();

        var chosen = upcoming ?? sittings
            .Where(s => s.StartsAt is not null)
            .OrderByDescending(s => s.StartsAt)
            .FirstOrDefault();

        if (chosen is null) return null;

        var line = new StringBuilder(chosen.StartsAt!.Value.ToString(DateFormat, CultureInfo.InvariantCulture));

        if (Clean(chosen.StartTime) is { } time) line.Append($" בשעה {time}");
        if (Clean(chosen.SittingType) is { } type) line.Append($", {type}");

        // The portal's own word for the sitting's state, so a hearing that was cancelled
        // or postponed does not read as one that stands.
        if (Clean(chosen.Status) is { } status) line.Append($" ({status})");

        if (upcoming is null) line.Append(" — הדיון האחרון שהתקיים, אין דיון עתידי");

        return line.ToString();
    }

    /// <summary>The most recent decision, as its date and its own name.</summary>
    private static string? LastDecision(MotionExportInput input)
    {
        var decision = input.Decisions
            .Where(d => d.SignedAt is not null)
            .OrderByDescending(d => d.SignedAt)
            .FirstOrDefault();

        if (decision is null) return null;

        var when = decision.SignedAt!.Value.ToString(DateFormat, CultureInfo.InvariantCulture);
        return Clean(decision.Name) is { } name ? $"{when} — {name}" : when;
    }

    /// <summary>
    /// The case's history, in נט המשפט's own words.
    /// </summary>
    /// <remarks>
    /// The process entities are listed as the API names them rather than reworded into
    /// sentences. "הליך: כתב אישום" becoming "הוגש כתב האישום בתיק שבנדון" is a small
    /// rewrite that a drafter would reasonably trust, and it is exactly the kind of
    /// paraphrase that turns a filing date into a claim nobody checked.
    /// </remarks>
    private static List<string> Background(MotionExportInput input) =>
        [.. input.Processes
            .Where(p => p.Date is not null && !string.IsNullOrWhiteSpace(p.DisplayName))
            .OrderBy(p => p.Date)
            .Select(p =>
                $"{p.Date!.Value.ToString(DateFormat, CultureInfo.InvariantCulture)} {p.DisplayName.Trim()}")];

    /// <summary>Documents already in the archive, offered as candidates to attach.</summary>
    private static List<string> Attachments(MotionExportInput input)
    {
        var pleas = input.Detail?.Pleas?.Rows.Count ?? 0;
        var motions = input.Detail?.Motions?.Rows.Count ?? 0;

        // Named as counts rather than listed: which document belongs on a given motion is
        // the drafter's decision, and a list of everything in the case would be noise.
        if (pleas == 0 && motions == 0) return [];

        var note = new List<string>();
        if (pleas > 0) note.Add($"# בתיק {pleas} כתבי טענות בנט המשפט");
        if (motions > 0) note.Add($"# בתיק {motions} בקשות והחלטות בנט המשפט");
        return note;
    }

    private static void Field(StringBuilder text, string label, string? value) =>
        text.AppendLine($"{label}: {value ?? string.Empty}".TrimEnd());

    private static void List(StringBuilder text, string label, IReadOnlyList<string> items)
    {
        text.AppendLine($"{label}:");
        foreach (var item in items) text.AppendLine($"- {item}");
    }

    /// <summary>Trimmed, or null when there was nothing there. Never an empty string.</summary>
    private static string? Clean(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
