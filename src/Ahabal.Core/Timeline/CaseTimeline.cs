using System.Globalization;
using System.Text.RegularExpressions;

using Ahabal.Core.Portal;
using Ahabal.Core.Storage;

namespace Ahabal.Core.Timeline;

/// <summary>Where an entry came from, and what that implies about it.</summary>
public static class TimelineSources
{
    /// <summary>ממשק בתי תוכנה — a contract. Its documents are the filed PDFs.</summary>
    public const string Api = "api";

    /// <summary>אתר נט המשפט — a web page, which can be redesigned without notice.</summary>
    public const string Portal = "portal";
}

/// <summary>The file behind an entry, when the entry has one.</summary>
/// <param name="Source">
/// Which source serves it. The two are not interchangeable: the API's are the filed PDFs
/// and carry a text layer, the portal's are pictures of pages assembled here. A reader
/// deciding whether they can search or copy from a document needs to be told which.
/// </param>
/// <param name="DocumentId">The API's numeric id, for an API document.</param>
/// <param name="Key">The portal row's document postback argument, for a portal document.</param>
/// <param name="Folder">Which portal folder screen the row was on.</param>
/// <param name="Target">The postback control. Always the document button; carried so the
/// client can ask for the fetch without re-deriving it from the row.</param>
/// <param name="Argument">The postback argument that identifies the row.</param>
/// <param name="HasTextLayer">False for anything assembled from page images.</param>
/// <param name="Local">Whether the file is already on this machine.</param>
/// <param name="Problem">Why the last fetch failed, when one did.</param>
public sealed record TimelineDocument(
    string Source,
    long? DocumentId,
    string? Key,
    string? Folder,
    string? Target,
    string? Argument,
    bool HasTextLayer,
    bool Local,
    string? Problem)
{
    /// <summary>
    /// The document's attachments (נספחים) already on this machine, for an API document.
    /// </summary>
    public IReadOnlyList<TimelineAttachment> Attachments { get; init; } = [];

    /// <summary>
    /// False until ממשק בתי תוכנה has answered for this document's attachments. An empty
    /// <see cref="Attachments"/> means "none" only when this is true.
    /// </summary>
    public bool AttachmentsChecked { get; init; }

    /// <summary>Why the last request for the attachments failed, when it did.</summary>
    public string? AttachmentsProblem { get; init; }

    /// <summary>
    /// A portal document's attachments, as its folder screen listed them — on disk or not.
    /// </summary>
    /// <remarks>
    /// Listed whether or not they have been fetched, unlike <see cref="Attachments"/>: the
    /// screen names them, so the case can say what exists before anything was downloaded.
    /// </remarks>
    public IReadOnlyList<TimelinePortalAttachment> PortalAttachments { get; init; } = [];

    /// <summary>
    /// Whether the folder screen's store was read for this row. An empty
    /// <see cref="PortalAttachments"/> means "none" only when this is true.
    /// </summary>
    public bool PortalAttachmentsRead { get; init; }
}

/// <summary>One attachment of a portal document, as its folder screen lists it.</summary>
/// <param name="Key">The postback argument that opens it; also its key in the archive.</param>
/// <param name="Target">The control that opens it, or null when the screen offers no way to.</param>
/// <param name="Published">False when נט המשפט does not offer it for viewing.</param>
public sealed record TimelinePortalAttachment(
    int Number,
    string? Description,
    string? Date,
    string? Key,
    string? Target,
    bool Published,
    bool Local,
    string? Problem)
{
    /// <summary>What it is when it is not a נספח — "תמליל הדיון" for a protocol's transcript.</summary>
    public string? Label { get; init; }
}

/// <summary>One attachment of a document, as the archive holds it.</summary>
/// <param name="Number">Which נספח it is, from 1. Also how it is asked for.</param>
public sealed record TimelineAttachment(int Number, string? Title, string FileName, long SizeBytes);

