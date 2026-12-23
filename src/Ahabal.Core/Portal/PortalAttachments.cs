using System.Text.Json;
using System.Text.RegularExpressions;

namespace Ahabal.Core.Portal;

/// <summary>
/// Reads a folder screen's attachments (נספחים) and hangs them on the rows they belong to.
/// </summary>
/// <remarks>
/// Mapped live on 17.10, in two recordings of a person clicking the eye beside a נספח
/// (docs/PORTAL-MAP.md, "נספחים"). The two screens differ in every detail that matters:
///
/// | | כתבי טענות | בקשות והוראות |
/// |---|---|---|
/// | store | <c>PleaDocumentsGridArrayStore</c> | <c>MotionsAndInstructionsGridArrayStore</c> |
/// | the row's own document button | <c>CaseID&amp;DocumentID</c> | <c>EntityID</c> |
/// | an attachment's eye | <c>_ctl0:btnDocument</c>, <c>CaseID&amp;DocumentID&amp;MediaType</c> | <c>_ctl0:btnViewAttachedDocuments</c>, <c>DocumentID&amp;MediaType</c> |
///
/// Both postbacks are the ones the screen's own cell renderers build from the same store,
/// and both were seen to open the ordinary document viewer. Nothing here is inferred from
/// markup alone.
/// </remarks>
public static class PortalAttachments
{
    /// <summary>The motions screen's attachment button — the one control added to the allow-list for them.</summary>
    public const string MotionAttachmentButton = "_ctl0:btnViewAttachedDocuments";

    /// <summary>The pleas screen opens its attachments through its ordinary document button.</summary>
    public const string DocumentButton = "_ctl0:btnDocument";

    /// <summary>
    /// The protocols screen's transcript button. Clicked live on 21.10 with the row's
    /// TranscriptionOrderDocumentID: it opens the ordinary viewer, like every other document.
    /// </summary>
    public const string TranscriptButton = "_ctl0:btnGetTranscriptionDocument";

    /// <summary>What a transcript is called wherever its protocol's attachments are listed.</summary>
    public const string TranscriptLabel = "תמליל הדיון";

    /// <summary>The hidden input each screen keeps its rows in, or null for a screen without one.</summary>
    public static string? StoreFor(PortalCaseCollector.Folder folder) => folder switch
    {
        PortalCaseCollector.Folder.Pleas => "PleaDocumentsGridArrayStore",
        PortalCaseCollector.Folder.Motions => "MotionsAndInstructionsGridArrayStore",
        PortalCaseCollector.Folder.Decisions or PortalCaseCollector.Folder.Verdicts => "DecisionListGridArrayStore",
        PortalCaseCollector.Folder.Protocols => "CaseProtocolGridArrayStore",
        _ => null,
    };

    /// <summary>
    /// Whether a screen may be sent this postback to open a document or an attachment.
    /// </summary>
    /// <remarks>
    /// An allow-list, per screen. The rows also carry buttons for viewing history, parties and
    /// details, and none of them is pressed unattended on a live court system.
    /// </remarks>
    public static bool IsDocumentButton(PortalCaseCollector.Folder folder, string target) =>
        target == DocumentButton ||
        (folder == PortalCaseCollector.Folder.Motions && target == MotionAttachmentButton) ||
        (folder == PortalCaseCollector.Folder.Protocols && target == TranscriptButton);

