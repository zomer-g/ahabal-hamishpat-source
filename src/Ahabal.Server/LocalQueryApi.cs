using Ahabal.Core.Portal;
using Ahabal.Core.Public;
using Ahabal.Core.Storage;

using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace Ahabal.Server;

/// <summary>
/// A value, and when it was last true.
/// </summary>
/// <remarks>
/// Every field this API returns is wrapped, and that is the whole point of it. This
/// application holds a local copy of a court file assembled from two sources at different
/// moments, and a caller reading "בית המשפט המחוזי חיפה" has no way to know whether that
/// was read an hour ago or in March unless the answer says so. In a case file the age of a
/// fact is part of the fact.
///
/// A field never collected is <c>value: null, updatedAt: null</c> rather than absent: a
/// missing key reads as "this API does not have that field", which is a different claim.
/// </remarks>
/// <param name="Value">What is held locally. Null when nothing has been collected.</param>
/// <param name="Source">
/// Which source said so: "api" (ממשק בתי תוכנה), "portal" (אתר נט המשפט, with the card),
/// "public" (the published record, with no identity at all) or "local" (typed in here).
///
/// Four values and not three, and "public" is the one that must not be read as equivalent to
/// the others. It names what נט המשפט publishes to everybody, which by the site's own
/// statement appears 48 hours after a decision is signed — so an absence under this source is
/// never evidence that nothing happened.
/// </param>
/// <param name="UpdatedAt">When that source last said it. Null when it never has.</param>
public sealed record Stamped<T>(T? Value, string Source, DateTimeOffset? UpdatedAt);

internal static class Stamped
{
    public static Stamped<T> Api<T>(T? value, DateTimeOffset? at) => new(value, "api", at);
    public static Stamped<T> Portal<T>(T? value, DateTimeOffset? at) => new(value, "portal", at);

    /// <summary>
    /// The published record, read anonymously — no card, no identity, no standing in the case.
    /// </summary>
    public static Stamped<T> Public<T>(T? value, DateTimeOffset? at) => new(value, "public", at);

    /// <summary>Something the lawyer set here, which no court system ever said.</summary>
    public static Stamped<T> Local<T>(T? value, DateTimeOffset? at) => new(value, "local", at);
}

/// <summary>
/// Read-only queries over what is already on this machine.
/// </summary>
/// <remarks>
/// This surface never reaches נט המשפט. Not as an optimisation — as its defining property.
/// The collection routes cost a PIN entry, they are rate-limited, and they take minutes;
/// anything built on top of an API whose calls might do that has to be written defensively
/// around every read. This one answers from disk, always, so a caller can poll it, join it,
/// and loop over it without consequence. What it cannot answer is a question about
/// something that was never collected, and it says so with a null timestamp rather than by
/// going to fetch it.
///
/// It is versioned in the path because it is meant to be built against, unlike the rest of
/// the API, which is shaped for this application's own screens and changes with them.
/// </remarks>
public static class LocalQueryApi
{
    public static void MapLocalQueries(this IEndpointRouteBuilder app)
    {
        var api = app.MapGroup("/api/local/v1");
        api.AddEndpointFilter(PathRefusal.Filter);

        Describe(api);
        Cases(api);
        Documents(api);
        Lists(api);
        Changes(api);
        Watched(api);
    }

