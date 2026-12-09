using System.Security.Cryptography;
using System.Text;

using Ahabal.Core.Portal;
using Ahabal.Core.Storage;

namespace Ahabal.Core.Public;

/// <summary>One published decision, as the public site drew its row.</summary>
/// <param name="Id">
/// A stable identity for the row, derived from its own contents. The public results carry no
/// identifier of any kind — see <see cref="PublicStore.IdentifyAll"/> for why that is worked
/// around rather than solved.
/// </param>
public sealed record PublicDecision(
    string Id,
    Dictionary<string, string> Fields,
    Dictionary<string, string> Labels,
    DateTimeOffset FirstSeenAt)
{
    /// <summary>
    /// How to open this decision on the site — the row's own document postback.
    /// </summary>
    /// <remarks>
    /// Kept because it is the only handle there is. The published results carry no document
    /// number and no stable row key; the postback argument is what the site uses to mean
    /// "this decision", and without it a decision listed here can be read about but never
    /// opened.
    /// </remarks>
    public PortalPostback? Open { get; init; }

    /// <summary>The file, once it has been fetched to this machine.</summary>
    public PublicDecisionFile? File { get; init; }

    /// <summary>
    /// Why the last attempt to fetch it failed.
    /// </summary>
    /// <remarks>
    /// Kept beside the decision rather than raised, so the button can be offered again with
    /// the reason the last press did not work. A button repeated in silence invites the same
    /// wait and the same result.
    /// </remarks>
    public string? Problem { get; init; }

    /// <summary>
    /// How many times a watch pass has tried again, by itself, since the last fetch the lawyer asked for.
    /// </summary>
    /// <remarks>
    /// The public site answers "מסמך אינו זמין כעת." on and off — the same decision was delivered
    /// at 12:25 on 13.9.2026 and refused at 21:18 — so a refusal is worth another try later, and
    /// a lawyer should not have to be the one who remembers. Counted so it stops: a document the
    /// site never delivers must not become a request made every half hour for ever.
    /// </remarks>
    public int AutoRetries { get; init; }
}

/// <summary>A published decision that has been fetched here.</summary>
/// <param name="HasTextLayer">
/// Always false, and said rather than inferred from the source's name. The public viewer
/// returns rendered page pictures, so nothing in these files can be searched, copied or read
/// aloud — and a reader who assumes otherwise gets silence.
/// </param>
public sealed record PublicDecisionFile(
    string FileName,
    int Pages,
    long SizeBytes,
    DateTimeOffset DownloadedAt,
    string? Sha256,
    bool HasTextLayer = false);

/// <summary>What this machine holds about one watched case.</summary>
public sealed class PublicCaseRecord
{
    public required string CaseNumber { get; set; }
    public string? CaseName { get; set; }
    public string? Court { get; set; }
    public List<string> Headers { get; set; } = [];
    public List<PublicDecision> Decisions { get; set; } = [];
    public DateTimeOffset? CollectedAt { get; set; }

    /// <summary>
    /// Whether this machine has ever read this case successfully.
    /// </summary>
    /// <remarks>
    /// Not derivable from an empty decision list. A case with no published decisions and a
    /// case nobody has managed to look at are the same empty list and completely different
    /// facts, and only one of them means "nothing has happened".
    /// </remarks>
    public bool EverCollected { get; set; }

    public string? Problem { get; set; }
}

/// <summary>What one check added.</summary>
public sealed record PublicArrivals(
    string CaseNumber,
    string? CaseName,
    IReadOnlyList<PublicDecision> Added,
    bool Baseline);

/// <summary>
/// What the public site has said about each watched case, kept on disk.
/// </summary>
/// <remarks>
/// One file per case under the data root, encrypted like everything else here. The watch list
/// is a list of cases somebody is interested in, and that is not a neutral fact about them.
///
/// Its real job is telling "new" from "already seen", and that is harder here than anywhere
/// else in this application because the public results carry **no identifier at all** — not a
/// document number, not a row key, nothing. See <see cref="IdentifyAll"/>.
/// </remarks>
public static class PublicStore
{
    private static readonly Lock Gate = new();

    /// <summary>How many times a watch pass tries a failed document again before leaving it to the button.</summary>
    /// <remarks>
    /// Six passes at the half-hour interval is about three hours of trying — long enough to
    /// outlast the afternoon of refusals seen on 12.9.2026, short enough that a document the
    /// site will not deliver stops being asked for the same evening.
    /// </remarks>
    public const int MaxAutoRetries = 6;

