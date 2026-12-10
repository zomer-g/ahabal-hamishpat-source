namespace Ahabal.Core.Portal;

/// <summary>
/// Which of a case's decisions are already shown under the motion they decided.
/// </summary>
/// <remarks>
/// Recorded 21.10 in 56001-12-22: 53 decisions on "החלטות בתיק", 22 of them also entries of
/// the motions screen — the same document, and the decision's DecisionID is the motion
/// entry's EntityID. Shown twice, a case reads as having been decided twice; fetched twice,
/// the same pages are downloaded under two names. The other 31, and the judgment, appear
/// nowhere else.
/// </remarks>
public static class PortalDecisions
{
    /// <summary>
    /// The document keys of the decision rows that are also motion entries, to be skipped.
    /// </summary>
    /// <remarks>
    /// Matched by id, never by title and date: "החלטה שניתנה ע"י רשמת פלונית" is the title of
    /// most decisions in a case, and two on one day is ordinary. A row whose store was not read
    /// has no id and is kept — shown twice is a nuisance; dropped would be a decision missing.
    /// </remarks>
    public static HashSet<string> AlsoUnderMotions(PortalTable? decisions, PortalTable? motions)
    {
        var skip = new HashSet<string>(StringComparer.Ordinal);
        if (decisions is null || motions is null) return skip;

        // A motion entry's own document button carries its EntityID.
        var motionIds = motions.Rows
            .Select(r => r.StoreId ?? r.Actions.Values
                .FirstOrDefault(a => a.Target == PortalAttachments.DocumentButton)?.Argument)
            .Where(id => !string.IsNullOrEmpty(id))
            .ToHashSet(StringComparer.Ordinal);

        foreach (var row in decisions.Rows)
        {
            if (row.StoreId is not { } id || !motionIds.Contains(id)) continue;

            var key = row.Actions.Values
                .FirstOrDefault(a => a.Target == PortalAttachments.DocumentButton)?.Argument;

            if (!string.IsNullOrEmpty(key)) skip.Add(key);
        }

        return skip;
    }
}