    /// <summary>
    /// What this surface offers, from the surface itself.
    /// </summary>
    private static void Describe(RouteGroupBuilder api) =>
        api.MapGet("/", () => Results.Ok(new
        {
            name = "אהבל המשפט — שאילתות מקומיות",
            version = 1,
            // The same number under the two names the integration contract uses, so a
            // consumer reading three systems can ask each of them the same question.
            apiVersion = 1,
            app = "ahabal",
            readsFrom = "local",
            note =
                "קריאה בלבד ממה ששמור במחשב. אף נקודת קצה כאן אינה פונה לנט המשפט, אינה " +
                "מבקשת PIN ואינה נספרת במגבלת הקצב. כל שדה מוחזר עם המקור שאמר אותו ועם " +
                "מועד העדכון; שדה שמעולם לא נאסף חוזר עם ערך null ותאריך null.",
            endpoints = new[]
            {
                new { path = "/api/local/v1/cases", returns = "כל התיקים במעקב, עם רעננות לכל מקור" },
                new { path = "/api/local/v1/cases/{caseNumber}", returns = "תיק אחד: שדותיו והיקף כל רשימה" },
                new { path = "/api/local/v1/cases/{caseNumber}/documents", returns = "כל המסמכים בתיק, משני המקורות" },
                new { path = "/api/local/v1/cases/{caseNumber}/decisions", returns = "החלטות (ממשק בתי תוכנה)" },
                new { path = "/api/local/v1/cases/{caseNumber}/processes", returns = "הליכים (ממשק בתי תוכנה)" },
                new { path = "/api/local/v1/cases/{caseNumber}/protocols", returns = "פרוטוקולים" },
                new { path = "/api/local/v1/cases/{caseNumber}/sittings", returns = "דיונים (נט המשפט)" },
                new { path = "/api/local/v1/cases/{caseNumber}/pleas", returns = "כתבי טענות (נט המשפט)" },
                new { path = "/api/local/v1/cases/{caseNumber}/motions", returns = "בקשות והחלטות (נט המשפט)" },
                new { path = "/api/local/v1/cases/{caseNumber}/changes", returns = "מה נוסף בתיק מאז שהמחשב הזה ראה אותו" },
                new { path = "/api/local/v1/hearings", returns = "דיונים בכל התיקים (נט המשפט)" },
                new { path = "/api/local/v1/documents/{documentId}/content", returns = "בייטים של מסמך ששמור כאן" },
                new { path = "/api/local/v1/documents/portal/content", returns = "בייטים של מסמך פורטל ששמור כאן" },
                // Additive, and a separate list on purpose: /cases is the practice's own
                // cases and a consumer that reads it must see no change. These are cases
                // followed through the public record, with no standing in them.
                new { path = "/api/local/v1/watched", returns = "תיקים במעקב ציבורי, בלי הזדהות" },
                new { path = "/api/local/v1/watched/{caseNumber}", returns = "תיק אחד במעקב ציבורי" },
                new { path = "/api/local/v1/watched/{caseNumber}/decisions", returns = "ההחלטות הפומביות ששמורות כאן" },
            },
        }));

    // ---- the watch list -----------------------------------------------------------------

    /// <summary>
    /// Cases followed through the public record alone.
    /// </summary>
    /// <remarks>
    /// A surface of its own rather than rows added to <c>/cases</c>, and that is the additive
    /// rule doing its job: a consumer built against <c>/cases</c> asked for the practice's own
    /// cases, and quietly folding in cases the lawyer has no standing in would change what an
    /// existing endpoint means without changing its shape. Which is the harder kind of break
    /// to notice, because nothing fails.
    ///
    /// Same envelopes as everywhere else here: every field stamped with its source and its
    /// date, every list carrying <c>collected</c>, and a case that has never been read
    /// reporting that rather than reporting zero.
    ///
    /// The source is <c>public</c>, a fourth value beside <c>api</c>, <c>portal</c> and
    /// <c>local</c>. It is not interchangeable with the others and must not be read as one:
    /// what it names is the published record, which the site itself says appears 48 hours
    /// after a decision is signed. An absence here is not evidence of absence.
    /// </remarks>
    private static void Watched(RouteGroupBuilder api)
    {
        api.MapGet("/watched", (WatchStore watched) => Results.Ok(new
        {
            count = watched.All.Count,
            cases = watched.All.Select(Summarise),
        }));

        api.MapGet("/watched/{caseNumber}", (string caseNumber, WatchStore watched) =>
        {
            var entry = ResolveWatched(caseNumber, watched);

            return entry is null
                ? Results.NotFound(new { caseNumber, reason = "not-watched" })
                : Results.Ok(Summarise(entry));
        });

        api.MapGet("/watched/{caseNumber}/decisions", (string caseNumber, WatchStore watched) =>
        {
            var entry = ResolveWatched(caseNumber, watched);
            if (entry is null) return Results.NotFound(new { caseNumber, reason = "not-watched" });

            var held = PublicStore.Load(entry.StorageKey, entry.Display);

            return Results.Ok(new
            {
                caseNumber = entry.Display,
                count = held.Decisions.Count,
                source = "public",
                updatedAt = held.CollectedAt,
                // Never derived from the count. Zero decisions and never having managed to
                // look are the same number and different facts.
                collected = held.EverCollected,
                problem = held.Problem ?? entry.LastProblem,
                headers = held.Headers,
                items = held.Decisions.Select(d => new
                {
                    id = d.Id,
                    fields = d.Fields,
                    labels = d.Labels,
                    firstSeenAt = d.FirstSeenAt,
                    source = "public",
                }),
            });
        });
    }

