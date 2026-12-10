using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Unicode;

using Ahabal.Core.Portal;
using Ahabal.Core.Timeline;

namespace Ahabal.Core.Storage;

/// <summary>
/// A case's metadata in two plain files beside its documents: <c>תיק.md</c> for a person or a
/// language model to read, and <c>case.json</c> for a program.
/// </summary>
/// <remarks>
/// Asked for on 20.10: the documents were already plain, but everything that says what they
/// are — which decision, of what date, from which source, on which file — lived only in the
/// DPAPI-encrypted index and in portal.json. A folder of files named by id is not something
/// a model can work on; a folder with its own index is.
///
/// The same decision as the documents themselves (docs/PRIVACY.md, "הארכיון המקומי"): kept
/// plain so it can be used without this application, and governed by the same switch. It
/// holds nothing the documents beside it do not already disclose — and nothing from the CRM:
/// no ת"ז, phone or address of a client ever reaches this application (INTEGRATION.md).
///
/// Written from <see cref="CaseTimeline"/>, the same merged list the case screen shows, so the
/// file and the screen cannot disagree about what the case holds. Every entry says which
/// source said it and when; a date that could not be read is written as unknown, never
/// guessed (docs/STATUS.md §7).
///
/// Regenerated whole after every sync and every download. It is an export, not a store: the
/// application never reads it back, so editing it changes nothing and breaks nothing.
/// </remarks>
public static class CaseReadableCopy
{
    public const string MarkdownName = "תיק.md";
    public const string JsonName = "case.json";