    /// <summary>
    /// Whether a watch pass should try this decision's document again by itself.
    /// </summary>
    /// <remarks>
    /// Only a document somebody asked for: a problem is recorded only by a fetch, and a fetch
    /// only starts from the button. A decision nobody pressed is never fetched unasked — that
    /// would turn a watch on a case into a download of everything published in it.
    /// </remarks>
    public static bool AwaitsRetry(PublicDecision decision) =>
        decision.File is null
        && decision.Open is not null
        && decision.Problem is not null
        && decision.AutoRetries < MaxAutoRetries;

    /// <summary>The one document a pass tries again in this case, if any: the one tried least.</summary>
    /// <remarks>
    /// One per case per pass. Each try re-runs the case search and opens the viewer, and this runs
    /// with nobody waiting against a site whose rate limit has never been measured.
    /// </remarks>
    public static PublicDecision? NextRetry(PublicCaseRecord held) =>
        held.Decisions.Where(AwaitsRetry).OrderBy(d => d.AutoRetries).FirstOrDefault();

    public static string FileFor(string storageKey) =>
        Path.Combine(AppPaths.PublicDirectory, Sanitise(storageKey) + ".dat");

    public static PublicCaseRecord Load(string storageKey, string caseNumber)
    {
        lock (Gate)
        {
            return ProtectedStore.Read<PublicCaseRecord>(FileFor(storageKey))
                   ?? new PublicCaseRecord { CaseNumber = caseNumber };
        }
    }

    public static void Forget(string storageKey)
    {
        lock (Gate)
        {
            var path = FileFor(storageKey);
            if (File.Exists(path)) File.Delete(path);
        }
    }

    /// <summary>
    /// Folds one check into what is held, and reports what it added.
    /// </summary>
    /// <remarks>
    /// Three rules, and each of them is a way this could otherwise lie:
    ///
    /// **The first successful read announces nothing.** Everything in a case is new to a
    /// machine that has just met it, and a notification listing twenty "new" decisions is how
    /// somebody learns to ignore the notifications.
    ///
    /// **A read that failed changes nothing.** Not the decisions, not the baseline, not the
    /// collection date. A failed read is not an empty case.
    ///
    /// **A successful read that came back empty does not erase what is held**, and does not
    /// re-baseline. The site may have had a bad minute; the previous answer is still the best
    /// this machine has, and dropping it would turn a glitch into "the case has nothing in it".
    /// </remarks>
    public static PublicArrivals Record(
        string storageKey, PublicCaseResult result, DateTimeOffset at)
    {
        lock (Gate)
        {
            var held = ProtectedStore.Read<PublicCaseRecord>(FileFor(storageKey))
                       ?? new PublicCaseRecord { CaseNumber = result.CaseNumber };

            // Nothing came back. Recorded as a problem against what is already held, and
            // nothing else is touched.
            if (result.Decisions is null || (result.Problem is not null && result.Decisions.Rows.Count == 0))
            {
                held.Problem = result.Problem;
                ProtectedStore.Write(FileFor(storageKey), held);
                return new PublicArrivals(result.CaseNumber, held.CaseName, [], Baseline: false);
            }

            var seen = held.Decisions.Select(d => d.Id).ToHashSet(StringComparer.Ordinal);
            var baseline = !held.EverCollected;

            var incoming = IdentifyAll(result.Decisions.Rows)
                .Select(pair => new PublicDecision(
                    pair.Id,
                    new Dictionary<string, string>(pair.Row.Fields),
                    new Dictionary<string, string>(pair.Row.Labels),
                    at)
                {
                    // The row's document button, which is the only handle the published
                    // results give for "this decision".
                    Open = pair.Row.Actions.Values
                        .FirstOrDefault(a => a.Target.EndsWith(
                            "btnDocument", StringComparison.Ordinal)),
                })
                .ToList();

            // An empty successful read keeps what is held rather than replacing it with
            // nothing. See the third rule above.
            if (incoming.Count == 0 && held.Decisions.Count > 0)
            {
                held.CollectedAt = at;
                held.Problem = result.Problem;
                ProtectedStore.Write(FileFor(storageKey), held);
                return new PublicArrivals(result.CaseNumber, held.CaseName, [], Baseline: false);
            }

            // What this machine already knew survives the re-read: when it first saw the
            // decision, and the file it has already fetched. Dropping either would re-date
            // every decision on every check and throw away documents that are on the disk.
            var known = held.Decisions.ToDictionary(d => d.Id, d => d, StringComparer.Ordinal);

            held.Decisions =
            [
                .. incoming.Select(d => known.TryGetValue(d.Id, out var was)
                    ? d with
                    {
                        FirstSeenAt = was.FirstSeenAt,
                        File = was.File,
                        Problem = was.Problem,
                        AutoRetries = was.AutoRetries,
                    }
                    : d),
            ];

            held.Headers = [.. result.Decisions.Headers];
            held.CollectedAt = at;
            held.EverCollected = true;
            held.Problem = result.Problem;

            if (!string.IsNullOrWhiteSpace(result.CaseName)) held.CaseName = result.CaseName;
            if (!string.IsNullOrWhiteSpace(result.Court)) held.Court = result.Court;

            ProtectedStore.Write(FileFor(storageKey), held);

            var added = baseline
                ? []
                : incoming.Where(d => !seen.Contains(d.Id)).ToList();

            return new PublicArrivals(result.CaseNumber, held.CaseName, added, baseline);
        }
    }