    /// <summary>One watched case, every field carrying where it came from and when.</summary>
    private static object Summarise(WatchedCase watched)
    {
        var at = watched.LastCheckedAt;

        return new
        {
            caseNumber = watched.Display,
            storageKey = watched.StorageKey,
            // The site's own name for the case, when a read has produced one.
            caseName = Stamped.Public(watched.CaseName, at),
            court = Stamped.Public(watched.Court, at),
            // The watcher's own words. Never sent anywhere and never confused with the record.
            nickname = Stamped.Local(watched.Nickname, watched.AddedAt),
            note = Stamped.Local(watched.Note, watched.AddedAt),
            decisions = new
            {
                count = watched.DecisionCount,
                source = "public",
                updatedAt = at,
                collected = at is not null,
                problem = watched.LastProblem,
            },
            watchedSince = watched.AddedAt,
            enabled = watched.Enabled,
            // Present and null when no check has succeeded — which is the answer, and is not
            // the same as a check that found nothing.
            lastCheckedAt = at,
            lastProblem = watched.LastProblem,
        };
    }

    /// <summary>Finds a watched case by either spelling of the year.</summary>
    private static WatchedCase? ResolveWatched(string caseNumber, WatchStore watched)
    {
        var wanted = PortalCaseCollector.CoreNumber(caseNumber);

        return watched.All.FirstOrDefault(c =>
            c.StorageKey == caseNumber
            || PortalCaseCollector.CoreNumber(c.Display) == wanted);
    }

    // ---- cases ------------------------------------------------------------------------

    private static void Cases(RouteGroupBuilder api)
    {
        api.MapGet("/cases", (CaseStore cases) =>
        {
            var portal = PortalStore.Load();

            return Results.Ok(new
            {
                count = cases.All.Count,
                cases = cases.All.Select(t => Summarise(t, portal)),
            });
        });

        api.MapGet("/cases/{caseNumber}", (string caseNumber, CaseStore cases) =>
        {
            if (Resolve(caseNumber, cases) is not { } tracked)
                return NotTracked(caseNumber);

            var portal = PortalStore.Load();
            var snapshot = CaseArchive.LoadSnapshot(tracked.StorageKey);
            var manifest = CaseArchive.Load(tracked.StorageKey, tracked.Display);
            var detail = DetailFor(tracked, portal);
            var entry = EntryFor(tracked, portal);

            return Results.Ok(new
            {
                caseNumber = tracked.Display,
                tracked.StorageKey,
                fields = Fields(tracked, entry),
                sections = new
                {
                    decisions = Section(snapshot?.Decisions.Count, "api", snapshot?.SyncedAt, manifest.ApiProblem),
                    processes = Section(snapshot?.Processes.Count, "api", snapshot?.SyncedAt, manifest.ApiProblem),
                    protocols = snapshot?.Protocols.Count > 0
                        ? Section(snapshot.Protocols.Count, "api", snapshot.SyncedAt, null)
                        : Section(detail?.Protocols?.Rows.Count, "portal",
                            detail?.Protocols?.CollectedAt, detail?.Protocols?.Problem ?? manifest.ApiProblem),
                    sittings = Section(detail?.Sittings.Count, "portal", detail?.CollectedAt, detail?.Problem),
                    pleas = Section(detail?.Pleas?.Rows.Count, "portal",
                        detail?.Pleas?.CollectedAt, detail?.Pleas?.Problem),
                    motions = Section(detail?.Motions?.Rows.Count, "portal",
                        detail?.Motions?.CollectedAt, detail?.Motions?.Problem),
                    documents = Section(
                        manifest.Documents.Count(d => d.LastError is null)
                        + manifest.PortalDocuments.Count(d => d.LastError is null),
                        "both",
                        LatestDocument(manifest),
                        null),
                },
            });
        });
    }

    /// <summary>One line per case, enough to decide which one to ask about.</summary>
    private static object Summarise(TrackedCase tracked, PortalSnapshot portal)
    {
        var entry = EntryFor(tracked, portal);
        var manifest = CaseArchive.Load(tracked.StorageKey, tracked.Display);