/// <summary>
/// One thing that happened in a case, from whichever source knows about it.
/// </summary>
/// <remarks>
/// The merged shape is deliberately thin: a date, a kind, a title, and a handle on the
/// file. Everything else the portal printed travels untouched in <see cref="Fields"/> and
/// <see cref="Labels"/>, under נט המשפט's own column names.
///
/// That split is the whole safety argument for merging these lists at all. Mapping a
/// portal table onto fields chosen here is how a "תאריך הגשה" ends up displayed as a
/// "תאריך החלטה" — a mislabelling that reads as data and would be believed. So only three
/// things are read out of a row, each of them recorded with where it was read from, and
/// the row itself is kept intact beside them.
/// </remarks>
public sealed record TimelineItem
{
    public required string Id { get; init; }

    /// <summary>decision · process · protocol · plea · motion.</summary>
    public required string Kind { get; init; }

    /// <summary>What to call that kind on screen, in Hebrew.</summary>
    public required string KindLabel { get; init; }

    /// <summary>
    /// When it happened. Null when no column could be read as a date — never defaulted,
    /// because an entry filed under the wrong day is worse than one the screen admits it
    /// could not place.
    /// </summary>
    public DateTimeOffset? Date { get; init; }

    /// <summary>
    /// Which portal column the date was read from, for a portal row.
    ///
    /// Shown to the reader. These tables' columns have never been catalogued, so the honest
    /// claim is not "this is the filing date" but "this is what the column called
    /// «תאריך הגשה» said".
    /// </summary>
    public string? DateColumn { get; init; }

    public required string Title { get; init; }

    /// <summary>Who signed it, where a source says so.</summary>
    public string? By { get; init; }

    /// <summary>The kind as the source itself typed it — a decision type, a sitting type.</summary>
    public string? Detail { get; init; }

    public required string Source { get; init; }

    /// <summary>When that source last said this.</summary>
    public DateTimeOffset? CollectedAt { get; init; }

    public TimelineDocument? Document { get; init; }

    /// <summary>
    /// The transcript of a portal protocol row that has no document of its own. Where there is
    /// a document, the transcript is under it, in <see cref="TimelineDocument.PortalAttachments"/>.
    /// </summary>
    public IReadOnlyList<TimelinePortalAttachment> Transcripts { get; init; } = [];

    /// <summary>
    /// Whether the store was read for such a row. An empty <see cref="Transcripts"/> means
    /// "none" only when this is true.
    /// </summary>
    public bool TranscriptsRead { get; init; }

    /// <summary>
    /// Set when the other source lists the same entry too.
    ///
    /// Only ever on the entry that was kept, and only after an exact match on both date and
    /// title. A near match keeps both rows, each saying where it came from: two visible
    /// entries are a nuisance, one merged entry built from a guess is a wrong case file.
    /// </summary>
    public string? AlsoIn { get; init; }

    /// <summary>
    /// The other lists this same file appears on, when it appears on more than one.
    ///
    /// A decision is normally also an entity inside a process, and both lists name the same
    /// document — so ממשק בתי תוכנה returns it twice, and a merged view showed it twice.
    /// Folded on the document id rather than on any resemblance: the same file is the same
    /// filing, whichever list it was reached through.
    /// </summary>
    public string? AlsoListedAs { get; init; }

    /// <summary>The portal row exactly as it was drawn, keyed by the grid's column ids.</summary>
    public IReadOnlyDictionary<string, string>? Fields { get; init; }

    /// <summary>נט המשפט's own Hebrew label for each of those columns.</summary>
    public IReadOnlyDictionary<string, string>? Labels { get; init; }
}

/// <summary>How many entries of one kind there are, for the filter chips.</summary>
public sealed record TimelineKind(string Kind, string Label, int Count);

/// <summary>
/// What one source has to say for itself.
/// </summary>
/// <remarks>
/// Carried separately from the entries, and always carried. A merged list cannot show that
/// half of it is missing — the rows that did arrive look like the whole answer — so the
/// state of each source travels alongside rather than being inferred from a count. "Never
/// collected", "collected and empty" and "the collection failed" are three different
/// answers, and only the second one means the case has nothing of that sort in it.
/// </remarks>
public sealed record TimelineSourceStatus(
    string Source,
    bool Collected,
    DateTimeOffset? UpdatedAt,
    string? Problem);

