using Ahabal.Core.Models;

namespace Ahabal.Core.Storage;

/// <summary>
/// The tracked-case list.
///
/// This exists because the API has no case-search operation: every one of the nine
/// operations is keyed by a case identifier you already know. So "my cases" cannot be
/// fetched — it can only be a list the user builds.
/// </summary>
public sealed class CaseStore
{
    private readonly Lock _gate = new();
    private List<TrackedCase> _cases;

    public CaseStore() =>
        _cases = ProtectedStore.Read<List<TrackedCase>>(AppPaths.CasesFile) ?? [];

    public IReadOnlyList<TrackedCase> All
    {
        get { lock (_gate) return [.. _cases]; }
    }

    public TrackedCase? Find(string storageKey)
    {
        lock (_gate) return _cases.FirstOrDefault(c => c.StorageKey == storageKey);
    }

    /// <param name="identity">
    /// The נט המשפט identity this case was listed under, when it came from a portal list.
    /// A case is only in one identity's list, and knowing which is what lets it be opened
    /// again later without the lawyer having to remember who they were.
    /// </param>
    public TrackedCase Add(
        CaseKey key, string? nickname = null, string? identity = null, string? identityLabel = null)
    {
        lock (_gate)
        {
            var existing = _cases.FirstOrDefault(c => c.StorageKey == key.StorageKey);
            if (existing is not null)
            {
                if (!string.IsNullOrWhiteSpace(nickname)) existing.Nickname = nickname.Trim();

                // A case already tracked without an identity gains one the first time it is
                // seen in a list. What is never done is overwriting a known identity with a
                // different one: the same number appearing under two identities is a fact
                // worth keeping the first answer to rather than flip-flopping on.
                if (identity is not null && existing.PortalIdentity is null)
                {
                    existing.PortalIdentity = identity;
                    existing.PortalIdentityLabel = identityLabel;
                }

                Persist();
                return existing;
            }

            var tracked = new TrackedCase
            {
                StorageKey = key.StorageKey,
                Display = key.Display,
                Nickname = string.IsNullOrWhiteSpace(nickname) ? null : nickname.Trim(),
                PortalIdentity = identity,
                PortalIdentityLabel = identityLabel,
            };

            switch (key)
            {
                case CaseKey.New n:
                    (tracked.Number, tracked.Month, tracked.Year) = (n.Number, n.Month, n.Year);
                    break;
                case CaseKey.Internal i:
                    tracked.CaseId = i.CaseId;
                    break;
            }

            _cases.Add(tracked);
            Persist();
            return tracked;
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

    /// <summary>
    /// Records which נט המשפט identity a case is opened under.
    /// </summary>
    /// <remarks>
    /// Set by the lawyer rather than discovered. A case belongs to exactly one identity and
    /// they know which — asking the portal would mean switching identity and re-reading the
    /// case list once per identity per case, and every one of those costs a navigation
    /// against a portal that rate-limits.
    /// </remarks>
    public bool SetPortalIdentity(string storageKey, string? identity, string? identityLabel)
    {
        lock (_gate)
        {
            var tracked = _cases.FirstOrDefault(c => c.StorageKey == storageKey);
            if (tracked is null) return false;

            tracked.PortalIdentity = string.IsNullOrWhiteSpace(identity) ? null : identity;
            tracked.PortalIdentityLabel = string.IsNullOrWhiteSpace(identityLabel) ? null : identityLabel;
            Persist();
            return true;
        }
    }

    /// <summary>
    /// Turns automatic updating on or off for one case.
    /// </summary>
    /// <remarks>
    /// Per case rather than only globally, because a practice is not uniform: a case that
    /// is closed, or one held under an identity ממשק בתי תוכנה refuses, costs a full
    /// navigation and a place in the rate limit on every pass and returns nothing new. The
    /// lawyer knows which those are and the software does not.
    ///
    /// It only ever governs the *automatic* passes. Opening a case and asking for it is an
    /// explicit instruction and is always obeyed — a switch that also disabled the button
    /// in front of you would be a trap rather than a setting.
    /// </remarks>
    /// <summary>How many newly added cases are updated automatically by default.</summary>
    public const int DefaultSyncLimit = 20;

    /// <summary>
    /// The newly added cases that fall outside the <paramref name="limit"/> newest of the whole list,
    /// by case number — newest year, then month, then number.
    /// </summary>
    /// <remarks>
    /// A pure choice, kept apart from the store so it can be checked without one. Cases that were
    /// already tracked are never in the answer: what the lawyer set before is theirs.
    /// </remarks>
    public static IReadOnlyList<TrackedCase> BeyondNewest(
        IEnumerable<TrackedCase> all, IReadOnlySet<string> added, int limit = DefaultSyncLimit)
    {
        var list = all.ToList();
        if (added.Count == 0 || list.Count <= limit) return [];

        var newest = list
            .OrderByDescending(c => FullYear(c.Year))
            .ThenByDescending(c => c.Month ?? 0)
            .ThenByDescending(c => c.Number ?? 0)
            .Take(limit)
            .Select(c => c.StorageKey)
            .ToHashSet();

        return [.. list.Where(c => added.Contains(c.StorageKey) && !newest.Contains(c.StorageKey))];
    }

    /// <summary>
    /// Leaves automatic updating on for the newest cases only, when a scan adds more than
    /// <paramref name="limit"/>.
    /// </summary>
    /// <remarks>
    /// Dozens of cases added at once would each be a full walk through נט המשפט on every pass — a
    /// sync measured in hours against a site that rate-limits, for files most of which are closed.
    /// The newest are the ones a lawyer is likeliest to be working on. The rest stay in the list,
    /// with their switch off and one press away from on.
    /// </remarks>
    /// <returns>The cases whose automatic updating was left off.</returns>
    public IReadOnlyList<TrackedCase> KeepSyncToNewest(IReadOnlySet<string> added, int limit = DefaultSyncLimit)
    {
        lock (_gate)
        {
            var off = BeyondNewest(_cases, added, limit).Where(c => c.SyncEnabled).ToList();
            if (off.Count == 0) return [];

            foreach (var tracked in off) tracked.SyncEnabled = false;
            Persist();
            return off;
        }
    }

    /// <summary>A case number's year as written — two digits or four — on one scale.</summary>
    private static int FullYear(int? year) => year switch
    {
        null => 0,
        < 100 => 2000 + year.Value,
        _ => year.Value,
    };

    public bool SetSyncEnabled(string storageKey, bool enabled)
    {
        lock (_gate)
        {
            var tracked = _cases.FirstOrDefault(c => c.StorageKey == storageKey);
            if (tracked is null) return false;

            tracked.SyncEnabled = enabled;
            Persist();
            return true;
        }
    }

    /// <summary>Marks a case as a favourite, or unmarks it.</summary>
    public bool SetFavorite(string storageKey, bool favorite)
    {
        lock (_gate)
        {
            var tracked = _cases.FirstOrDefault(c => c.StorageKey == storageKey);
            if (tracked is null) return false;

            tracked.Favorite = favorite;
            Persist();
            return true;
        }
    }

    /// <summary>
    /// Links a tracked case to the matter it belongs to in the CRM, or clears the link.
    /// </summary>
    /// <remarks>
    /// Set here by the lawyer, because only they know it. Nothing about a court case number
    /// implies a matter id, and guessing one would join a court file to the wrong client —
    /// a mistake that then looks like data in every system that reads the link.
    /// </remarks>
    public bool SetCrmCaseId(string storageKey, int? crmCaseId)
    {
        lock (_gate)
        {
            var tracked = _cases.FirstOrDefault(c => c.StorageKey == storageKey);
            if (tracked is null) return false;

            tracked.CrmCaseId = crmCaseId is > 0 ? crmCaseId : null;
            Persist();
            return true;
        }
    }

    /// <summary>
    /// Records that an attempt finished having collected nothing, and why.
    /// </summary>
    /// <remarks>
    /// Deliberately does not touch <see cref="TrackedCase.LastSyncedAt"/>. A case both
    /// sources refused is not a case that was updated, and dating it would put a freshness
    /// stamp over an empty case file.
    /// </remarks>
    public bool MarkSyncFailed(string storageKey, string problem)
    {
        lock (_gate)
        {
            var tracked = _cases.FirstOrDefault(c => c.StorageKey == storageKey);
            if (tracked is null) return false;

            tracked.LastSyncProblem = problem;
            Persist();
            return true;
        }
    }

    public void MarkSynced(string storageKey, long? caseId = null)
    {
        lock (_gate)
        {
            var tracked = _cases.FirstOrDefault(c => c.StorageKey == storageKey);
            if (tracked is null) return;

            tracked.LastSyncedAt = DateTimeOffset.Now;
            // Cleared here and nowhere else. A problem nobody clears is how a case that
            // started working again goes on reporting that it cannot be updated.
            tracked.LastSyncProblem = null;
            // The internal CaseID only becomes known once a response has carried it back.
            if (caseId is not null) tracked.CaseId = caseId;
            Persist();
        }
    }

    /// <summary>Rebuilds the API-facing key from what was stored.</summary>
    public static CaseKey? ToCaseKey(TrackedCase tracked)
    {
        if (tracked is { Number: not null, Month: not null, Year: not null })
            return new CaseKey.New(tracked.Number.Value, tracked.Month.Value, tracked.Year.Value);

        return tracked.CaseId is not null ? new CaseKey.Internal(tracked.CaseId.Value) : null;
    }

    private void Persist() => ProtectedStore.Write(AppPaths.CasesFile, _cases);

    /// <summary>Drops every tracked case. Used by the "delete all local data" control.</summary>
    public void Clear()
    {
        lock (_gate)
        {
            _cases = [];
            Persist();
        }
    }
}