        return new
        {
            caseNumber = tracked.Display,
            tracked.StorageKey,
            caseName = Stamped.Portal(entry?.CaseName, entry?.CollectedAt),
            court = Stamped.Portal(entry?.Court, entry?.CollectedAt),
            identity = Stamped.Local(tracked.PortalIdentityLabel, null),
            // The matter this case belongs to in the CRM, when the lawyer has said which.
            // Null is a real answer: the link is set by hand and most cases have none.
            crmCaseId = Stamped.Local(tracked.CrmCaseId, tracked.AddedAt),
            lastSyncedAt = tracked.LastSyncedAt,
            // Stated rather than left to be inferred from three empty lists.
            apiProblem = manifest.ApiProblem,
        };
    }

    private static object Fields(TrackedCase tracked, PortalCase? entry) => new
    {
        // The name, court, type and status come from נט המשפט and from nowhere else —
        // ממשק בתי תוכנה returns a case's contents and never its title.
        caseName = Stamped.Portal(entry?.CaseName, entry?.CollectedAt),
        caseType = Stamped.Portal(entry?.CaseType, entry?.CollectedAt),
        court = Stamped.Portal(entry?.Court, entry?.CollectedAt),
        status = Stamped.Portal(entry?.Status, entry?.CollectedAt),
        subject = Stamped.Portal(entry?.Subject, entry?.CollectedAt),
        // These three were set here, by the lawyer. No court system has an opinion on them.
        nickname = Stamped.Local(tracked.Nickname, tracked.AddedAt),
        identity = Stamped.Local(tracked.PortalIdentityLabel, tracked.AddedAt),
        // The cross-link to the CRM's matter. Only the id: the client behind it, and
        // everything personal about them, stays there and is never copied here.
        crmCaseId = Stamped.Local(tracked.CrmCaseId, tracked.AddedAt),
    };

    private static object Section(int? count, string source, DateTimeOffset? at, string? problem) => new
    {
        count = count ?? 0,
        source,
        updatedAt = at,
        // Never collected and collected-and-empty are different answers, and a count of
        // zero cannot tell them apart on its own.
        collected = at is not null,
        problem,
    };

    // ---- documents --------------------------------------------------------------------

    private static void Documents(RouteGroupBuilder api)
    {
        DocumentContent(api);

        api.MapGet("/cases/{caseNumber}/documents", (string caseNumber, CaseStore cases) =>
        {
            if (Resolve(caseNumber, cases) is not { } tracked)
                return NotTracked(caseNumber);

            // Hashed on the way out, once per document ever: the content key is what lets
            // another system recognise this file as one it already holds, and it cannot be
            // derived from any of the three ids the three systems use.
            var manifest = CaseArchive.LoadWithHashes(tracked.StorageKey, tracked.Display);
            var directory = CaseArchive.DocumentsDirectoryFor(tracked.StorageKey);

            // Both sources in one list, each saying which it is. They are not
            // interchangeable: the API's are the filed PDFs and carry a text layer, the
            // portal's are pictures of pages assembled here. A caller choosing what to
            // read, search or send needs that distinction, so it is a field rather than
            // something to infer from the source name.
            var documents = manifest.Documents
                .Select(d => new
                {
                    id = $"api:{d.DocumentId}",
                    documentId = (object)d.DocumentId,
                    title = d.Title,
                    source = "api",
                    kind = d.Source,
                    d.FileName,
                    d.SizeBytes,
                    pages = (int?)null,
                    hasTextLayer = true,
                    updatedAt = (DateTimeOffset?)d.DownloadedAt,
                    problem = d.LastError,
                    // Whether the bytes are on this machine right now. The manifest lists a
                    // document once it has been attempted, and a file the lawyer deleted in
                    // Explorer leaves the entry behind.
                    local = IsLocal(directory, d.FileName, d.LastError),
                    // Lowercase hex, or null when the file is not here to be read.
                    sha256 = d.Sha256,
                    contentUrl = $"/api/local/v1/documents/{d.DocumentId}/content",
                })
                .Concat(manifest.PortalDocuments.Select(d => new
                {
                    id = $"portal:{d.Key}",
                    documentId = (object)d.Key,
                    title = d.Title,
                    source = "portal",
                    kind = d.Source,
                    d.FileName,
                    d.SizeBytes,
                    pages = (int?)d.Pages,
                    // Assembled from page images. Nothing in it can be searched, copied or
                    // read aloud, and a caller that assumes otherwise gets silence.
                    hasTextLayer = false,
                    updatedAt = (DateTimeOffset?)d.DownloadedAt,
                    problem = d.LastError,
                    local = IsLocal(directory, d.FileName, d.LastError),
                    sha256 = d.Sha256,
                    contentUrl =
                        "/api/local/v1/documents/portal/content" +
                        $"?storageKey={Uri.EscapeDataString(tracked.StorageKey)}" +
                        $"&key={Uri.EscapeDataString(d.Key)}",
                }))
                .OrderByDescending(d => d.updatedAt)
                .ToList();

            return Results.Ok(new
            {
                caseNumber = tracked.Display,
                count = documents.Count(d => d.problem is null),
                updatedAt = LatestDocument(manifest),
                documents,
            });
        });
    }