/// <summary>Everything in a case, from both sources, in one order.</summary>
public sealed record CaseTimelineResult
{
    public required string CaseDisplay { get; init; }
    public required IReadOnlyList<TimelineItem> Items { get; init; }
    public required IReadOnlyList<TimelineKind> Kinds { get; init; }
    public required TimelineSourceStatus Api { get; init; }
    public required TimelineSourceStatus PortalStatus { get; init; }

    /// <summary>Entries that name a file.</summary>
    public int WithDocuments { get; init; }

    /// <summary>How many of those files are already on this machine.</summary>
    public int LocalCopies { get; init; }

    /// <summary>Files whose last fetch failed.</summary>
    public int FailedDocuments { get; init; }

    /// <summary>Entries no column could be read as a date for. They sort last.</summary>
    public int Undated { get; init; }
}

/// <summary>
/// Merges everything known about one case into a single list.
/// </summary>
/// <remarks>
/// The application holds a case in two halves because נט המשפט serves it in two halves:
/// decisions, processes and protocols come from ממשק בתי תוכנה, while pleas, motions and
/// hearings are read off the website because the API refuses them with 2627. That split is
/// a fact about the court's systems and there is no reason a lawyer should have to learn
/// it in order to read their own case file — which is what a screen with one tab per source
/// asks them to do.
///
/// So this merges. What it will not do is guess in order to merge:
///
/// <list type="bullet">
/// <item>Only three things are read out of a portal row — a date, a title and the document
/// button — and the whole row travels alongside under the portal's own headers.</item>
/// <item>A row whose date cannot be read keeps a null date and sorts into "ללא תאריך",
/// rather than being placed on a day nobody said.</item>
/// <item>Two entries are folded into one only on an exact match of date and title, and only
/// when the survivor carries the file. Anything less keeps both, each stamped with its
/// source.</item>
/// <item>Every source reports its own state, so an empty list can say whether it is empty
/// or unread.</item>
/// </list>
/// </remarks>
public static class CaseTimeline
{
    private static readonly string[] DateColumnWords = ["תאריך", "מועד"];

    /// <summary>
    /// The one control this application will press on a portal folder screen.
    ///
    /// The rows also carry buttons for viewing history, parties and details. An allow-list
    /// of one, stated here and checked again on the server route, is what keeps "open a
    /// document" from becoming "press whatever this row happens to offer" on a live court
    /// system.
    /// </summary>
    public const string DocumentButton = "_ctl0:btnDocument";

