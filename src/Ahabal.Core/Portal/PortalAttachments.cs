using System.Text.Json;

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

            foreach (var entry in parsed.RootElement.EnumerateArray())
            {
                var key = RowKey(folder, entry);
                if (key is null) continue;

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

                // A key seen twice keeps its first entry: the grid shows the first.
                if (byKey.TryAdd(key, list) && StoreIdOf(folder, entry) is { } storeId) ids[key] = storeId;
            }

            var found = 0;
            foreach (var row in rows)
            {
                var open = row.Actions.Values.FirstOrDefault(a => a.Target == DocumentButton);
                if (open is null || !byKey.TryGetValue(open.Argument, out var list)) continue;

                row.Attachments = list;
                row.StoreId = ids.GetValueOrDefault(open.Argument);
                found += list.Count;
            }

            return found;
        }
    }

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
