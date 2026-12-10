using System.Text;
using System.Text.Json;

namespace Ahabal.Core.Storage;

/// <summary>A submission the user is preparing. Persisted on every change.</summary>
public sealed class SubmissionDraft
{
    public required string Id { get; set; }
    public string? CaseStorageKey { get; set; }
    public string? CaseDisplay { get; set; }
    public string? SubmissionTaskId { get; set; }
    public string? DocumentTypeName { get; set; }
    public string? Party { get; set; }
    public string? Description { get; set; }

    /// <summary>
    /// The attached files, held as copies under the draft's own folder.
    ///
    /// Previously a list of typed-in paths, which meant the draft referenced files rather
    /// than holding them — moving or deleting an original silently broke a filing that
    /// still looked complete. A picker and a drop both hand over bytes, not paths, so the
    /// bytes are what gets kept.
    /// </summary>
    public List<DraftFile> Files { get; set; } = [];

    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.Now;
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.Now;

    /// <summary>Set once the draft has been exported or submitted; never cleared.</summary>
    public string? CompletedAs { get; set; }
    public DateTimeOffset? CompletedAt { get; set; }
}

/// <summary>
/// Drafts and the submission audit log.
///
/// Drafts are permanent, not session state. That is partly WCAG SC 2.2.6 — data must
/// survive at least 20 hours of inactivity — but mostly it is that a lawyer assembling a
/// filing may be interrupted for a day, and losing that work to a crash or a closed window
/// would be unforgivable in this application.
///
/// The audit log is append-only. A filing is not undoable, so there has to be a record of
/// exactly what was prepared and when, independent of whether the transmission succeeded.
/// </summary>
public sealed class SubmissionStore
{
    private readonly Lock _gate = new();
    private List<SubmissionDraft> _drafts;

    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    public SubmissionStore() =>
        _drafts = ProtectedStore.Read<List<SubmissionDraft>>(DraftsFile) ?? [];

    private static string DraftsFile => Path.Combine(AppPaths.Root, "submission-drafts.json");

    public IReadOnlyList<SubmissionDraft> All
    {
        get { lock (_gate) return [.. _drafts]; }
    }

    public SubmissionDraft? Find(string id)
    {
        lock (_gate) return _drafts.FirstOrDefault(d => d.Id == id);
    }

    public SubmissionDraft Save(SubmissionDraft draft)
    {
        lock (_gate)
        {
            draft.UpdatedAt = DateTimeOffset.Now;

            var index = _drafts.FindIndex(d => d.Id == draft.Id);
            if (index >= 0) _drafts[index] = draft;
            else _drafts.Add(draft);

            Persist();
            return draft;
        }
    }

    public bool Remove(string id)
    {
        lock (_gate)
        {
            var removed = _drafts.RemoveAll(d => d.Id == id) > 0;
            if (removed) Persist();
            return removed;
        }
    }

    private void Persist() => ProtectedStore.Write(DraftsFile, _drafts);

    /// <summary>
    /// Appends to the audit log. Never rewrites and never deletes: this is the record that
    /// a filing was prepared, and it has to outlive any later change to the draft.
    /// </summary>
    public static void Audit(string action, object details)
    {
        Directory.CreateDirectory(AppPaths.AuditDirectory);
        var path = Path.Combine(AppPaths.AuditDirectory, $"submissions-{DateTime.Now:yyyy-MM}.jsonl");

        var entry = JsonSerializer.Serialize(
            new { at = DateTimeOffset.Now, action, details }, Json);

        File.AppendAllText(path, entry.ReplaceLineEndings(" ") + Environment.NewLine, new UTF8Encoding(true));
    }
}
