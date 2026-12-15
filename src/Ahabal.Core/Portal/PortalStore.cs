using Ahabal.Core.Storage;

namespace Ahabal.Core.Portal;

/// <summary>What happened to a collection when it was offered to the store.</summary>
public enum PortalSaveOutcome
{
    /// <summary>New data was written.</summary>
    Saved,

    /// <summary>The portal genuinely reported no records. Written as an empty list.</summary>
    SavedEmpty,

    /// <summary>The collection failed. Nothing was written; what was there stays.</summary>
    NotCollected,

    /// <summary>
    /// Rows came back but none of them could be understood — the page's shape changed.
    /// Nothing was written and nothing was deleted.
    /// </summary>
    ShapeChanged,
}

/// <summary>Everything the portal has given us, and when.</summary>
public sealed class PortalSnapshot
{
    public List<PortalCase> Cases { get; set; } = [];
    public List<PortalHearing> Hearings { get; set; } = [];

    public DateTimeOffset? CasesCollectedAt { get; set; }
    public DateTimeOffset? HearingsCollectedAt { get; set; }

    /// <summary>
    /// Set when the last attempt could not be understood, so the UI can say the data on
    /// screen is from the previous collection rather than presenting it as current.
    /// </summary>
    public string? Notice { get; set; }

    /// <summary>
    /// Per-case detail — hearings, pleas and motions — keyed by the bare case number.
    ///
    /// Keyed by number rather than by the portal's own text because the portal prints the
    /// case type into the same field ("80001-05-26 עת״מ") while the application keys cases
    /// by number alone; storing it as printed would mean nothing ever looked it up again.
    /// </summary>
    public Dictionary<string, PortalCaseDetail> CaseDetails { get; set; } = [];

    /// <summary>
    /// The identities this card can act as, as נט המשפט last listed them.
    ///
    /// Kept so a screen that needs to name them — a case's identity, the picker on a form —
    /// can do it from disk. Reading them live costs a navigation and can cost a PIN, which
    /// is not a price to pay every time a list is drawn.
    /// </summary>
    public List<PortalIdentity> Identities { get; set; } = [];

    public DateTimeOffset? IdentitiesCollectedAt { get; set; }

    public bool HasData => CasesCollectedAt is not null || HearingsCollectedAt is not null;
}

/// <summary>
/// Holds what the portal gave us, and refuses to lose it.
///
/// The governing rule is that a bad read must never destroy a good one. נט המשפט changes
/// its pages without notice, and this whole route reads a page rather than an API — so the
/// question is not whether extraction will break but what happens when it does. If a
/// collection fails, or returns rows that no longer parse, the previous data stays exactly
/// where it is and the snapshot carries a notice saying what is being shown.
///
/// The alternative — writing whatever came back — turns one upstream layout change into a
/// lawyer opening the app to an empty hearings list.
/// </summary>
public static class PortalStore
{
    private static string File => Path.Combine(AppPaths.Root, "portal.json");

    public static PortalSnapshot Load() =>
        ProtectedStore.Read<PortalSnapshot>(File) ?? new PortalSnapshot();

    public static void Save(PortalSnapshot snapshot) => ProtectedStore.Write(File, snapshot);

    /// <summary>When the store was last written — a stat, for caches that must not decrypt it to ask.</summary>
    public static DateTime WrittenAt() => System.IO.File.GetLastWriteTimeUtc(File);

    /// <summary>
    /// Adds the cases of a narrowed collection to an identity's list, and removes nothing.
    /// </summary>
    /// <remarks>
    /// For a list searched over part of the opening dates — the case search reads only the
    /// months around one case's number. Such a list is complete about those months and
    /// silent about every other, so handing it to <see cref="MergeCases"/> would replace a
    /// list of hundreds with the handful it found, and an empty month would clear the
    /// identity altogether. A case already held is refreshed in place.
    /// </remarks>
    /// <returns>How many cases were not on the list before.</returns>
    public static int AddCases(PortalSnapshot snapshot, PortalResult result, string? identity)
    {
        if (!result.Success) return 0;

        var found = result.Rows
            .Select(r => PortalMapper.ToCase(r, result.CollectedAt))
            .OfType<PortalCase>()
            .Select(c => c with { Identity = identity })
            .ToList();

        var added = 0;
        var cases = snapshot.Cases.ToList();

        foreach (var c in found)
        {
            var core = PortalCaseCollector.CoreNumber(c.CaseNumber);
            var at = cases.FindIndex(x =>
                x.Identity == identity && PortalCaseCollector.CoreNumber(x.CaseNumber) == core);

            if (at >= 0)
            {
                cases[at] = c;
            }
            else
            {
                cases.Add(c);
                added++;
            }
        }

        snapshot.Cases = cases;
        return added;
    }

