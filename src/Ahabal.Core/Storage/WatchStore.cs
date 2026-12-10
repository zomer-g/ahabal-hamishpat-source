namespace Ahabal.Core.Storage;

/// <summary>
/// A case being watched from the public record, with no standing in it.
/// </summary>
/// <remarks>
/// Deliberately not a flag on <see cref="TrackedCase"/>. Every path that touches a tracked
/// case assumes a card and an identity — the identity resolution at sync time, the grouping
/// by identity in the startup pass, the document sweep, the refusal handling that names which
/// ת״ז the request carried — and none of that applies to a case read from the public site.
/// A flag would have meant threading "unless it is a watched one" through all of it, which is
/// how a watched case ends up quietly asking נט המשפט for something with a certificate.
/// </remarks>
public sealed class WatchedCase
{
    /// <summary>The number with a four-digit year, so 1926 and 2026 cannot collide.</summary>
    public required string StorageKey { get; set; }

    /// <summary>The number as a lawyer writes it: NNNNN-MM-YY.</summary>
    public required string Display { get; set; }

    /// <summary>A name of the watcher's own, shown before anything the site returns.</summary>
    public string? Nickname { get; set; }

    /// <summary>Why this case is being watched. Free text, never sent anywhere.</summary>
    public string? Note { get; set; }

    /// <summary>The case's name as the public results give it. Null until one is read.</summary>
    public string? CaseName { get; set; }

    public string? Court { get; set; }

    public DateTimeOffset AddedAt { get; set; } = DateTimeOffset.Now;

    /// <summary>
    /// When the public site last actually delivered this case.
    /// </summary>
    /// <remarks>
    /// Written only when rows came back. A check that failed leaves this alone and sets
    /// <see cref="LastProblem"/> instead — the same rule the tracked cases follow, and for the
    /// same reason: a freshness stamp is a promise, and dating a case nobody managed to read
    /// puts "checked today" over a case file with nothing in it.
    /// </remarks>
    public DateTimeOffset? LastCheckedAt { get; set; }

    /// <summary>Why the last check brought nothing back. Cleared by a check that worked.</summary>
    public string? LastProblem { get; set; }

    /// <summary>How many decisions the last successful check found.</summary>
    public int DecisionCount { get; set; }

    /// <summary>Whether the timed checks include this case. Never affects an explicit one.</summary>
    public bool Enabled { get; set; } = true;
}

/// <summary>
/// The watch list: cases followed through the public record alone.
/// </summary>
/// <remarks>
/// Parallel to <see cref="CaseStore"/> and separate from it on purpose — see
/// <see cref="WatchedCase"/>. The two lists can hold the same number without conflict, and
/// that is a real state rather than a mistake: a case may be watched publicly first and
/// become one of the practice's own later.
/// </remarks>
public sealed class WatchStore
{
    private readonly Lock _gate = new();
    private List<WatchedCase> _cases;

    public WatchStore() =>
        _cases = ProtectedStore.Read<List<WatchedCase>>(AppPaths.WatchedFile) ?? [];

    public IReadOnlyList<WatchedCase> All
    {
        get { lock (_gate) return [.. _cases]; }
    }

    public WatchedCase? Find(string storageKey)
    {
        lock (_gate) return _cases.FirstOrDefault(c => c.StorageKey == storageKey);
    }

    public WatchedCase Add(string storageKey, string display, string? nickname, string? note)
    {
        lock (_gate)
        {
            var existing = _cases.FirstOrDefault(c => c.StorageKey == storageKey);

            if (existing is not null)
            {
                // Adding a case already watched updates what the watcher wrote and nothing
                // else. Resetting the check history would re-announce every decision in it as
                // new, which is precisely what makes an alert panel worth ignoring.
                if (!string.IsNullOrWhiteSpace(nickname)) existing.Nickname = nickname.Trim();
                if (!string.IsNullOrWhiteSpace(note)) existing.Note = note.Trim();

                Persist();
                return existing;
            }

            var watched = new WatchedCase
            {
                StorageKey = storageKey,
                Display = display,
                Nickname = string.IsNullOrWhiteSpace(nickname) ? null : nickname.Trim(),
                Note = string.IsNullOrWhiteSpace(note) ? null : note.Trim(),
            };

            _cases.Add(watched);
            Persist();
            return watched;
        }
    }

    public bool Remove(string storageKey)
    {
        lock (_gate)
        {
            var removed = _cases.RemoveAll(c => c.StorageKey == storageKey) > 0;
            if (removed) Persist();
            return removed;
        }
    }

    public bool SetEnabled(string storageKey, bool enabled)
    {
        lock (_gate)
        {
            var watched = _cases.FirstOrDefault(c => c.StorageKey == storageKey);
            if (watched is null) return false;

            watched.Enabled = enabled;
            Persist();
            return true;
        }
    }

    /// <summary>
    /// Records a check that brought the case back.
    /// </summary>
    /// <param name="caseName">
    /// Kept only when the site gave one. A read that returned rows without a name must not
    /// erase the name a previous read established — a worse answer does not replace a better
    /// one, which is the same rule the portal snapshot follows.
    /// </param>
    public void MarkChecked(
        string storageKey, DateTimeOffset at, int decisions, string? caseName, string? court)
    {
        lock (_gate)
        {
            var watched = _cases.FirstOrDefault(c => c.StorageKey == storageKey);
            if (watched is null) return;

            watched.LastCheckedAt = at;
            // Cleared here and nowhere else. A problem nobody clears is how a case that
            // started working again goes on reporting that it cannot be read.
            watched.LastProblem = null;
            watched.DecisionCount = decisions;

            if (!string.IsNullOrWhiteSpace(caseName)) watched.CaseName = caseName;
            if (!string.IsNullOrWhiteSpace(court)) watched.Court = court;

            Persist();
        }
    }

    /// <summary>
    /// Records a check that brought nothing back, and why.
    /// </summary>
    /// <remarks>
    /// Deliberately does not touch <see cref="WatchedCase.LastCheckedAt"/>. "Checked at 08:14"
    /// over a case the site would not serve is a claim of currency for work that did not
    /// happen — the failure this whole layer exists to prevent, wearing a success badge.
    /// </remarks>
    public bool MarkFailed(string storageKey, string problem)
    {
        lock (_gate)
        {
            var watched = _cases.FirstOrDefault(c => c.StorageKey == storageKey);
            if (watched is null) return false;

            watched.LastProblem = problem;
            Persist();
            return true;
        }
    }

    private void Persist() => ProtectedStore.Write(AppPaths.WatchedFile, _cases);

    /// <summary>Drops every watched case. Used by the "delete all local data" control.</summary>
    public void Clear()
    {
        lock (_gate)
        {
            _cases = [];
            Persist();
        }
    }
}