    /// <summary>
    /// Sets <see cref="PortalRow.Attachments"/> on every row the store has an entry for.
    /// </summary>
    /// <returns>How many attachments were found, or null when the store could not be read.</returns>
    public static int? Attach(PortalCaseCollector.Folder folder, IReadOnlyList<PortalRow> rows, string? storeJson)
    {
        if (StoreFor(folder) is null || string.IsNullOrWhiteSpace(storeJson)) return null;

        JsonDocument parsed;
        try
        {
            parsed = JsonDocument.Parse(storeJson);
        }
        catch (JsonException)
        {
            return null;
        }

        using (parsed)
        {
            if (parsed.RootElement.ValueKind != JsonValueKind.Array) return null;

            var byKey = new Dictionary<string, List<PortalAttachment>>(StringComparer.Ordinal);
            var ids = new Dictionary<string, string>(StringComparer.Ordinal);
            var sittings = new List<Sitting>();

            foreach (var entry in parsed.RootElement.EnumerateArray())
            {
                // A protocol entry without a document has no key, and may still hold a transcript.
                var key = RowKey(folder, entry);
                if (key is null && folder != PortalCaseCollector.Folder.Protocols) continue;

                var list = new List<PortalAttachment>();

                // A protocol's transcript, when one was ordered and is on offer. Listed under the
                // protocol it transcribes, as the screen shows it, and fetched like a נספח.
                if (folder == PortalCaseCollector.Folder.Protocols &&
                    Long(entry, "TranscriptionOrderDocumentID") is { } transcript && transcript != 0)
                {
                    var offered = entry.TryGetProperty("IsTranscriptionOrderIDCPublished", out var tp) &&
                                  tp.ValueKind == JsonValueKind.True;

                    list.Add(new PortalAttachment(
                        1, transcript, null, Text(entry, "SittingDateString"), null, offered,
                        offered ? new PortalPostback(TranscriptButton, transcript.ToString()) : null,
                        TranscriptLabel));
                }

                if (entry.TryGetProperty("Attch", out var attachments) &&
                    attachments.ValueKind == JsonValueKind.Array)
                {
                    foreach (var a in attachments.EnumerateArray())
                    {
                        if (Long(a, "DocumentID") is not { } id) continue;

                        var media = Text(a, "MediaType");
                        var published = a.TryGetProperty("IsIDCPublished", out var p) &&
                                        p.ValueKind == JsonValueKind.True;

                        list.Add(new PortalAttachment(
                            list.Count + 1,
                            id,
                            NullIfBlank(Text(a, "DocumentDesc")),
                            Text(a, "PresentationDate"),
                            media,
                            published,
                            published ? OpenFor(folder, a, id, media) : null));
                    }
                }

                if (folder == PortalCaseCollector.Folder.Protocols &&
                    SittingKey(Text(entry, "SittingDateString"), Text(entry, "Pages")) is { } sitting)
                {
                    sittings.Add(new Sitting(sitting, list, StoreIdOf(folder, entry)));
                }

                if (key is null) continue;

                // A key seen twice keeps its first entry: the grid shows the first.
                if (byKey.TryAdd(key, list) && StoreIdOf(folder, entry) is { } storeId) ids[key] = storeId;
            }

            var found = 0;
            foreach (var row in rows)
            {
                var open = row.Actions.Values.FirstOrDefault(a => a.Target == DocumentButton);
                if (open is not null && byKey.TryGetValue(open.Argument, out var list))
                {
                    row.Attachments = list;
                    row.StoreId = ids.GetValueOrDefault(open.Argument);
                }
                else if (folder == PortalCaseCollector.Folder.Protocols && open is null)
                {
                    AttachWithoutDocument(row, rows, sittings);
                }

                found += row.Attachments?.Count ?? 0;
            }

            return found;
        }
    }

    /// <summary>One protocol entry of the store, by the sitting it is about.</summary>
    private sealed record Sitting(string Key, List<PortalAttachment> Attachments, string? StoreId);

    /// <summary>
    /// Finds the transcript of a protocol row that has no document button of its own.
    /// </summary>
    /// <remarks>
    /// נט המשפט can offer a sitting's transcript while showing no protocol document (seen
    /// 23.12). Such a row has nothing to match on by id, so it is matched by what it shows —
    /// the sitting's date and its page range, together — and only when exactly one row and
    /// one entry carry that pair. Failing that, a transcript button drawn in the row itself
    /// is enough: it is the control the screen offers, with its own argument. Neither, and
    /// the row stays "not read".
    /// </remarks>
    private static void AttachWithoutDocument(
        PortalRow row, IReadOnlyList<PortalRow> rows, List<Sitting> sittings)
    {
        var matches = sittings.Where(s => Shows(row, s.Key)).ToList();
        if (matches is [var only] && rows.Count(r => Shows(r, only.Key)) == 1)
        {
            row.Attachments = only.Attachments;
            row.StoreId = only.StoreId;
        }

        if (row.Attachments is { Count: > 0 }) return;

        var button = row.Actions.Values.FirstOrDefault(a => a.Target == TranscriptButton);
        if (button is not null && long.TryParse(button.Argument, out var id) && id != 0)
            row.Attachments = [new PortalAttachment(1, id, null, null, null, true, button, TranscriptLabel)];
    }

    /// <summary>A sitting's date and page range as digits alone; null unless both are there.</summary>
    private static string? SittingKey(string? date, string? pages) =>
        Digits(date) is { Length: > 0 } d && Digits(pages) is { Length: > 0 } p ? $"{d}|{p}" : null;

    private static bool Shows(PortalRow row, string sitting)
    {
        var parts = sitting.Split('|');
        var shown = row.Fields.Values.Select(Digits).ToList();
        return shown.Contains(parts[0]) && shown.Contains(parts[1]);
    }

    /// <summary>The numbers in a cell, so spacing and direction marks do not decide a match.</summary>
    private static string Digits(string? text) =>
        string.Join('-', Regex.Matches(text ?? string.Empty, "[0-9]+").Select(m => m.Value));