    public static CaseTimelineResult Build(
        string caseDisplay,
        CaseSnapshot? snapshot,
        PortalCaseDetail? detail,
        ArchiveManifest manifest)
    {
        var local = manifest.Documents
            .Where(d => d.LastError is null)
            .Select(d => d.DocumentId)
            .ToHashSet();

        var archived = manifest.Documents
            .Where(d => d.LastError is null)
            .GroupBy(d => d.DocumentId)
            .ToDictionary(g => g.Key, g => g.First());

        var apiFailures = manifest.Documents
            .Where(d => d.LastError is not null)
            .GroupBy(d => d.DocumentId)
            .ToDictionary(g => g.Key, g => g.First().LastError!);

        var portalLocal = manifest.PortalDocuments
            .Where(d => d.LastError is null)
            .Select(d => d.Key)
            .ToHashSet(StringComparer.Ordinal);

        var portalFailures = manifest.PortalDocuments
            .Where(d => d.LastError is not null)
            .GroupBy(d => d.Key, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.First().LastError!, StringComparer.Ordinal);

        var fromApi = new List<TimelineItem>();
        var syncedAt = snapshot?.SyncedAt;

        foreach (var d in snapshot?.Decisions ?? [])
        {
            fromApi.Add(new TimelineItem
            {
                Id = $"decision:{d.DecisionId}",
                Kind = "decision",
                KindLabel = "החלטה",
                Date = d.SignedAt,
                Title = d.Name,
                By = d.SignedBy,
                Detail = d.Type.IsKnown ? d.Type.Label : null,
                Source = TimelineSources.Api,
                CollectedAt = syncedAt,
                Document = ApiDocument(d.DocumentId, local, apiFailures, archived),
            });
        }

        foreach (var p in snapshot?.Processes ?? [])
        {
            fromApi.Add(new TimelineItem
            {
                Id = $"process:{p.EntityId}",
                Kind = "process",
                KindLabel = "הליך",
                Date = p.Date,
                Title = p.DisplayName,
                Detail = p.EntityType.IsKnown ? p.EntityType.Label : null,
                Source = TimelineSources.Api,
                CollectedAt = syncedAt,
                Document = ApiDocument(p.DocumentId, local, apiFailures, archived),
            });
        }

        foreach (var p in snapshot?.Protocols ?? [])
        {
            fromApi.Add(new TimelineItem
            {
                Id = $"protocol:{p.DecisionId}",
                Kind = "protocol",
                KindLabel = "פרוטוקול",
                Date = p.SignedAt,
                Title = p.SittingType.IsKnown ? $"פרוטוקול {p.SittingType.Label}" : "פרוטוקול דיון",
                By = p.SignedBy,
                Detail = p.SittingType.IsKnown ? p.SittingType.Label : null,
                Source = TimelineSources.Api,
                CollectedAt = syncedAt,
                Document = ApiDocument(p.DocumentId, local, apiFailures, archived),
            });
        }

        var fromPortal = new List<TimelineItem>();

        Add(detail?.Pleas, "plea", "כתב טענות", "Pleas");
        Add(detail?.Motions, "motion", "בקשה או החלטה", "Motions");

        // The one list both sources hold. The API's are preferred and the portal's are not
        // shown beside them: they are the same protocols, and the API's arrive as real PDFs
        // with a text layer rather than as pictures of pages. The portal's stand in only
        // for a case ממשק בתי תוכנה refuses outright, where they are the only ones there are.
        if (snapshot is null || snapshot.Protocols.Count == 0)
            Add(detail?.Protocols, "protocol", "פרוטוקול", "Protocols");

        // The same rule for decisions and judgments: the API's when it gave any, the portal's
        // only for a case it refused. A decision given on a motion is already in the list as
        // that motion's entry, and is not shown a second time.
        if (snapshot is null || snapshot.Decisions.Count == 0)
        {
            Add(detail?.Verdicts, "verdict", "פסק דין", "Verdicts");

            // A judgment is listed under "החלטות בתיק" too, with the same document. Kept as the
            // judgment: folded into a decision it lost its kind, and 56001-12-22 had no "פסק דין"
            // in its list at all — only a decision noting it "also appears as" one.
            var skip = PortalDecisions.AlsoUnderMotions(detail?.Decisions, detail?.Motions);
            foreach (var verdict in detail?.Verdicts?.Rows ?? [])
            {
                if (verdict.Actions.Values.FirstOrDefault(a => a.Target == DocumentButton) is { } v)
                    skip.Add(v.Argument);
            }

            Add(detail?.Decisions, "decision", "החלטה", "Decisions", skip);
        }

        IReadOnlyList<TimelinePortalAttachment> AttachmentsOf(PortalRow row) =>
            row.Attachments is not { } attachments
                ? []
                : [.. attachments.Select(a => new TimelinePortalAttachment(
                    a.Number,
                    a.Description,
                    a.PresentedAt is { Length: >= 10 } at ? at[..10].Replace('/', '.') : a.PresentedAt,
                    a.Open?.Argument,
                    a.Open?.Target,
                    a.Published,
                    a.Open is { } o && portalLocal.Contains(o.Argument),
                    a.Open is { } f ? portalFailures.GetValueOrDefault(f.Argument) : null)
                {
                    Label = a.Label,
                })];

        void Add(PortalTable? table, string kind, string kindLabel, string folder, HashSet<string>? skip = null)
        {
            if (table is null) return;

            for (var index = 0; index < table.Rows.Count; index++)
            {
                var row = table.Rows[index];
                var (date, column) = ReadDate(row);
                var open = row.Actions.Values.FirstOrDefault(a => a.Target == DocumentButton);
                var key = string.IsNullOrWhiteSpace(open?.Argument) ? null : open!.Argument;

                if (key is not null && skip?.Contains(key) == true) continue;

                fromPortal.Add(new TimelineItem
                {
                    // The document key identifies the row where there is one. Where there
                    // is not, the position does — two rows of the same list are otherwise
                    // indistinguishable, and an id that collides would have one of them
                    // silently replace the other in every set this feeds.
                    Id = key is not null ? $"{folder}:{key}" : $"{folder}:#{index}",
                    Kind = kind,
                    KindLabel = kindLabel,
                    Date = date,
                    DateColumn = column,
                    Title = PortalMapper.RowTitle(row) ?? $"{kindLabel} ללא כותרת",
                    Source = TimelineSources.Portal,
                    CollectedAt = table.CollectedAt,
                    Document = key is null ? null : new TimelineDocument(
                        TimelineSources.Portal,
                        DocumentId: null,
                        Key: key,
                        Folder: folder,
                        Target: open!.Target,
                        Argument: open.Argument,
                        // Assembled from page images. Nothing in it can be searched, copied
                        // or read aloud, and a reader who assumes otherwise gets silence.
                        HasTextLayer: false,
                        Local: portalLocal.Contains(key),
                        Problem: portalFailures.GetValueOrDefault(key))
                    {
                        PortalAttachmentsRead = row.Attachments is not null,
                        PortalAttachments = AttachmentsOf(row),
                    },
                    // A sitting whose transcript is offered and whose protocol is not.
                    Transcripts = key is null && kind == "protocol" ? AttachmentsOf(row) : [],
                    TranscriptsRead = key is null && kind == "protocol" && row.Attachments is not null,
                    Fields = row.Fields,
                    Labels = row.Labels,
                });
            }
        }

        var items = Merge(fromApi, fromPortal);

        var kinds = items
            .GroupBy(i => (i.Kind, i.KindLabel))
            .Select(g => new TimelineKind(g.Key.Kind, g.Key.KindLabel, g.Count()))
            .OrderByDescending(k => k.Count)
            .ToList();

        return new CaseTimelineResult
        {
            CaseDisplay = caseDisplay,
            Items = items,
            Kinds = kinds,
            Api = new TimelineSourceStatus(
                TimelineSources.Api,
                Collected: syncedAt is not null,
                UpdatedAt: syncedAt,
                Problem: manifest.ApiProblem),
            PortalStatus = new TimelineSourceStatus(
                TimelineSources.Portal,
                Collected: detail is not null,
                UpdatedAt: detail?.CollectedAt,
                Problem: PortalProblem(detail)),
            WithDocuments = items.Count(i => i.Document is not null),
            LocalCopies = items.Count(i => i.Document is { Local: true }),
            FailedDocuments = items.Count(i => i.Document?.Problem is not null),
            Undated = items.Count(i => i.Date is null),
        };
    }

