using Ahabal.Core.Models;

namespace Ahabal.Core.Portal;

/// <summary>What one identity's case list had to say about a number.</summary>
/// <param name="Found">
/// Whether this identity's list contains the case. False and <paramref name="Problem"/> null
/// means the list was read and the case is genuinely not in it — which is the ordinary
/// answer, since a case lives in exactly one identity's list.
/// </param>
/// <param name="Problem">
/// Why this identity could not be asked. Kept separate from <paramref name="Found"/> because
/// "asked, not there" and "could not ask" are different facts, and only the second one means
/// the answer might change on a retry. Collapsing them is how "the case does not exist" gets
/// said about a screen that failed to load.
/// </param>
public sealed record IdentityProbe(string Value, string Label, bool Found, string? Problem);

/// <summary>
/// Where a case number lives: which of the card's identities can see it, if any.
/// </summary>
/// <param name="Display">The number as a lawyer writes it, once normalised.</param>
/// <param name="AlreadyTracked">The case is in the tracked list already.</param>
/// <param name="Searched">A live search actually ran, rather than only the disk being read.</param>
/// <param name="Identity">
/// The one identity that can see it — set only when exactly one can.
///
/// Deliberately null when two identities both list it. Choosing between them is not a tie to
/// break: the portal warns that picking a standing "עשויה להשפיע/לשנות את זהותך באתר", and a
/// wrong guess does not fail, it succeeds as somebody else and files everything collected
/// afterwards under the wrong standing. The same rule as
/// <see cref="PortalCaseCollector.AnswerStandingAsync"/>.
/// </param>
public sealed record CaseProbeResult(
    string Display,
    string StorageKey,
    bool AlreadyTracked,
    bool Searched,
    IReadOnlyList<IdentityProbe> PerIdentity,
    string? Identity,
    string? IdentityLabel)
{
    /// <summary>The identities whose list contains this case.</summary>
    public IReadOnlyList<IdentityProbe> Matches => [.. PerIdentity.Where(p => p.Found)];

    /// <summary>Whether any identity could not be asked at all.</summary>
    public bool AnyUnasked => PerIdentity.Any(p => p.Problem is not null);
}

/// <summary>
/// Answers "which of my identities can see this case?" from what is already on disk.
/// </summary>
/// <remarks>
/// A case is listed under exactly one נט המשפט identity and is simply absent from the others,
/// so a case tracked under the wrong one reports itself missing rather than failing — the
/// hardest shape of wrong to notice. Until now the answer was typed in: the add form asked
/// for an identity up front, which means asking the lawyer to know something the machine
/// already has written down.
///
/// It already has it because <see cref="PortalStore.MergeCases"/> stores every collected list
/// scoped to the identity it was collected under, precisely so that several can coexist. So
/// the common case — a number from a list this machine has already read — is answered from
/// the disk, in no time, with no navigation and no PIN.
///
/// What is *not* done here is the expensive half. Discovering an identity by switching to
/// each one and re-reading its list costs a navigation apiece against a portal that
/// rate-limits, and doing that per case during a sync is what <c>docs/STATUS.md</c> §3 ruled
/// out. Doing it once, for one case, because a person pressed a button asking for it, is a
/// different thing entirely — and it lives at the call site, not here.
/// </remarks>
public static class CaseProbe
{
    /// <summary>
    /// Looks the number up in the case lists already stored, identity by identity.
    /// </summary>
    /// <param name="known">
    /// The identities to report on. The stored lists are the source of the answer, but the
    /// report has to name every identity the card carries — including one whose list has
    /// never been read, which is a "not asked" rather than a "not there".
    /// </param>
    public static CaseProbeResult FromDisk(
        CaseKey.New key,
        PortalSnapshot snapshot,
        IReadOnlyList<PortalIdentity> known,
        bool alreadyTracked)
    {
        var core = PortalCaseCollector.CoreNumber(key.Display);

        // Which identities have a list on disk at all. A list that has never been collected
        // cannot say the case is absent from it.
        var collected = snapshot.Cases
            .Select(c => c.Identity)
            .OfType<string>()
            .ToHashSet(StringComparer.Ordinal);

        var holders = snapshot.Cases
            .Where(c => PortalCaseCollector.CoreNumber(c.CaseNumber) == core)
            .Select(c => c.Identity)
            .OfType<string>()
            .ToHashSet(StringComparer.Ordinal);

        // Every identity the card carries, plus any that appear only in the stored lists —
        // a list collected before the identity picker was ever read still names its owner,
        // and dropping it would hide the one answer that is already known.
        var identities = known.ToList();

        foreach (var value in collected.Concat(holders).Distinct(StringComparer.Ordinal))
        {
            if (identities.All(i => i.Value != value))
                identities.Add(new PortalIdentity(value, value, false));
        }

        var report = identities
            .Select(i => new IdentityProbe(
                i.Value,
                i.Label,
                holders.Contains(i.Value),
                collected.Contains(i.Value) ? null : "רשימת התיקים של זהות זו טרם נאספה."))
            .ToList();

        return Resolve(key, alreadyTracked, searched: false, report);
    }

    /// <summary>
    /// Builds the result, applying the one rule that matters: never choose between two.
    /// </summary>
    public static CaseProbeResult Resolve(
        CaseKey.New key,
        bool alreadyTracked,
        bool searched,
        IReadOnlyList<IdentityProbe> report)
    {
        var matches = report.Where(p => p.Found).ToList();

        // Exactly one, or none. Two identities listing the same number is a real state —
        // a lawyer who also represents an association can appear in a case twice — and the
        // right response to it is to say so and stop, not to take the first.
        var one = matches.Count == 1 ? matches[0] : null;

        return new CaseProbeResult(
            key.Display,
            key.StorageKey,
            alreadyTracked,
            searched,
            report,
            one?.Value,
            one?.Label);
    }
}