    /// <summary>
    /// Folds a case collection into the snapshot, keeping what is there if it cannot.
    /// </summary>
    /// <param name="identity">
    /// The נט המשפט identity this collection was made under, or null when none was pinned.
    ///
    /// It scopes the replacement. Each identity sees a different set of cases, so a
    /// collection made as one of them is authoritative about that one and says nothing
    /// about the others — and replacing the whole list would erase them. A lawyer who
    /// switched identity and synced would have watched their other cases disappear.
    /// </param>
    public static PortalSaveOutcome MergeCases(
        PortalSnapshot snapshot, PortalResult result, string? identity = null)
    {
        if (!result.Success)
        {
            snapshot.Notice = $"רשימת התיקים לא נאספה: {result.Problem}";
            return PortalSaveOutcome.NotCollected;
        }

        // Everything this collection is not about. Kept exactly as it was.
        var others = snapshot.Cases.Where(c => c.Identity != identity).ToList();

        if (result.GenuinelyEmpty)
        {
            snapshot.Cases = others;
            snapshot.CasesCollectedAt = result.CollectedAt;
            snapshot.Notice = null;
            return PortalSaveOutcome.SavedEmpty;
        }

        var cases = result.Rows
            .Select(r => PortalMapper.ToCase(r, result.CollectedAt))
            .OfType<PortalCase>()
            .Select(c => c with { Identity = identity })
            .ToList();

        // Rows arrived but not one of them yielded a case number. The grid is there and
        // the columns have moved — which is a shape change, not an empty list.
        if (cases.Count == 0)
        {
            snapshot.Notice = ShapeChangedNotice;
            return PortalSaveOutcome.ShapeChanged;
        }

        snapshot.Cases = [.. others, .. cases];
        snapshot.CasesCollectedAt = result.CollectedAt;
        snapshot.Notice = null;
        return PortalSaveOutcome.Saved;
    }

    /// <summary>
    /// Folds a hearings collection into the snapshot, keeping what is there if it cannot.
    /// </summary>
    /// <param name="identity">Scopes the replacement, exactly as in <see cref="MergeCases"/>.</param>
    public static PortalSaveOutcome MergeHearings(
        PortalSnapshot snapshot, PortalResult result, string? identity = null)
    {
        if (!result.Success)
        {
            snapshot.Notice = $"רשימת הדיונים לא נאספה: {result.Problem}";
            return PortalSaveOutcome.NotCollected;
        }

        var others = snapshot.Hearings.Where(h => h.Identity != identity).ToList();

        if (result.GenuinelyEmpty)
        {
            snapshot.Hearings = [.. others.OrderBy(h => h.StartsAt ?? DateTimeOffset.MaxValue)];
            snapshot.HearingsCollectedAt = result.CollectedAt;
            snapshot.Notice = null;
            return PortalSaveOutcome.SavedEmpty;
        }

        var hearings = result.Rows
            .Select(r => PortalMapper.ToHearing(r, result.CollectedAt))
            .OfType<PortalHearing>()
            .Select(h => h with { Identity = identity })
            .ToList();

        if (hearings.Count == 0)
        {
            snapshot.Notice = ShapeChangedNotice;
            return PortalSaveOutcome.ShapeChanged;
        }

        snapshot.Hearings =
            [.. others.Concat(hearings).OrderBy(h => h.StartsAt ?? DateTimeOffset.MaxValue)];
        snapshot.HearingsCollectedAt = result.CollectedAt;
        snapshot.Notice = null;
        return PortalSaveOutcome.Saved;
    }