    /// <summary>Bumped only on a change a reader of case.json would have to know about.</summary>
    public const int Schema = 1;

    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        // Hebrew as Hebrew. Escaped to \u05D4… the file is no longer readable by a person.
        Encoder = JavaScriptEncoder.Create(UnicodeRanges.All),
    };

    /// <summary>Everything about the case that is not one of its entries.</summary>
    public sealed record CaseHeader(
        string CaseNumber,
        string? Nickname,
        string? CaseName,
        string? Court,
        string? Status,
        string? Subject,
        string? Identity,
        DateTimeOffset? PortalCollectedAt,
        string? ApiProblem);

    /// <summary>Writes both files into the case's folder. Returns the Markdown file's path.</summary>
    public static string Write(
        string caseStorageKey,
        CaseHeader header,
        CaseTimelineResult timeline,
        IReadOnlyList<PortalSitting> sittings,
        ArchiveManifest manifest,
        DateTimeOffset now)
    {
        var folder = CaseArchive.DirectoryFor(caseStorageKey);
        Directory.CreateDirectory(folder);

        var model = Build(header, timeline, sittings, manifest, now);

        WriteAtomically(Path.Combine(folder, JsonName), JsonSerializer.Serialize(model, Json));

        var markdown = Path.Combine(folder, MarkdownName);
        WriteAtomically(markdown, RenderMarkdown(model));
        return markdown;
    }

    // ---- the model -------------------------------------------------------------------

    public sealed record ReadableCase
    {
        public int Schema { get; init; } = CaseReadableCopy.Schema;
        public required DateTimeOffset GeneratedAt { get; init; }
        public required string CaseNumber { get; init; }
        public string? Nickname { get; init; }
        public string? CaseName { get; init; }
        public string? Court { get; init; }
        public string? Status { get; init; }
        public string? Subject { get; init; }
        public string? Identity { get; init; }

        /// <summary>When the case's name, court and status were read from נט המשפט.</summary>
        public DateTimeOffset? DetailsCollectedAt { get; init; }

        public required SourceState Api { get; init; }
        public required SourceState Portal { get; init; }
        public required List<ReadableHearing> Hearings { get; init; }
        public required List<ReadableEntry> Entries { get; init; }
    }

    public sealed record SourceState(string Name, bool Collected, DateTimeOffset? UpdatedAt, string? Problem);

    public sealed record ReadableHearing(
        string? Date, string? Start, string? End, string? Type, string? Status, string? Judges,
        DateTimeOffset CollectedAt);

    public sealed record ReadableEntry
    {
        /// <summary>yyyy-MM-dd, or null when no column could be read as a date.</summary>
        public string? Date { get; init; }

        /// <summary>Which column the date came from, for an entry from נט המשפט.</summary>
        public string? DateColumn { get; init; }

        public required string Kind { get; init; }
        public required string KindLabel { get; init; }
        public required string Title { get; init; }
        public string? By { get; init; }
        public required string Source { get; init; }
        public DateTimeOffset? CollectedAt { get; init; }
        public ReadableFile? Document { get; init; }
        public List<ReadableFile> Attachments { get; init; } = [];

        /// <summary>The row exactly as נט המשפט drew it, by its own Hebrew column names.</summary>
        public Dictionary<string, string>? AsShown { get; init; }
    }

    /// <summary>A file, and whether it is on this machine.</summary>
    /// <param name="Path">Relative to the case folder, with forward slashes. Null when not downloaded.</param>
    /// <param name="TextLayer">False for pages assembled from images: nothing in it can be searched.</param>
    public sealed record ReadableFile(string? Name, string? Path, bool TextLayer, string? Problem);

    internal static ReadableCase Build(
        CaseHeader header,
        CaseTimelineResult timeline,
        IReadOnlyList<PortalSitting> sittings,
        ArchiveManifest manifest,
        DateTimeOffset now)
    {
        var apiFiles = manifest.Documents
            .Where(d => d.LastError is null && !string.IsNullOrEmpty(d.FileName))
            .GroupBy(d => d.DocumentId)
            .ToDictionary(g => g.Key, g => g.First());

        var portalFiles = manifest.PortalDocuments
            .Where(d => d.LastError is null && !string.IsNullOrEmpty(d.FileName))
            .GroupBy(d => d.Key, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.First().FileName, StringComparer.Ordinal);

        static string InDocuments(string fileName) => "מסמכים/" + fileName;

        ReadableFile? DocumentOf(TimelineDocument? doc)
        {
            if (doc is null) return null;

            if (doc.Source == TimelineSources.Api && doc.DocumentId is { } id)
            {
                return apiFiles.TryGetValue(id, out var file)
                    ? new ReadableFile(file.FileName, InDocuments(file.FileName), true, null)
                    : new ReadableFile(null, null, true, doc.Problem);
            }

            return doc.Key is { } key && portalFiles.TryGetValue(key, out var name)
                ? new ReadableFile(name, InDocuments(name), false, null)
                : new ReadableFile(null, null, false, doc.Problem);
        }

        List<ReadableFile> AttachmentsOf(TimelineDocument? doc)
        {
            if (doc is null) return [];

            var api = doc.Attachments
                .Select(a => new ReadableFile(a.Title ?? $"נספח {a.Number}", InDocuments(a.FileName), true, null));

            var portal = doc.PortalAttachments.Select(a =>
            {
                var label = a.Label ?? $"נספח {a.Number}";
                if (a.Description is { } d) label += $": {d}";

                return a.Key is { } key && portalFiles.TryGetValue(key, out var name)
                    ? new ReadableFile(label, InDocuments(name), false, null)
                    : new ReadableFile(label, null, false,
                        a.Published ? a.Problem : "נט המשפט אינו מציג אותו לצפייה");
            });

            return [.. api, .. portal];
        }

        Dictionary<string, string>? AsShown(TimelineItem item)
        {
            if (item.Fields is null || item.Labels is null) return null;

            var shown = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var (id, value) in item.Fields)
            {
                if (string.IsNullOrWhiteSpace(value)) continue;
                var label = item.Labels.GetValueOrDefault(id);
                shown[string.IsNullOrWhiteSpace(label) ? id : label.Trim()] = value.Trim();
            }

            return shown.Count > 0 ? shown : null;
        }

        return new ReadableCase
        {
            GeneratedAt = now,
            CaseNumber = header.CaseNumber,
            Nickname = header.Nickname,
            CaseName = header.CaseName,
            Court = header.Court,
            Status = header.Status,
            Subject = header.Subject,
            Identity = header.Identity,
            DetailsCollectedAt = header.PortalCollectedAt,
            Api = new SourceState("ממשק בתי תוכנה", timeline.Api.Collected, timeline.Api.UpdatedAt,
                timeline.Api.Problem ?? header.ApiProblem),
            Portal = new SourceState("אתר נט המשפט", timeline.PortalStatus.Collected,
                timeline.PortalStatus.UpdatedAt, timeline.PortalStatus.Problem),
            Hearings = [.. sittings
                .OrderByDescending(s => s.StartsAt ?? DateTimeOffset.MinValue)
                .Select(s => new ReadableHearing(
                    s.Date, s.StartTime, s.FinishTime, s.SittingType, s.Status, s.Judges, s.CollectedAt))],
            Entries = [.. timeline.Items.Select(item => new ReadableEntry
            {
                Date = item.Date?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                DateColumn = item.DateColumn,
                Kind = item.Kind,
                KindLabel = item.KindLabel,
                Title = item.Title,
                By = item.By,
                Source = item.Source == TimelineSources.Api ? "ממשק בתי תוכנה" : "אתר נט המשפט",
                CollectedAt = item.CollectedAt,
                Document = DocumentOf(item.Document),
                Attachments = AttachmentsOf(item.Document),
                AsShown = AsShown(item),
            })],
        };
    }

    // ---- the Markdown ------------------------------------------------------------------

    internal static string RenderMarkdown(ReadableCase c)
    {
        var md = new StringBuilder();
        var title = c.CaseName ?? c.Nickname;

        md.AppendLine(title is null ? $"# תיק {c.CaseNumber}" : $"# {title} — תיק {c.CaseNumber}");
        md.AppendLine();

        void Line(string label, string? value)
        {
            if (!string.IsNullOrWhiteSpace(value)) md.AppendLine($"- **{label}:** {value}");
        }

        Line("מספר תיק", c.CaseNumber);
        Line("שם שנתתם לתיק", c.Nickname);
        Line("בית המשפט", c.Court);
        Line("סטטוס", c.Status);
        Line("בעניין", c.Subject);
        Line("זהות בנט המשפט", c.Identity);
        if (c.DetailsCollectedAt is { } detailsAt)
            Line("פרטי התיק נקראו מאתר נט המשפט", Stamp(detailsAt));
        md.AppendLine();

        md.AppendLine("## על הקובץ הזה");
        md.AppendLine();
        md.AppendLine($"נוצר באהבל המשפט ב‑{Stamp(c.GeneratedAt)}, ונכתב מחדש אחרי כל סנכרון. עריכה בו אינה משנה דבר בתוכנה.");
        md.AppendLine("כל פריט אומר מאיזה מקור הגיע ומתי נאסף. תאריך שלא נקרא כתוב \"לא ידוע\" ולא הושלם.");
        md.AppendLine("מסמכים מאתר נט המשפט הם **תמונות של עמודים, בלי שכבת טקסט**. מסמכים מממשק בתי תוכנה הם קובצי ה‑PDF כפי שהוגשו.");
        md.AppendLine("הנתיבים יחסיים לתיקייה שבה הקובץ הזה יושב. הגרסה למכונה: `case.json`.");
        md.AppendLine();

        md.AppendLine("## המקורות");
        md.AppendLine();
        foreach (var source in new[] { c.Api, c.Portal })
        {
            var state = source.Collected
                ? $"נאסף{(source.UpdatedAt is { } at ? $" ב‑{Stamp(at)}" : string.Empty)}"
                : "לא נאסף";
            md.AppendLine($"- **{source.Name}:** {state}{(source.Problem is { } p ? $". {p}" : ".")}");
        }
        md.AppendLine();

        md.AppendLine($"## דיונים ({c.Hearings.Count})");
        md.AppendLine();
        if (c.Hearings.Count == 0)
        {
            md.AppendLine(c.Portal.Collected ? "אין דיונים ברשימה שנאספה." : "רשימת הדיונים טרם נאספה.");
        }
        else
        {
            md.AppendLine("| תאריך | שעה | סוג | סטטוס | שופט/ת |");
            md.AppendLine("|---|---|---|---|---|");
            foreach (var h in c.Hearings)
            {
                var time = h.Start is null ? "" : h.End is null ? h.Start : $"{h.Start}–{h.End}";
                md.AppendLine($"| {Cell(h.Date)} | {Cell(time)} | {Cell(h.Type)} | {Cell(h.Status)} | {Cell(h.Judges)} |");
            }
        }
        md.AppendLine();

        var onDisk = c.Entries.Count(e => e.Document?.Path is not null);
        md.AppendLine($"## מסמכים ופריטים ({c.Entries.Count}; {onDisk} מהם שמורים במחשב)");
        md.AppendLine();

        foreach (var e in c.Entries)
        {
            md.AppendLine($"### {(e.Date is null ? "תאריך לא ידוע" : HebrewDate(e.Date))} · {e.KindLabel} · {e.Title}");
            md.AppendLine();
            if (e.By is not null) md.AppendLine($"- **ניתן/נחתם על ידי:** {e.By}");
            md.AppendLine($"- **מקור:** {e.Source}{(e.CollectedAt is { } at ? $", נאסף ב‑{Stamp(at)}" : string.Empty)}" +
                          (e.DateColumn is not null ? $"; התאריך מהעמודה \"{e.DateColumn}\"" : string.Empty));
            md.AppendLine($"- **מסמך:** {File(e.Document)}");
            foreach (var a in e.Attachments) md.AppendLine($"  - {a.Name}: {File(a)}");

            if (e.AsShown is { Count: > 0 } shown)
            {
                md.AppendLine("- **כפי שנט המשפט הציג את השורה:** " +
                              string.Join(" · ", shown.Select(kv => $"{kv.Key}: {kv.Value}")));
            }

            md.AppendLine();
        }

        return md.ToString();
    }

    private static string File(ReadableFile? file) => file switch
    {
        null => "אין מסמך",
        { Path: { } path } => $"[{file.Name}](<{path}>)" + (file.TextLayer ? "" : " — תמונות עמוד, ללא שכבת טקסט"),
        { Problem: { } problem } => $"לא נשמר במחשב — {problem}",
        _ => "לא נשמר במחשב עדיין",
    };

    private static string Cell(string? value) =>
        string.IsNullOrWhiteSpace(value) ? "" : value.Replace("|", "\\|").Replace("\n", " ").Trim();

    private static string Stamp(DateTimeOffset at) =>
        at.ToLocalTime().ToString("dd.MM.yyyy HH:mm", CultureInfo.InvariantCulture);

    private static string HebrewDate(string isoDate) =>
        DateTime.TryParseExact(isoDate, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d)
            ? d.ToString("dd.MM.yyyy", CultureInfo.InvariantCulture)
            : isoDate;

    /// <summary>Written beside, then moved over: a reader never sees half a file.</summary>
    private static void WriteAtomically(string path, string content)
    {
        var temporary = path + ".partial";
        System.IO.File.WriteAllText(temporary, content, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        System.IO.File.Move(temporary, path, overwrite: true);
    }
}