    private static TimelineDocument? ApiDocument(
        long? documentId,
        HashSet<long> local,
        Dictionary<long, string> failures,
        Dictionary<long, ArchivedDocument> archived)
    {
        if (documentId is not { } id) return null;

        var entry = archived.GetValueOrDefault(id);

        return new TimelineDocument(
            TimelineSources.Api,
            DocumentId: id,
            Key: null,
            Folder: null,
            Target: null,
            Argument: null,
            // The filed PDF, as נט המשפט stored it.
            HasTextLayer: true,
            Local: local.Contains(id),
            Problem: failures.GetValueOrDefault(id))
        {
            Attachments = entry is null
                ? []
                : [.. entry.Attachments
                    .OrderBy(a => a.Number)
                    .Select(a => new TimelineAttachment(a.Number, a.Title, a.FileName, a.SizeBytes))],
            AttachmentsChecked = entry?.AttachmentsCheckedAt is not null,
            AttachmentsProblem = entry?.AttachmentsError,
        };
    }

    /// <summary>
    /// Everything the portal could not read about this case, in one sentence or none.
    /// </summary>
    private static string? PortalProblem(PortalCaseDetail? detail)
    {
        if (detail is null) return null;

        var problems = new[]
        {
            detail.Problem,
            detail.Pleas?.Problem,
            detail.Motions?.Problem,
            detail.Protocols?.Problem,
        }.Where(p => !string.IsNullOrWhiteSpace(p)).Distinct(StringComparer.Ordinal).ToList();

        return problems.Count == 0 ? null : string.Join(" · ", problems);
    }