    /// <summary>Whether the file this entry names is on the disk right now.</summary>
    private static bool IsLocal(string directory, string fileName, string? problem) =>
        problem is null
        && !string.IsNullOrEmpty(fileName)
        && File.Exists(Path.Combine(directory, fileName));

    /// <summary>
    /// The bytes of a document, from this machine only.
    /// </summary>
    /// <remarks>
    /// A second route to files the rest of the API already serves, and it exists because of
    /// what this surface promises. <c>/api/documents/{id}/content</c> falls back to fetching
    /// from נט המשפט when the file is not here — a minute of waiting, a place in the portal's
    /// rate limit, and possibly a PIN prompt in front of whoever is at the machine. A caller
    /// that was told this surface never does any of that would be entitled to loop over it.
    ///
    /// So these answer from the archive or answer 404. "Not downloaded" is a fact about this
    /// machine, and reporting it is the honest alternative to quietly going to get it.
    /// </remarks>
    private static void DocumentContent(RouteGroupBuilder api)
    {
        api.MapGet("/documents/{documentId:long}/content", (long documentId, HttpContext http) =>
        {
            if (!CaseArchive.TryFindDocument(documentId, out var path, out var fileName))
                return NotLocal();

            var extension = Path.GetExtension(fileName);
            return Results.File(
                path,
                DocumentServing.PrepareForLocalApi(http.Response, extension, $"{documentId}{extension}"),
                enableRangeProcessing: true);
        });

        // The portal's key can contain an ampersand — it is a postback argument, not an id —
        // so it travels as a query parameter rather than in the path.
        api.MapGet("/documents/portal/content", (string storageKey, string key) =>
            CaseArchive.TryFindPortalDocument(storageKey, key, out var path, out _)
                ? Results.File(path, "application/pdf", enableRangeProcessing: true)
                : NotLocal());
    }

    private static IResult NotLocal() =>
        Results.NotFound(new
        {
            error = "המסמך אינו שמור במחשב הזה.",
            // Distinct from not-tracked: the case is known, the document is known, and the
            // bytes are not here. This surface will not go and fetch them.
            reason = "not-local",
        });

    private static DateTimeOffset? LatestDocument(ArchiveManifest manifest)
    {
        var times = manifest.Documents.Where(d => d.LastError is null).Select(d => d.DownloadedAt)
            .Concat(manifest.PortalDocuments.Where(d => d.LastError is null).Select(d => d.DownloadedAt))
            .ToList();

        return times.Count == 0 ? null : times.Max();
    }

    // ---- the lists --------------------------------------------------------------------