    /// <summary>
    /// What the screen offers on each protocol row that ended with nothing to open, for the log.
    /// </summary>
    /// <remarks>
    /// Control names and the store's own status fields, never content. Without it, a row that
    /// came back empty says nothing about whether the site offered something this cannot open.
    /// </remarks>
    public static IReadOnlyList<string> DescribeUnopened(
        PortalCaseCollector.Folder folder, IReadOnlyList<PortalRow> rows, string? storeJson)
    {
        if (folder != PortalCaseCollector.Folder.Protocols) return [];

        var states = new List<(string Key, string State)>();
        try
        {
            using var parsed = JsonDocument.Parse(storeJson ?? "[]");
            if (parsed.RootElement.ValueKind == JsonValueKind.Array)
            {
                foreach (var entry in parsed.RootElement.EnumerateArray())
                {
                    if (SittingKey(Text(entry, "SittingDateString"), Text(entry, "Pages")) is not { } key) continue;

                    states.Add((key, string.Join(", ", StatusFields
                        .Where(f => entry.TryGetProperty(f, out _))
                        .Select(f => $"{f}={entry.GetProperty(f).GetRawText()}"))));
                }
            }
        }
        catch (JsonException)
        {
            // The caller has already logged that the store could not be read.
        }

        var lines = new List<string>();
        for (var i = 0; i < rows.Count; i++)
        {
            var row = rows[i];
            if (row.Actions.Values.Any(a => a.Target == DocumentButton)) continue;
            if (row.Attachments?.Any(a => a.Open is not null) == true) continue;

            var buttons = row.Actions.Values.Select(a => a.Target).Distinct().ToList();
            var state = states.Where(s => Shows(row, s.Key)).Select(s => s.State).ToList();

            lines.Add($"שורה {i + 1} בלי מסמך ובלי תמליל שאפשר לפתוח. כפתורים: " +
                      (buttons.Count == 0 ? "אין" : string.Join(", ", buttons)) +
                      "; במאגר: " + (state.Count == 0 ? "לא נמצאה" : string.Join(" / ", state)));
        }

        return lines;
    }

    private static readonly string[] StatusFields =
    [
        "DocumentID", "IsIDCPublished", "IsRecorded", "TranscriptionOrderDocumentID",
        "TranscriptionOrderAutoStatusID", "IsTranscriptionOrderIDCPublished",
    ];

    /// <summary>What the row's own document button carries, rebuilt from the store's entry.</summary>
    private static string? RowKey(PortalCaseCollector.Folder folder, JsonElement entry) => folder switch
    {
        PortalCaseCollector.Folder.Pleas =>
            Long(entry, "CaseID") is { } c && Long(entry, "DocumentID") is { } d ? $"{c}&{d}" : null,
        PortalCaseCollector.Folder.Motions =>
            Long(entry, "EntityID") is { } e ? e.ToString() : null,
        // Recorded 21.10: the document button sends DocumentID&1 ("&2" is the summary).
        PortalCaseCollector.Folder.Decisions or PortalCaseCollector.Folder.Verdicts =>
            Long(entry, "DocumentID") is { } doc ? $"{doc}&1" : null,
        // The protocol's own document button sends its DocumentID alone.
        PortalCaseCollector.Folder.Protocols =>
            Long(entry, "DocumentID") is { } protocol ? protocol.ToString() : null,
        _ => null,
    };

    private static string? StoreIdOf(PortalCaseCollector.Folder folder, JsonElement entry) => folder switch
    {
        PortalCaseCollector.Folder.Motions => Long(entry, "EntityID")?.ToString(),
        PortalCaseCollector.Folder.Decisions or PortalCaseCollector.Folder.Verdicts =>
            Long(entry, "DecisionID")?.ToString(),
        PortalCaseCollector.Folder.Pleas => Long(entry, "DocumentID")?.ToString(),
        PortalCaseCollector.Folder.Protocols => Long(entry, "ProtocolID")?.ToString(),
        _ => null,
    };

    private static PortalPostback? OpenFor(
        PortalCaseCollector.Folder folder, JsonElement attachment, long id, string? media)
    {
        if (string.IsNullOrEmpty(media)) return null;

        return folder switch
        {
            PortalCaseCollector.Folder.Pleas when Long(attachment, "CaseID") is { } c =>
                new PortalPostback(DocumentButton, $"{c}&{id}&{media}"),
            PortalCaseCollector.Folder.Motions =>
                new PortalPostback(MotionAttachmentButton, $"{id}&{media}"),
            _ => null,
        };
    }

    private static long? Long(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) ? v.ValueKind switch
        {
            JsonValueKind.Number when v.TryGetInt64(out var n) => n,
            JsonValueKind.String when long.TryParse(v.GetString(), out var n) => n,
            _ => null,
        } : null;

    private static string? Text(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    private static string? NullIfBlank(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();
}