    /// <summary>
    /// Folds the two lists into one, and folds two entries into one only when it is certain.
    /// </summary>
    /// <remarks>
    /// The temptation is to match loosely — same week, similar title — because the two
    /// sources really do describe the same events and a merged list looks tidier. The cost
    /// of a wrong fold is that one of the two disappears, and the one that disappears might
    /// be the only one that carried the file. So the match is exact on the day and on the
    /// title, and it only happens when the entry being kept has the document. Anything else
    /// keeps both rows, each stamped with where it came from.
    /// </remarks>
    private static List<TimelineItem> Merge(List<TimelineItem> fromApi, List<TimelineItem> fromPortal)
    {
        // Within a source first: the same file reached through two of its lists.
        fromApi = FoldSameFile(fromApi);
        fromPortal = FoldSameFile(fromPortal);

        var byKey = new Dictionary<string, TimelineItem>(StringComparer.Ordinal);

        foreach (var item in fromApi)
        {
            if (MatchKey(item) is { } key) byKey.TryAdd(key, item);
        }

        var folded = new HashSet<string>(StringComparer.Ordinal);
        var kept = new List<TimelineItem>();

        foreach (var item in fromPortal)
        {
            if (MatchKey(item) is { } key
                && byKey.TryGetValue(key, out var twin)
                // Only when the survivor is the one that can be opened. An API entry with no
                // file must not absorb a portal row that has one — they would look like the
                // same entry, and the readable copy would be the one that vanished.
                && twin.Document is not null)
            {
                folded.Add(key);
                continue;
            }

            kept.Add(item);
        }

        var all = fromApi
            .Select(i => MatchKey(i) is { } key && folded.Contains(key)
                ? i with { AlsoIn = TimelineSources.Portal }
                : i)
            .Concat(kept)
            .ToList();

        return
        [
            // Undated last, and not by sorting them to the epoch: null has to stay
            // distinguishable from "very old" all the way to the screen.
            .. all
                .OrderBy(i => i.Date is null)
                .ThenByDescending(i => i.Date)
                .ThenBy(i => i.KindLabel, StringComparer.Ordinal)
                .ThenBy(i => i.Title, StringComparer.Ordinal),
        ];
    }

    /// <summary>
    /// Which list a filing is best described by, when it is on more than one.
    /// </summary>
    /// <remarks>
    /// A document reached through the process list is the same document reached through the
    /// decision list, described more thinly — the decision record carries who signed it and
    /// what kind of decision it is, while the process entity carries its position inside a
    /// process. So the decision survives.
    /// </remarks>
    private static readonly Dictionary<string, int> KindPrecedence = new(StringComparer.Ordinal)
    {
        ["decision"] = 0,
        ["protocol"] = 1,
        ["plea"] = 2,
        ["motion"] = 3,
        ["process"] = 4,
    };

