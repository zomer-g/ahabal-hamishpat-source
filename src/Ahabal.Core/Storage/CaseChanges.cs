using Ahabal.Core.Timeline;

namespace Ahabal.Core.Storage;

/// <summary>Something that appeared in a case after this machine had already seen the case.</summary>
public sealed class CaseChangeEntry
{
    public required string Id { get; set; }
    public required string Kind { get; set; }
    public required string KindLabel { get; set; }
    public required string Title { get; set; }

    /// <summary>The date the entry itself carries. Null when no source could place it.</summary>
    public DateTimeOffset? Date { get; set; }

    /// <summary>Which source first listed it.</summary>
    public required string Source { get; set; }

    /// <summary>When this machine first saw it — which is what "new" means here.</summary>
    public required DateTimeOffset FirstSeenAt { get; set; }
}

/// <summary>What this machine has already seen in one case.</summary>
public sealed class CaseChanges
{
    public required string CaseStorageKey { get; set; }

    /// <summary>
    /// Every entry id ever observed in this case.
    ///
    /// The set, rather than a comparison against the previous snapshot, because a snapshot
    /// is replaced on every sync and a comparison against it would re-announce anything
    /// that briefly went missing — a folder screen that failed to load once is enough to
    /// make an entire list "new" the next time it works.
    /// </summary>
    public List<string> Seen { get; set; } = [];

    /// <summary>
    /// When the first observation was taken.
    ///
    /// Null until a case has been read once. The first read establishes the baseline and
    /// announces nothing: everything in a case is new to this machine the moment it is
    /// added, and reporting twenty items as "new since last time" on the first sync is
    /// noise that teaches the panel to be ignored.
    /// </summary>
    public DateTimeOffset? BaselineAt { get; set; }

    /// <summary>Recent arrivals, newest first.</summary>
    public List<CaseChangeEntry> Recent { get; set; } = [];
}

/// <summary>
/// Tracks what is new in a case between one sync and the next.
/// </summary>
/// <remarks>
/// Everything here is computed from what is already on the disk. There is no extra call to
/// נט המשפט, no extra PIN entry and nothing that counts against the portal's rate limit —
/// a sync writes its results, and this reads them and notices what it had not seen before.
///
/// This is what makes the application worth opening in the morning: without it, finding out
/// that a decision was issued overnight means remembering what the case looked like
/// yesterday.
/// </remarks>
public static class CaseChangeLog
{
    /// <summary>How many arrivals to keep per case. Enough for a long weekend, not a log.</summary>
    private const int Keep = 40;

    /// <summary>How long an arrival stays interesting.</summary>
    private static readonly TimeSpan Window = TimeSpan.FromDays(30);

    private static string PathFor(string caseStorageKey) =>
        Path.Combine(CaseArchive.DirectoryFor(caseStorageKey), "changes.dat");

    public static CaseChanges Load(string caseStorageKey) =>
        ProtectedStore.Read<CaseChanges>(PathFor(caseStorageKey))
        ?? new CaseChanges { CaseStorageKey = caseStorageKey };

    /// <summary>
    /// Records what a freshly built timeline holds, and reports what had not been seen.
    /// </summary>
    /// <returns>
    /// The entries that are new to this machine. Empty on the very first observation of a
    /// case, which establishes the baseline rather than reporting the whole case as news.
    /// </returns>
    public static IReadOnlyList<CaseChangeEntry> Record(
        string caseStorageKey, CaseTimelineResult timeline, DateTimeOffset now)
    {
        // A timeline built while both sources were unreadable is not evidence that a case
        // has become empty, and treating it as such would silently reset the baseline —
        // so the next successful sync would report the entire case as new.
        if (timeline.Items.Count == 0) return [];

        var changes = Load(caseStorageKey);
        var seen = changes.Seen.ToHashSet(StringComparer.Ordinal);

        var arrivals = timeline.Items
            .Where(i => !seen.Contains(i.Id))
            .Select(i => new CaseChangeEntry
            {
                Id = i.Id,
                Kind = i.Kind,
                KindLabel = i.KindLabel,
                Title = i.Title,
                Date = i.Date,
                Source = i.Source,
                FirstSeenAt = now,
            })
            .ToList();

        changes.Seen = [.. seen.Concat(arrivals.Select(a => a.Id))];

        if (changes.BaselineAt is null)
        {
            // The first look. Everything is recorded as seen and nothing is announced.
            changes.BaselineAt = now;
            changes.Recent = [];
            Save(changes);
            return [];
        }

        changes.Recent =
        [
            .. arrivals
                .Concat(changes.Recent)
                .Where(e => now - e.FirstSeenAt < Window)
                .DistinctBy(e => e.Id, StringComparer.Ordinal)
                .OrderByDescending(e => e.FirstSeenAt)
                .Take(Keep),
        ];

        Save(changes);
        return arrivals;
    }

    private static void Save(CaseChanges changes)
    {
        Directory.CreateDirectory(CaseArchive.DirectoryFor(changes.CaseStorageKey));
        ProtectedStore.Write(PathFor(changes.CaseStorageKey), changes);
    }

    /// <summary>Forgets a case's history, for when the case leaves the tracked list.</summary>
    public static void Forget(string caseStorageKey)
    {
        var path = PathFor(caseStorageKey);
        if (File.Exists(path)) File.Delete(path);
    }
}

/// <summary>When the lawyer last said they had read what was new.</summary>
public sealed class WhatsNewState
{
    public DateTimeOffset? AcknowledgedAt { get; set; }
}

/// <summary>
/// The line between "new" and "already read", set by the reader rather than by a clock.
/// </summary>
/// <remarks>
/// Deliberately explicit. A panel that cleared itself after a day, or on the next launch,
/// would hide a decision from someone who opened the application, was interrupted, and came
/// back tomorrow — which is most mornings. Nothing disappears here until it has been marked
/// as read.
/// </remarks>
public static class WhatsNewStore
{
    private static string File => Path.Combine(AppPaths.Root, "whats-new.dat");

    public static WhatsNewState Load() =>
        ProtectedStore.Read<WhatsNewState>(File) ?? new WhatsNewState();

    public static void Acknowledge(DateTimeOffset at) =>
        ProtectedStore.Write(File, new WhatsNewState { AcknowledgedAt = at });
}