    /// <summary>
    /// Records a document that has been fetched, or why it could not be.
    /// </summary>
    /// <remarks>
    /// Against the decision it belongs to, so the row that offers the button is the row that
    /// says what happened to it. A failure is kept rather than raised: the button is offered
    /// again, and offering it in silence invites the same wait and the same result.
    ///
    /// <paramref name="automatic"/> says whether a watch pass made the attempt. A failure it made
    /// counts towards <see cref="MaxAutoRetries"/>; a failure the lawyer made starts the count
    /// again, because pressing the button is asking for the document afresh. A success clears
    /// both the problem and the count.
    /// </remarks>
    public static void RecordDocument(
        string storageKey, string decisionId, PublicDecisionFile? file, string? problem,
        bool automatic = false)
    {
        lock (Gate)
        {
            var held = ProtectedStore.Read<PublicCaseRecord>(FileFor(storageKey));
            if (held is null) return;

            var at = held.Decisions.FindIndex(d => d.Id == decisionId);
            if (at < 0) return;

            held.Decisions[at] = held.Decisions[at] with
            {
                // A failed attempt never clears a file already on the disk. The document is
                // still there and still openable; what failed was fetching it again.
                File = file ?? held.Decisions[at].File,
                Problem = problem,
                AutoRetries = file is null && automatic ? held.Decisions[at].AutoRetries + 1 : 0,
            };

            ProtectedStore.Write(FileFor(storageKey), held);
        }
    }

    /// <summary>Where a watched case's fetched documents live.</summary>
    /// <remarks>
    /// Under the watch folder and not in <c>archive\</c>, which holds the practice's own case
    /// files. The two are different things — one is read with the card under an identity, the
    /// other is what anyone can see — and a watched case appearing in the archive would blur
    /// exactly the distinction this whole feature rests on.
    ///
    /// The PDFs themselves are readable, like the archive's and for the same reason: the point
    /// of keeping a document is to open it, in a reader, offline, without this application.
    /// </remarks>
    public static string DocumentsDirectoryFor(string storageKey) =>
        Path.Combine(AppPaths.PublicDirectory, "מסמכים", Sanitise(storageKey));

    /// <summary>
    /// Gives every row of one read a stable identity, derived from the row itself.
    /// </summary>
    /// <remarks>
    /// The public decision results carry no identifier. Not a document number, not a row key,
    /// not even a reliably-populated date — the date column renders lazily and came back empty
    /// in the live read that mapped this screen. So identity has to be built out of the
    /// content, and the way that is done decides what "a new decision" means.
    ///
    /// It is the hash of every field of the row, joined in column order. Two decisions that
    /// differ in nothing at all are therefore the same decision to this code — and that is the
    /// deliberate direction to be wrong in. A case really can hold several rows that are
    /// identical in every visible column, so the count is kept as well: the occurrence index
    /// goes into the identity, which means five identical rows are five identities and stay
    /// five as long as five are returned.
    ///
    /// What this cannot do is notice a decision that was *edited* in place. Nothing available
    /// here could, and pretending otherwise by hashing fewer fields would only mean announcing
    /// unchanged rows as new every time the site reworded a column.
    /// </remarks>
    internal static List<(string Id, PortalRow Row)> IdentifyAll(IEnumerable<PortalRow> rows)
    {
        var counts = new Dictionary<string, int>(StringComparer.Ordinal);
        var identified = new List<(string, PortalRow)>();

        foreach (var row in rows)
        {
            var content = string.Join(
                '\u001f',
                row.Fields.OrderBy(f => f.Key, StringComparer.Ordinal)
                    .Select(f => $"{f.Key}={f.Value.Trim()}"));

            var hash = Convert.ToHexStringLower(
                SHA256.HashData(Encoding.UTF8.GetBytes(content)))[..16];

            counts[hash] = counts.GetValueOrDefault(hash) + 1;
            identified.Add(($"{hash}#{counts[hash]}", row));
        }

        return identified;
    }

    /// <summary>A file name that cannot escape the folder it belongs in.</summary>
    private static string Sanitise(string key)
    {
        var safe = new StringBuilder(key.Length);

        foreach (var c in key)
        {
            safe.Append(char.IsAsciiLetterOrDigit(c) || c is '-' or '_' ? c : '_');
        }

        return safe.Length == 0 ? "case" : safe.ToString();
    }
}