    /// <summary>
    /// Folds entries that point at the same file.
    /// </summary>
    /// <remarks>
    /// This is the one fold that involves no judgement at all. Everywhere else two entries
    /// are only the same entry if a date and a title match exactly, and even then only
    /// under conditions — because a resemblance is not an identity. A document id *is* an
    /// identity: two rows naming document 500000002 are two views of one file.
    ///
    /// It is not a nicety. ממשק בתי תוכנה returns a decision on both GetDecisionList and
    /// GetProcessList, so before this every decision with a document appeared twice in the
    /// merged list — once as "החלטה" and once as "הליך", identical in every visible respect.
    /// The old per-source tabs hid it by never putting the two lists on the same screen.
    ///
    /// A dated entry outranks an undated one whatever its kind: the fold must never be the
    /// reason a filing loses the only date anyone knew for it.
    /// </remarks>
    private static List<TimelineItem> FoldSameFile(List<TimelineItem> items)
    {
        var folded = items.Where(i => FileIdentity(i) is null).ToList();

        foreach (var group in items
                     .Where(i => FileIdentity(i) is not null)
                     .GroupBy(FileIdentity, StringComparer.Ordinal))
        {
            var ordered = group
                .OrderBy(i => i.Date is null)
                .ThenBy(i => KindPrecedence.GetValueOrDefault(i.Kind, int.MaxValue))
                .ThenBy(i => i.Id, StringComparer.Ordinal)
                .ToList();

            var others = ordered
                .Skip(1)
                .Select(i => i.KindLabel)
                .Where(label => label != ordered[0].KindLabel)
                .Distinct(StringComparer.Ordinal)
                .ToList();

            folded.Add(others.Count == 0
                ? ordered[0]
                : ordered[0] with { AlsoListedAs = string.Join(" · ", others) });
        }

        return folded;
    }

    /// <summary>
    /// The file an entry points at, in a form that is comparable within one source.
    /// </summary>
    /// <returns>
    /// Null when the entry names no file — those are never folded, because without a
    /// document there is nothing that proves two rows describe one thing.
    /// </returns>
    private static string? FileIdentity(TimelineItem item) => item.Document switch
    {
        { DocumentId: { } id } => $"api:{id}",
        { Key: { } key } => $"portal:{key}",
        _ => null,
    };

    /// <summary>
    /// The identity of an entry for matching purposes: the day it happened and its title.
    /// </summary>
    /// <returns>Null for an entry with no date, which is never folded into anything.</returns>
    private static string? MatchKey(TimelineItem item)
    {
        if (item.Date is not { } date) return null;
        return $"{date:yyyy-MM-dd}|{Normalise(item.Title)}";
    }

    /// <summary>Collapses whitespace. Nothing else — an exact match has to stay exact.</summary>
    private static string Normalise(string title) =>
        Regex.Replace(title.Trim(), @"\s+", " ");

    /// <summary>
    /// The date a portal row is about, and which column said so.
    /// </summary>
    /// <remarks>
    /// Columns whose label names a date are read first, in the order the grid drew them. If
    /// none of them parses, and exactly one other column in the row holds something that is
    /// unambiguously a date, that is used — and the column it came from travels with it, so
    /// the screen can say "read from «…»" rather than asserting a filing date it does not
    /// know. Two candidates and no labelled column means no date: a row placed on the wrong
    /// day is worse than a row the list admits it could not place.
    /// </remarks>
    internal static (DateTimeOffset? At, string? Column) ReadDate(PortalRow row)
    {
        var labelled = row.Fields.Keys
            .Where(id => row.Labels.TryGetValue(id, out var label)
                         && DateColumnWords.Any(w => label.Contains(w, StringComparison.Ordinal)));

        foreach (var id in labelled)
        {
            if (PortalMapper.ParseWhen(row.Fields[id], null) is { } at)
                return (at, row.Labels[id]);
        }

        var candidates = row.Fields
            .Where(f => PortalMapper.ParseWhen(f.Value, null) is not null)
            .ToList();

        if (candidates.Count != 1) return (null, null);

        var only = candidates[0];
        return (
            PortalMapper.ParseWhen(only.Value, null),
            row.Labels.GetValueOrDefault(only.Key, only.Key));
    }

    /// <summary>Formats a date the way a Hebrew reader writes one. For file names and logs.</summary>
    internal static string Format(DateTimeOffset? date) =>
        date?.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture) ?? "—";
}