    private static void Lists(RouteGroupBuilder api)
    {
        api.MapGet("/cases/{caseNumber}/decisions", (string caseNumber, CaseStore cases) =>
            FromArchive(caseNumber, cases, (s, m) => (s?.Decisions, s?.SyncedAt, "api", m.ApiProblem)));

        api.MapGet("/cases/{caseNumber}/processes", (string caseNumber, CaseStore cases) =>
            FromArchive(caseNumber, cases, (s, m) => (s?.Processes, s?.SyncedAt, "api", m.ApiProblem)));

        api.MapGet("/cases/{caseNumber}/protocols", (string caseNumber, CaseStore cases) =>
        {
            if (Resolve(caseNumber, cases) is not { } tracked) return NotTracked(caseNumber);

            var snapshot = CaseArchive.LoadSnapshot(tracked.StorageKey);
            var manifest = CaseArchive.Load(tracked.StorageKey, tracked.Display);

            // The one list both sources hold. The API's are preferred and said to be; the
            // portal's stand in only for a case the API will not serve.
            if (snapshot?.Protocols.Count > 0)
                return Wrap(tracked, snapshot.Protocols, "api", snapshot.SyncedAt, null);

            var table = DetailFor(tracked, PortalStore.Load())?.Protocols;

            return table is null
                ? Wrap(tracked, Array.Empty<object>(), "api", snapshot?.SyncedAt, manifest.ApiProblem)
                : Wrap(tracked, Rows(table), "portal", table.CollectedAt, table.Problem);
        });

        api.MapGet("/cases/{caseNumber}/sittings", (string caseNumber, CaseStore cases) =>
        {
            if (Resolve(caseNumber, cases) is not { } tracked) return NotTracked(caseNumber);

            var detail = DetailFor(tracked, PortalStore.Load());
            return Wrap(tracked, detail?.Sittings ?? [], "portal", detail?.CollectedAt, detail?.Problem);
        });

        api.MapGet("/cases/{caseNumber}/pleas", (string caseNumber, CaseStore cases) =>
            FromPortalTable(caseNumber, cases, d => d?.Pleas));

        api.MapGet("/cases/{caseNumber}/motions", (string caseNumber, CaseStore cases) =>
            FromPortalTable(caseNumber, cases, d => d?.Motions));

        api.MapGet("/hearings", (CaseStore cases) =>
        {
            var portal = PortalStore.Load();

            // Both collections that hold hearings, not only the account-wide list. That list
            // is collected under the pinned identity alone, so a case held under another one
            // was absent from it entirely while its own sittings sat on disk — a diary built
            // from here would have been missing court dates it had already been given.
            var hearings = PortalStore.AllHearings(portal);

            // The newest of everything included, rather than the stamp of one of the two
            // collections. Each row still carries its own collectedAt, which is the field to
            // read when it matters which.
            DateTimeOffset? updatedAt = hearings.Count == 0
                ? portal.HearingsCollectedAt
                : hearings.Max(h => h.CollectedAt) is var newest
                  && (portal.HearingsCollectedAt is null || newest > portal.HearingsCollectedAt)
                    ? newest
                    : portal.HearingsCollectedAt;

            return Results.Ok(new
            {
                count = hearings.Count,
                source = "portal",
                updatedAt,
                // "Has anything ever been asked", not "is the account-wide list present".
                // A case's own sittings are an answer from נט המשפט like any other, and
                // reporting collected:false beside a non-empty list said two things at once.
                collected = updatedAt is not null,
                hearings,
            });
        });
    }

    private static IResult FromArchive<T>(
        string caseNumber,
        CaseStore cases,
        Func<CaseSnapshot?, ArchiveManifest, (List<T>? Items, DateTimeOffset? At, string Source, string? Problem)> pick)
    {
        if (Resolve(caseNumber, cases) is not { } tracked) return NotTracked(caseNumber);

        var manifest = CaseArchive.Load(tracked.StorageKey, tracked.Display);
        var (items, at, source, problem) = pick(CaseArchive.LoadSnapshot(tracked.StorageKey), manifest);

        return Wrap(tracked, items ?? [], source, at, problem);
    }

    private static IResult FromPortalTable(
        string caseNumber, CaseStore cases, Func<PortalCaseDetail?, PortalTable?> pick)
    {
        if (Resolve(caseNumber, cases) is not { } tracked) return NotTracked(caseNumber);

        var detail = DetailFor(tracked, PortalStore.Load());
        var table = pick(detail);

        return table is null
            ? Wrap(tracked, Array.Empty<object>(), "portal", null, detail?.Problem)
            : Wrap(tracked, Rows(table), "portal", table.CollectedAt, table.Problem);
    }

    /// <summary>
    /// A portal table as plain records, keeping נט המשפט's own column names alongside.
    /// </summary>
    /// <remarks>
    /// The Hebrew labels travel with every row rather than being mapped onto field names
    /// chosen here. These screens' columns have never been catalogued, and a mapping
    /// written against columns nobody read is how a "תאריך הגשה" becomes a "תאריך החלטה" —
    /// a mislabelling that reads as data.
    /// </remarks>
    private static List<object> Rows(PortalTable table) =>
        [.. table.Rows.Select(r => (object)new
        {
            fields = r.Fields,
            labels = r.Labels,
            // What the row can open, when it offers anything.
            documentKey = r.Actions.Values
                .FirstOrDefault(a => a.Target.EndsWith("btnDocument", StringComparison.Ordinal))?.Argument,
        })];