    /// <summary>
    /// Every hearing the portal has given us: the account-wide list, and each case's own.
    /// </summary>
    /// <remarks>
    /// The calendar screen says "כל הדיונים בכל התיקים שלכם", and until this existed that
    /// was not true. Two collections hold hearings and only one of them was read:
    ///
    /// <list type="bullet">
    /// <item><b>הדיונים שלי</b>, account-wide, in <see cref="PortalSnapshot.Hearings"/>. It
    /// is collected under the *pinned* identity, so a case belonging to another one is
    /// simply not in it — and it is only re-collected when it goes stale, while a case's own
    /// detail is collected every time that case is synced.</item>
    /// <item><b>The case's own sittings</b>, in <see cref="PortalCaseDetail.Sittings"/>,
    /// collected as whichever identity can see that case.</item>
    /// </list>
    ///
    /// So a hearing could sit in the case file, drawn on the case's own tab, and be missing
    /// from the calendar that claims to hold all of them. That is the failure this whole
    /// application is built around — a screen that answers "when am I next in court" with
    /// less than it knows, and looks complete doing it.
    ///
    /// The account-wide row wins where both hold the same hearing: it is the calendar's
    /// native source and carries the postbacks that open the case. A case's sitting is added
    /// only where nothing already covers that case at that moment, so this can add hearings
    /// and never remove or alter one.
    /// </remarks>
    public static List<PortalHearing> AllHearings(PortalSnapshot snapshot)
    {
        var already = snapshot.Hearings.Select(Moment).ToHashSet(StringComparer.Ordinal);

        // Case name, court and identity are on the case row rather than on its sittings —
        // the case's own screen has no need to repeat what its banner says, and the calendar
        // has nothing else to name the hearing by.
        var cases = snapshot.Cases
            .GroupBy(c => PortalCaseCollector.CoreNumber(c.CaseNumber), StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);

        var fromCases = new List<PortalHearing>();

        foreach (var (key, detail) in snapshot.CaseDetails)
        {
            var core = PortalCaseCollector.CoreNumber(key);
            var listed = cases.GetValueOrDefault(core);

            foreach (var sitting in detail.Sittings)
            {
                var hearing = new PortalHearing
                {
                    CaseNumber = listed?.CaseNumber ?? detail.CaseNumber,
                    CaseName = listed?.CaseName,
                    Court = listed?.Court,
                    SittingType = sitting.SittingType,
                    Judge = sitting.Judges,
                    Status = sitting.Status,
                    StartsAt = sitting.StartsAt,
                    RawDate = sitting.Date,
                    RawTime = sitting.StartTime,
                    OpenCase = listed?.Open,
                    CollectedAt = sitting.CollectedAt,
                    Identity = listed?.Identity,
                };

                // Added once. A case synced twice holds its sittings once, but the two
                // collections can each describe the same hearing, and a lawyer reading a
                // calendar must not have to work out that two rows are one appointment.
                if (already.Add(Moment(hearing))) fromCases.Add(hearing);
            }
        }

        return
        [
            .. snapshot.Hearings.Concat(fromCases)
                .OrderBy(h => h.StartsAt ?? DateTimeOffset.MaxValue),
        ];
    }

    /// <summary>
    /// Which case, at which moment — enough to tell one hearing from another.
    /// </summary>
    /// <remarks>
    /// The parsed instant when there is one, because the two screens print dates in
    /// different formats and only the parse makes them comparable. When there is not, the
    /// portal's own text: an undated hearing is listed rather than placed, and showing it
    /// twice is a smaller error than folding two different ones into one.
    /// </remarks>
    private static string Moment(PortalHearing hearing) =>
        PortalCaseCollector.CoreNumber(hearing.CaseNumber) + "|" +
        (hearing.StartsAt?.ToString("o")
         ?? $"{hearing.RawDate.Trim()} {hearing.RawTime?.Trim()}");

    /// <summary>
    /// Folds one case's detail into the snapshot, keeping what is there if it cannot.
    /// </summary>
    /// <remarks>
    /// A case that could not be opened leaves its previous detail alone. This is the same
    /// rule as everywhere else here and it matters most on this screen: the pleas tab of a
    /// case file going empty because a page did not load is indistinguishable, to the
    /// person reading it, from a case with no pleas.
    /// </remarks>
    public static PortalSaveOutcome MergeCaseDetail(PortalSnapshot snapshot, PortalCaseDetail detail)
    {
        var key = PortalCaseCollector.CoreNumber(detail.CaseNumber);

        if (detail.Problem is not null)
        {
            snapshot.Notice = $"פרטי התיק {detail.CaseNumber} לא נאספו: {detail.Problem}";

            // Kept against the case itself, not only in the shared notice. The next case
            // synced overwrites that notice, and this one's tabs would then be empty with
            // nothing anywhere to say why.
            //
            // Whatever was collected before is preserved: a failed attempt records why it
            // failed without taking the previous answer down with it.
            if (snapshot.CaseDetails.TryGetValue(key, out var previous))
            {
                previous.Problem = detail.Problem;
            }
            else
            {
                snapshot.CaseDetails[key] = detail;
            }

            return PortalSaveOutcome.NotCollected;
        }

        snapshot.CaseDetails[key] = detail;
        snapshot.Notice = null;
        return PortalSaveOutcome.Saved;
    }

    private const string ShapeChangedNotice =
        "מבנה הדף בנט המשפט השתנה. המידע שמוצג הוא מהסנכרון האחרון שהצליח.";
}