    private static IResult Wrap<T>(
        TrackedCase tracked, IReadOnlyCollection<T> items, string source, DateTimeOffset? at, string? problem) =>
        Results.Ok(new
        {
            caseNumber = tracked.Display,
            count = items.Count,
            source,
            updatedAt = at,
            // A caller cannot tell "nothing there" from "never asked" out of a count, and
            // in a case file those mean very different things.
            collected = at is not null,
            problem,
            items,
        });

    // ---- what is new ------------------------------------------------------------------

    /// <summary>
    /// What has appeared in a case since this machine first saw it.
    /// </summary>
    /// <remarks>
    /// The same record the "חדש בתיקים שלכם" panel reads, exposed for a consumer that wants
    /// to write an activity line rather than draw a panel. Every entry carries the id it is
    /// known by here — <c>decision:123</c> — so a consumer can record it once and recognise
    /// it again on the next poll instead of duplicating it.
    ///
    /// It is computed from the disk like everything else on this surface. Nothing here
    /// triggers a sync, so a case that is never synced reports nothing new forever, which is
    /// the truth about this machine rather than about the court file.
    /// </remarks>
    private static void Changes(RouteGroupBuilder api) =>
        api.MapGet("/cases/{caseNumber}/changes", (string caseNumber, CaseStore cases) =>
        {
            if (Resolve(caseNumber, cases) is not { } tracked) return NotTracked(caseNumber);

            var changes = CaseChangeLog.Load(tracked.StorageKey);

            var items = changes.Recent
                .OrderByDescending(c => c.FirstSeenAt)
                .Select(c => new
                {
                    c.Id,
                    c.Kind,
                    c.KindLabel,
                    c.Title,
                    c.Date,
                    c.Source,
                    c.FirstSeenAt,
                })
                .ToList();

            return Results.Ok(new
            {
                caseNumber = tracked.Display,
                count = items.Count,
                // Both sources feed this list, and each entry names its own.
                source = "both",
                updatedAt = items.Count > 0 ? items[0].FirstSeenAt : changes.BaselineAt,
                // Whether this machine has ever established what the case held. Until it
                // has, an empty list means "never looked", not "nothing has happened" —
                // and the first look deliberately announces nothing, because everything in
                // a case is new to a machine that has just met it.
                collected = changes.BaselineAt is not null,
                // Since when "new" has been measured from. Without it, an empty list cannot
                // be read: a case watched since yesterday and one watched for a year both
                // report nothing.
                since = changes.BaselineAt,
                problem = (string?)null,
                items,
            });
        });

    // ---- shared -----------------------------------------------------------------------

    /// <summary>
    /// Finds a tracked case by whatever the caller wrote.
    /// </summary>
    /// <remarks>
    /// Both spellings resolve — the storage key with its four-digit year, and the form a
    /// lawyer writes. Making a caller know which one this application stores would be
    /// exposing an implementation detail as an interface.
    /// </remarks>
    private static TrackedCase? Resolve(string caseNumber, CaseStore cases)
    {
        var wanted = PortalCaseCollector.CoreNumber(caseNumber);

        return cases.All.FirstOrDefault(c =>
            c.StorageKey == caseNumber
            || PortalCaseCollector.CoreNumber(c.Display) == wanted);
    }

    private static PortalCase? EntryFor(TrackedCase tracked, PortalSnapshot portal)
    {
        var key = PortalCaseCollector.CoreNumber(tracked.Display);

        return portal.Cases.FirstOrDefault(c => PortalCaseCollector.CoreNumber(c.CaseNumber) == key);
    }

    private static PortalCaseDetail? DetailFor(TrackedCase tracked, PortalSnapshot portal) =>
        portal.CaseDetails.GetValueOrDefault(PortalCaseCollector.CoreNumber(tracked.Display));

    private static IResult NotTracked(string caseNumber) =>
        Results.NotFound(new
        {
            error = $"התיק {caseNumber} אינו ברשימת המעקב, ולכן אין עליו מידע מקומי.",
            // The distinction matters to a caller: this is not "no such case", it is "this
            // machine holds nothing about it".
            reason = "not-tracked",
        });
}
