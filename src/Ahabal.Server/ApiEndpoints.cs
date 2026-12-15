using Ahabal.Core;
using Ahabal.Core.Errors;
using Ahabal.Core.Export;
using Ahabal.Core.Models;
using Ahabal.Core.Portal;
using Ahabal.Core.Public;
using Ahabal.Core.Security;
using Ahabal.Core.Soap;
using Ahabal.Core.Storage;
using Ahabal.Core.Timeline;

using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace Ahabal.Server;

public static class ApiEndpoints
{
    public static void MapApi(this IEndpointRouteBuilder app)
    {
        var api = app.MapGroup("/api");

        // A key or id that is not a plain name is refused by SafePath wherever it is about to
        // become a path. Here it becomes an answer rather than a 500.
        api.AddEndpointFilter(PathRefusal.Filter);

        api.MapGet("/health", (CaseStore cases, AhabalHost host) => Results.Ok(new
        {
            version = typeof(ApiEndpoints).Assembly.GetName().Version?.ToString(),
            trackedCases = cases.All.Count,
            // Demo mode has no card and reaches no network. The first-run screen has to
            // know, or it would walk someone through choosing a certificate that this
            // process is never going to use.
            demo = host.UseFixtures,
            // How this installation reaches נט המשפט, and whether that way is set up. Decided
            // here rather than on the screen, because "a certificate exists" stops being the
            // whole answer the moment there is a way in that has no certificate.
            authMode = Settings.Load().EffectiveAuthMode,
            setupComplete = AuthState.SetupComplete(Settings.Load()),
        }));

        // The lock status of every operation, so the UI can render "טרם זמין" panels from
        // data rather than from hard-coded knowledge scattered across components.
        api.MapGet("/features", () => Results.Ok(
            Operations.All.Select(op => new
            {
                op.Service,
                operation = op.Name,
                available = op.Status == OperationStatus.Available,
                reason = op.Status == OperationStatus.Available
                    ? null
                    : "השירות דוחה כל בקשה בשגיאה 2627. ראו הסבר במסמכי הפרויקט.",
            })));

        MapCertificates(api);
        MapSettings(api);
        api.MapUpdates();
        api.MapSetup();
        MapCases(api);
        MapDocuments(api);
        MapAttachments(api);
        MapSubmissions(api);
        MapArchive(api);
        MapPortal(api);
        api.MapCard();
        api.MapAuth();
        api.MapNotifications();
        api.MapDiagnostics();
    }

    private static void MapCertificates(RouteGroupBuilder api)
    {
        // Listing certificates reads the store only. It does not touch the card and does
        // not prompt for a PIN, so it is safe to call when the settings screen opens.
        api.MapGet("/certificates", () => Results.Ok(
            CertificateResolver.FindCandidates(includeExpired: true).Select(c => new
            {
                c.Thumbprint,
                c.Subject,
                c.Issuer,
                notAfter = c.NotAfter,
                c.IsExpired,
                c.DaysUntilExpiry,
                idNumber = c.IdNumber,
                // A distinguished name is not a label. Without these three a card's two
                // certificates are indistinguishable on screen, and a colleague's is only
                // distinguishable by reading an id out of the middle of a long string.
                c.DisplayName,
                c.Purpose,
                c.ShortThumbprint,
                c.SupportsClientAuthentication,
            })));
    }

    private static void MapSettings(RouteGroupBuilder api)
    {
        api.MapGet("/settings", (Settings settings) =>
        {
            // So the screen shows what is saved, not the certificate's number in its place,
            // and the next save sends the number back instead of clearing it.
            AhabalHost.AdoptIdFromCertificate(settings);
            return Results.Ok(new
            {
                settings.CertificateThumbprint,
                settings.UserId,
                settings.Theme,
                settings.TextScale,
                settings.ReduceMotion,
                // Both of these were settable on screen and absent here, so the checkboxes
                // wrote to a value the server never read back and never stored: turning the
                // portal collection off appeared to work and did nothing.
                settings.CollectFromPortal,
                settings.FetchDocumentsInBackground,
                settings.PortalIdentity,
                settings.PortalIdentityLabel,
                settings.SyncOnStartup,
                settings.LawyerName,
                settings.LawyerLicence,
                settings.LawyerAddress,
                settings.LawyerPhone,
                settings.LawyerFax,
                // The integration surface. The key is returned because the whole point of the
                // screen is to copy it into the consumer — it never leaves this machine, and
                // this response already requires the per-launch token to read.
                settings.LocalApiEnabled,
                settings.LocalApiPort,
                settings.LocalApiToken,
                // The one outbound contact this application makes on its own, and the address it
                // makes it to. Both are on the settings screen because a program that reaches a
                // server unasked owes the user the switch and the address, not just the switch.
                settings.AutoCheckForUpdates,
                settings.UpdateFeedUrl,
                // Read-only here. It is changed through POST /api/auth/mode, never by a settings
                // save — see AuthEndpoints.
                authMode = settings.EffectiveAuthMode,
            });
        });

        // What the integration surface is actually doing, as opposed to what was asked for.
        //
        // Separate from the settings themselves because the two can disagree: a port taken
        // by something else, or a feature switched on with no key minted yet, is a setting
        // that reads as "on" over a surface that answers nothing.
        api.MapGet("/settings/local-api", (Settings settings, AhabalHost host) => Results.Ok(new
        {
            settings.LocalApiEnabled,
            settings.LocalApiPort,
            hasToken = !string.IsNullOrWhiteSpace(settings.LocalApiToken),
            // Listening on the port that is currently configured. A port changed since
            // launch leaves the old one answering, which is not what the screen now says.
            listening = host.LocalApiUrl is not null
                        && new Uri(host.LocalApiUrl).Port == settings.LocalApiPort,
            url = host.LocalApiUrl,
            problem = host.LocalApiProblem,
            discoveryFile = LocalApiDiscovery.FilePath,
        }));

        // Mints a new integration key, replacing any previous one.
        //
        // Server-side, and by an explicit press. Generating it in page script would put the
        // key in a place this application has spent real effort keeping keys out of, and
        // replacing it is how a key is revoked — the old value stops being accepted the
        // moment this returns.
        api.MapPost("/settings/local-api/token", (Settings settings, AhabalHost host) =>
        {
            settings.LocalApiToken = Settings.NewLocalApiToken();
            settings.Save();
            host.ApplyLocalApiSettings(settings);

            return Results.Ok(new { token = settings.LocalApiToken });
        });

        api.MapDelete("/settings/local-api/token", (Settings settings, AhabalHost host) =>
        {
            settings.LocalApiToken = null;
            settings.Save();
            host.ApplyLocalApiSettings(settings);

            return Results.Ok(new { revoked = true });
        });

        api.MapPut("/settings", async (HttpContext http, Settings settings, AhabalHost host) =>
        {
            var incoming = await http.Request.ReadFromJsonAsync<Settings>();
            if (incoming is null) return Results.BadRequest(new { error = "גוף הבקשה אינו תקין." });

            if (incoming.LocalApiPort is < 1024 or > 65535)
            {
                // Named rather than clamped: a port silently changed to something else is a
                // consumer that cannot connect and a screen that says it should be able to.
                return Results.BadRequest(new
                {
                    error = "פורט שיתוף הנתונים חייב להיות בין 1024 ל‑65535.",
                });
            }

            // Typed by hand when the certificate does not carry it, so checked here: a wrong
            // number is sent in every request, and the court answers it with failures that
            // never mention the number.
            var userId = incoming.UserId?.Trim();
            if (!string.IsNullOrEmpty(userId))
            {
                if (!CertificateResolver.IsValidIsraeliId(userId))
                {
                    return Results.BadRequest(new
                    {
                        error = "מספר הזהות אינו תקין. הזינו תשע ספרות, כולל ספרת הביקורת.",
                    });
                }

                userId = userId.PadLeft(9, '0');
            }

            settings.CertificateThumbprint = incoming.CertificateThumbprint;
            settings.UserId = string.IsNullOrEmpty(userId) ? null : userId;
            // A screen loaded before the number was filled sends it back empty.
            AhabalHost.AdoptIdFromCertificate(settings);
            settings.Theme = incoming.Theme;
            settings.TextScale = incoming.TextScale;
            settings.ReduceMotion = incoming.ReduceMotion;
            settings.CollectFromPortal = incoming.CollectFromPortal;
            settings.FetchDocumentsInBackground = incoming.FetchDocumentsInBackground;
            settings.PortalIdentity = incoming.PortalIdentity;
            settings.PortalIdentityLabel = incoming.PortalIdentityLabel;
            settings.SyncOnStartup = incoming.SyncOnStartup;
            settings.LawyerName = incoming.LawyerName;
            settings.LawyerLicence = incoming.LawyerLicence;
            settings.LawyerAddress = incoming.LawyerAddress;
            settings.LawyerPhone = incoming.LawyerPhone;
            settings.LawyerFax = incoming.LawyerFax;
            settings.LocalApiEnabled = incoming.LocalApiEnabled;
            settings.LocalApiPort = incoming.LocalApiPort;
            settings.AutoCheckForUpdates = incoming.AutoCheckForUpdates;
            settings.UpdateFeedUrl = string.IsNullOrWhiteSpace(incoming.UpdateFeedUrl)
                ? null
                : incoming.UpdateFeedUrl.Trim();
            // The key itself is only ever set by the mint and revoke routes above. Taking it
            // from the request body would let a screen that never displayed it — an older
            // build's settings form — silently erase it on the next save.
            settings.Save();

            // Switching the surface off has to take effect now, not at the next launch: the
            // socket stays bound, so revocation is the guard refusing the key.
            host.ApplyLocalApiSettings(settings);

            return Results.Ok(new
            {
                saved = true,
                // Stated because it cannot be done live: the listener binds at startup, so a
                // port that was just changed — or switched on since launch — is a setting
                // that is saved and not yet true.
                restartRequiredForPort =
                    settings.LocalApiEnabled &&
                    (host.LocalApiUrl is null
                     || new Uri(host.LocalApiUrl).Port != settings.LocalApiPort),
            });
        });
    }

    private static void MapCases(RouteGroupBuilder api)
    {
        api.MapGet("/cases", (CaseStore cases) => Results.Ok(cases.All));

        // How much of each case is on this machine: the documents its lists name, and how
        // many of them are downloaded. Disk only. A case left out could not be counted, and
        // is said as its lists say it — never as complete.
        api.MapGet("/cases/coverage", (CaseStore cases, SyncJobs jobs) => Results.Ok(jobs.Coverage(cases.All)));

        api.MapPost("/cases", async (HttpContext http, CaseStore cases, SyncJobs jobs, AhabalHost host) =>
        {
            var body = await http.Request.ReadFromJsonAsync<AddCaseRequest>();

            if (!TryReadCaseNumber(body?.CaseNumber, out var key, out var error))
            {
                // The message is already user-facing Hebrew, and it names the specific
                // problem rather than saying "invalid" (SC 3.3.3).
                return Results.BadRequest(new { error });
            }

            var existing = cases.Find(key!.StorageKey);

            // The identity is given rather than discovered. A case belongs to exactly one
            // and the lawyer knows which; finding out by asking the portal would mean
            // switching identity and re-reading the case list once per identity, per case.
            var tracked = cases.Add(
                key!, body?.Nickname, body?.PortalIdentity, body?.PortalIdentityLabel);

            // A case starts filling the moment it is tracked, rather than waiting to be
            // opened. Adding one and finding it still empty an hour later is the gap a
            // live user reported: the sync did start, but only when they finally opened
            // the case, so the wait happened exactly when they wanted to read it.
            //
            // Never in demo mode, which promises no card and no network — and where a
            // background sync against the fixtures is work nobody asked for.
            if (existing is null && !host.UseFixtures) jobs.Start(tracked.StorageKey);

            return Results.Ok(tracked);
        });

        // Which of the card's identities can see this case number.
        //
        // A case is listed under exactly one נט המשפט identity and is simply *absent* from
        // the others — not refused, missing — so a case tracked under the wrong one reports
        // itself as not existing. Until now the add form asked the lawyer to supply the
        // identity, which is asking them to know something this machine has already written
        // down: every collected list is stored scoped to the identity it came from.
        //
        // Two passes, and the split is the whole design. `live: false` reads the disk and
        // costs nothing, which answers most numbers because they came off a list already
        // collected. `live: true` runs the expensive half — switch identity, re-read the
        // list, once per identity — and happens **only** when a person has pressed a button
        // asking for it. docs/STATUS.md §3 ruled out discovering identities automatically,
        // and it was right: that meant paying this per case on every sync, against a portal
        // that rate-limits. Once, for one case, on request, is a different order of cost.
        api.MapPost("/cases/probe",
            async (HttpContext http, AhabalHost host, CaseStore cases, SyncJobs jobs) =>
            {
                var body = await http.Request.ReadFromJsonAsync<ProbeCaseRequest>();

                if (!TryReadCaseNumber(body?.CaseNumber, out var key, out var error))
                {
                    // Already user-facing Hebrew naming the specific problem (SC 3.3.3).
                    return Results.BadRequest(new { error });
                }

                var snapshot = PortalStore.Load();
                var tracked = cases.Find(key!.StorageKey) is not null;

                var fromDisk = CaseProbe.FromDisk(key!, snapshot, snapshot.Identities, tracked);

                // Found on disk, or not asked to look further. Either way nothing is
                // touched: no card, no navigation, no PIN.
                if (!body!.Live || fromDisk.Matches.Count > 0) return Results.Ok(fromDisk);

                // The live search needs the card, and with the card out the warm-up below has
                // nothing to unlock — the portal would then meet Windows' own card prompt.
                if (host.CardMissingReason() is { } missing) return CardMissing(missing);

                // Both prompts first, together, before a scan that runs for a minute and a
                // half — the same reason collect-all-identities does it. A second prompt
                // arriving mid-scan, unexplained, reads as a malfunction.
                await host.WarmCardAsync(cancellationToken: http.RequestAborted);

                // The live search switches identity once per identity, like the full scan, and
                // holds the portal for the same reason. See SyncJobs.EnterExclusivePortalAsync.
                await using var exclusive = await jobs.EnterExclusivePortalAsync(http.RequestAborted);

                var portal = await host.EnsurePortalAsync();

                if (portal is null)
                {
                    return Results.Json(
                        new { error = host.PortalUnavailableReason },
                        statusCode: StatusCodes.Status503ServiceUnavailable);
                }

                var list = await ReadIdentitiesAsync(portal, http.RequestAborted);

                if (list.Problem is not null)
                {
                    PortalLog.Write($"חיפוש תיק {key!.Display}: נעצר לפני האיסוף — {list.Problem}");

                    return Results.Json(
                        new { error = list.Problem }, statusCode: StatusCodes.Status502BadGateway);
                }

                var report = new List<IdentityProbe>();
                var core = PortalCaseCollector.CoreNumber(key!.Display);

                // From the month before the one the number was opened in, as opening a case
                // already does. Searched from 2000, one identity's list is 197 cases over pages
                // that stopped being read after 17, and a case opened that month, on that
                // identity, was reported as listed nowhere.
                var narrowed = PortalCaseListRange.SearchFromFor(key!.Display);

                foreach (var identity in list.Identities)
                {
                    http.RequestAborted.ThrowIfCancellationRequested();

                    var result = await new PortalCollector(portal)
                        {
                            Identity = identity.Value,
                            CasesFrom = narrowed ?? PortalCaseListRange.DefaultFrom,
                        }
                        .CollectMyCasesAsync(http.RequestAborted);

                    // Kept, scoped to this identity. The lists were fetched at the cost of a
                    // navigation each; throwing them away would mean paying it again for the
                    // next number typed in, and the store is built to hold several side by
                    // side precisely for this. A narrowed list only adds: it knows nothing of
                    // the cases opened outside its months, and must not erase them.
                    if (narrowed is null) PortalStore.MergeCases(snapshot, result, identity.Value);
                    else PortalStore.AddCases(snapshot, result, identity.Value);

                    var found = result.Rows
                        .Select(r => PortalMapper.ToCase(r, result.CollectedAt))
                        .OfType<PortalCase>()
                        .Any(c => PortalCaseCollector.CoreNumber(c.CaseNumber) == core);

                    // A list that could not be read says nothing about the case. Reported as
                    // "could not ask", never as "not there" — the whole point of asking.
                    report.Add(new IdentityProbe(
                        identity.Value, identity.Label, found, result.Problem));

                    PortalLog.Write(
                        $"חיפוש תיק {key!.Display}: {identity.Label} — " +
                        $"{result.Rows.Count} תיקים ברשימה, " +
                        (found ? "נמצא" : "לא נמצא") +
                        (result.Problem is not null ? $"; {result.Problem}" : string.Empty));
                }

                PortalStore.Save(snapshot);

                var probe = CaseProbe.Resolve(key!, tracked, searched: true, report);

                PortalLog.Write(
                    $"חיפוש תיק {key!.Display}: " +
                    (probe.Identity is not null
                        ? $"שויך לזהות {probe.IdentityLabel}."
                        : probe.Matches.Count > 1
                            ? $"נמצא ב-{probe.Matches.Count} זהויות — לא נבחרה אף אחת."
                            : "לא נמצא באף זהות."));

                return Results.Ok(probe);
            });

        // ---- watching a case nobody here is party to ---------------------------------
        //
        // A list of its own, answered by a browser of its own, carrying no certificate. See
        // WatchStore for why it is not a flag on the tracked list, and PublicDecisionCollector
        // for what it can and cannot see.

        api.MapGet("/watched", (WatchStore watched) => Results.Ok(watched.All));

        api.MapPost("/watched", async (HttpContext http, WatchStore watched, SyncJobs jobs, AhabalHost host) =>
        {
            var body = await http.Request.ReadFromJsonAsync<WatchCaseRequest>();

            // The route most likely to be handed a whole line rather than a number: a case
            // somebody watches is usually one they read about somewhere else.
            if (!TryReadCaseNumber(body?.CaseNumber, out var key, out var error))
            {
                return Results.BadRequest(new { error });
            }

            var existing = watched.Find(key!.StorageKey);
            var added = watched.Add(key!.StorageKey, key!.Display, body?.Nickname, body?.Note);

            // Checked straight away, so the screen fills rather than sitting on "טרם נבדק"
            // until the next pass. Never in demo mode, which promises no network.
            if (existing is null && !host.UseFixtures) jobs.StartWatchCheck(added.StorageKey);

            return Results.Ok(added);
        });

        api.MapDelete("/watched/{storageKey}", (string storageKey, WatchStore watched) =>
        {
            if (!watched.Remove(storageKey)) return Results.NotFound();

            // The decisions go with it, and so do the files. Kept, a case removed and watched
            // again would compare against a record from months ago and announce its whole
            // contents as new — and would leave documents on the disk for a case the lawyer
            // has said they are no longer following.
            PublicStore.Forget(storageKey);
            PublicDocuments.Forget(storageKey);
            return Results.NoContent();
        });

        api.MapPut("/watched/{storageKey}/enabled",
            async (string storageKey, HttpContext http, WatchStore watched) =>
            {
                var body = await http.Request.ReadFromJsonAsync<SetSyncEnabledRequest>();
                if (body is null) return Results.BadRequest();

                return watched.SetEnabled(storageKey, body.Enabled)
                    ? Results.Ok(new { storageKey, body.Enabled })
                    : Results.NotFound();
            });

        // Checks one watched case now. Returns immediately: the check is a job, and it shows
        // in the same status strip everything else does — which is half of what this
        // application owes for reaching a server.
        api.MapPost("/watched/{storageKey}/check", (string storageKey, WatchStore watched, SyncJobs jobs) =>
            watched.Find(storageKey) is null
                ? Results.NotFound()
                : Results.Accepted($"/api/jobs", jobs.StartWatchCheck(storageKey)));

        // Checks every watched case now.
        api.MapPost("/watched/check-all", (SyncJobs jobs) =>
        {
            var job = jobs.StartWatchPass(force: true);
            return job is null
                ? Results.Ok(new { started = false, reason = "אין תיקים ברשימת המעקב." })
                : Results.Accepted("/api/jobs", job);
        });

        // What this machine holds about one watched case: the decisions, in the public site's
        // own column names, and when each was first seen here.
        api.MapGet("/watched/{storageKey}/decisions", (string storageKey, WatchStore watched) =>
        {
            var entry = watched.Find(storageKey);
            if (entry is null) return Results.NotFound();

            var held = PublicStore.Load(storageKey, entry.Display);

            return Results.Ok(new
            {
                entry.StorageKey,
                entry.Display,
                caseName = held.CaseName ?? entry.CaseName,
                court = held.Court ?? entry.Court,
                held.Headers,
                // Distinguished from an empty list on purpose: a case with nothing published
                // and a case nobody has managed to read are the same zero and completely
                // different facts.
                collected = held.EverCollected,
                collectedAt = held.CollectedAt,
                problem = held.Problem ?? entry.LastProblem,
                decisions = held.Decisions.Select(d => new
                {
                    d.Id,
                    d.Fields,
                    d.Labels,
                    d.FirstSeenAt,
                    // Whether the published row offered a document at all. Said rather than
                    // inferred from the file being absent: a decision with nothing attached
                    // and one nobody has fetched yet are different facts, and only one of
                    // them is worth a button.
                    hasDocument = d.Open is not null,
                    document = d.File is null ? null : new
                    {
                        d.File.FileName,
                        d.File.Pages,
                        d.File.SizeBytes,
                        d.File.DownloadedAt,
                        d.File.Sha256,
                        // Always false, and carried rather than assumed. The public viewer
                        // returns pictures of pages, so nothing in these files can be
                        // searched, copied or read aloud.
                        d.File.HasTextLayer,
                    },
                    d.Problem,
                    // Whether a watch pass will try the failed document again by itself, so the
                    // screen can say so instead of leaving the lawyer to remember.
                    retrying = PublicStore.AwaitsRetry(d),
                }),
            });
        });

        // Fetches one published decision to this machine. Returns immediately: the route
        // re-runs the case search, clicks the row and pulls the pages four at a time.
        api.MapPost("/watched/{storageKey}/decisions/{decisionId}/fetch",
            (string storageKey, string decisionId, WatchStore watched, SyncJobs jobs) =>
            {
                var entry = watched.Find(storageKey);
                if (entry is null) return Results.NotFound();

                var held = PublicStore.Load(storageKey, entry.Display);
                var decision = held.Decisions.FirstOrDefault(d => d.Id == decisionId);

                if (decision is null) return Results.NotFound();

                return Results.Accepted("/api/jobs", jobs.StartWatchDocument(
                    storageKey, decisionId, PublicDocuments.TitleFor(decision)));
            });

        // The bytes of a decision already fetched here. Never reaches the site: a document
        // that is not on this machine is a 404, not a download.
        api.MapGet("/watched/{storageKey}/decisions/{decisionId}/content",
            (string storageKey, string decisionId, WatchStore watched) =>
            {
                var entry = watched.Find(storageKey);
                if (entry is null) return Results.NotFound();

                var held = PublicStore.Load(storageKey, entry.Display);
                var file = held.Decisions.FirstOrDefault(d => d.Id == decisionId)?.File;

                if (file is null) return Results.NotFound(new { reason = "not-local" });

                var path = PublicDocuments.PathFor(storageKey, file.FileName);

                // Inline, like the portal's documents: the decision screen shows it in a frame.
                // Served as an attachment it was a download, and the only way to reach it was a
                // new-window link the main window refuses — so pressing it did nothing at all.
                return path is null
                    ? Results.NotFound(new { reason = "not-local" })
                    : Results.File(path, "application/pdf", enableRangeProcessing: true,
                        fileDownloadName: null);
            });

        // Every anonymous look this machine has taken at the public site. The half of the
        // obligation that survives nobody watching the screen — see PublicAccessLog.
        api.MapGet("/watched/log", (int? limit) => Results.Ok(new
        {
            file = PublicAccessLog.FilePath,
            entries = PublicAccessLog.Recent(Math.Clamp(limit ?? 50, 1, 500)),
        }));

        // Turns automatic updating on or off for one case.
        //
        // The switch governs the passes nobody asked for — the startup run and the
        // background sweep. Opening a case and pressing "update now" is an instruction, and
        // is still obeyed: a switch that also disabled the button in front of you would be
        // a trap rather than a setting.
        api.MapPut("/cases/{storageKey}/sync-enabled",
            async (string storageKey, HttpContext http, CaseStore cases) =>
            {
                var body = await http.Request.ReadFromJsonAsync<SetSyncEnabledRequest>();
                if (body is null) return Results.BadRequest(new { error = "גוף הבקשה אינו תקין." });

                if (!cases.SetSyncEnabled(storageKey, body.Enabled))
                    return Results.NotFound(new { error = "התיק אינו ברשימת המעקב." });

                PortalLog.Write(
                    $"מעקב: עדכון אוטומטי לתיק {storageKey} " +
                    (body.Enabled ? "הופעל" : "כובה") + " על ידי המשתמש.");

                return Results.Ok(cases.Find(storageKey));
            });

        // The Claude skill shipped inside this application: whether it is installed, and the
        // button that installs or removes it. Disk only — nothing here reaches a network.
        api.MapGet("/claude-skill", () => Results.Ok(SkillView(Core.Claude.ClaudeSkill.Check())));

        api.MapPost("/claude-skill/install", () =>
        {
            try
            {
                PortalLog.Write($"Claude: התקנת הסקיל {Core.Claude.ClaudeSkill.Name} התבקשה, אל {Core.Claude.ClaudeSkill.DefaultTarget}.");
                var status = Core.Claude.ClaudeSkill.Install();
                PortalLog.Write($"Claude: הסקיל {Core.Claude.ClaudeSkill.Name} הותקן ב-{status.Path}.");
                return Results.Ok(SkillView(status));
            }
            catch (Exception ex)
            {
                // Every failure is written down: a button that did nothing and left no trace is
                // what this one did on its first live press.
                PortalLog.Write($"Claude: התקנת הסקיל נכשלה — {ex.GetType().Name}: {ex.Message}");
                return Results.Conflict(new { error = ex.Message });
            }
        });

        api.MapDelete("/claude-skill", () =>
        {
            try
            {
                Core.Claude.ClaudeSkill.Remove();
                PortalLog.Write($"Claude: הסקיל {Core.Claude.ClaudeSkill.Name} הוסר.");
                return Results.Ok(SkillView(Core.Claude.ClaudeSkill.Check()));
            }
            catch (Exception ex) when (ex is InvalidOperationException or IOException or UnauthorizedAccessException)
            {
                return Results.Conflict(new { error = ex.Message });
            }
        });

        // Marks a case as a favourite, or unmarks it. Display only: nothing about updating
        // changes, so pinning a case to the top never starts or stops traffic to נט המשפט.
        api.MapPut("/cases/{storageKey}/favorite",
            async (string storageKey, HttpContext http, CaseStore cases) =>
            {
                var body = await http.Request.ReadFromJsonAsync<SetFavoriteRequest>();
                if (body is null) return Results.BadRequest(new { error = "גוף הבקשה אינו תקין." });

                if (!cases.SetFavorite(storageKey, body.Favorite))
                    return Results.NotFound(new { error = "התיק אינו ברשימת המעקב." });

                return Results.Ok(cases.Find(storageKey));
            });

        // Updates every case that is switched on, now.
        //
        // Separate from the startup setting on purpose: the setting describes what happens
        // on future launches, and says nothing about the button someone just pressed.
        api.MapPost("/cases/sync-all", (SyncJobs jobs) =>
        {
            // Said before trying, because the refusal below would otherwise be reported as
            // "no cases are switched on" — true of nothing, over a list of ten.
            if (jobs.CourtReachable?.Invoke() == false)
            {
                return Results.Ok(new
                {
                    started = false,
                    reason = jobs.CourtUnreachableReason?.Invoke()
                             ?? "הכרטיס החכם אינו בקורא. הכניסו אותו והזינו את הקוד כדי לסנכרן.",
                });
            }

            var job = jobs.StartStartupSync(force: true);

            return job is null
                ? Results.Ok(new { started = false, reason = "אין תיקים שהעדכון האוטומטי שלהם מופעל." })
                : Results.Ok(new { started = true, job.Id, total = job.Total });
        });

        // Links a case to its matter in the CRM, or clears the link.
        //
        // The id is typed in, because nothing here can derive it: a court case number says
        // nothing about which client's matter it belongs to, and the CRM is the only system
        // that knows. Kept here as a bare integer — the client, their ת.ז. and everything
        // else personal stay in the CRM and are never copied to this machine.
        api.MapPut("/cases/{storageKey}/crm-case-id",
            async (string storageKey, HttpContext http, CaseStore cases) =>
            {
                var body = await http.Request.ReadFromJsonAsync<SetCrmCaseIdRequest>();

                if (body?.CrmCaseId is < 0)
                    return Results.BadRequest(new { error = "מספר התיק ב‑CRM חייב להיות חיובי." });

                if (!cases.SetCrmCaseId(storageKey, body?.CrmCaseId))
                    return Results.NotFound(new { error = "התיק אינו ברשימת המעקב." });

                return Results.Ok(cases.Find(storageKey));
            });

        // Changes which identity a tracked case is opened under.
        api.MapPut("/cases/{storageKey}/identity",
            async (string storageKey, HttpContext http, CaseStore cases) =>
            {
                var body = await http.Request.ReadFromJsonAsync<SetIdentityRequest>();

                if (!cases.SetPortalIdentity(storageKey, body?.PortalIdentity, body?.PortalIdentityLabel))
                    return Results.NotFound(new { error = "התיק אינו ברשימת המעקב." });

                PortalLog.Write(
                    $"מעקב: תיק {storageKey} סומן בזהות " +
                    (body?.PortalIdentityLabel ?? body?.PortalIdentity ?? "— (ללא)"));

                return Results.Ok(cases.Find(storageKey));
            });

        // Everything the application holds about a case, in the shape a motion is drafted
        // from. Reads from disk only: this is a formatting of what is already collected,
        // not a reason to reach נט המשפט.
        api.MapGet("/cases/{storageKey}/export/motion",
            (string storageKey, CaseStore cases, Settings settings) =>
            {
                var tracked = cases.Find(storageKey);
                if (tracked is null) return Results.NotFound(new { error = "התיק אינו ברשימת המעקב." });

                var snapshot = CaseArchive.LoadSnapshot(storageKey);
                var portal = PortalStore.Load();
                var key = PortalCaseCollector.CoreNumber(tracked.Display);

                var text = MotionTemplate.Build(new MotionExportInput
                {
                    CaseDisplay = tracked.Display,
                    Portal = portal.Cases.FirstOrDefault(c =>
                        PortalCaseCollector.CoreNumber(c.CaseNumber) == key),
                    Detail = portal.CaseDetails.GetValueOrDefault(key),
                    Decisions = snapshot?.Decisions ?? [],
                    Processes = snapshot?.Processes ?? [],
                    Protocols = snapshot?.Protocols ?? [],
                    LawyerName = settings.LawyerName,
                    LawyerLicence = settings.LawyerLicence,
                    LawyerAddress = settings.LawyerAddress,
                    LawyerPhone = settings.LawyerPhone,
                    LawyerFax = settings.LawyerFax,
                    Today = DateTimeOffset.Now,
                });

                // text/plain with an explicit charset: the whole payload is Hebrew, and a
                // client left to guess the encoding renders it as mojibake.
                return Results.Text(text, "text/plain", System.Text.Encoding.UTF8);
            });

        api.MapDelete("/cases/{storageKey}", (string storageKey, CaseStore cases) =>
        {
            if (!cases.Remove(storageKey)) return Results.NotFound();

            // Otherwise a case removed and added back would announce its whole contents as
            // new, because the record of having seen them outlived the case itself.
            CaseChangeLog.Forget(storageKey);
            return Results.NoContent();
        });

        // Everything in the case, from both sources, in one order.
        //
        // The merge happens here rather than in the client for one reason: its rules are
        // the part that can be wrong. Which column a date was read from, when two entries
        // are the same entry, what happens to a row nothing could date — those are
        // decisions about a court file, and they belong somewhere they can be tested rather
        // than spread across a screen.
        api.MapGet("/cases/{storageKey}/timeline", (string storageKey, CaseStore cases) =>
        {
            var tracked = cases.Find(storageKey);
            if (tracked is null) return Results.NotFound(new { error = "התיק אינו ברשימת המעקב." });

            var portal = PortalStore.Load();
            var key = PortalCaseCollector.CoreNumber(tracked.Display);

            return Results.Ok(CaseTimeline.Build(
                tracked.Display,
                CaseArchive.LoadSnapshot(storageKey),
                portal.CaseDetails.GetValueOrDefault(key),
                CaseArchive.Load(storageKey, tracked.Display)));
        });

        // What has arrived since the lawyer last said they had read it.
        //
        // Read entirely from disk — this never reaches נט המשפט. The syncs record what they
        // brought in as they finish; this only collects and orders it.
        api.MapGet("/whats-new", (CaseStore cases) =>
        {
            var acknowledgedAt = WhatsNewStore.Load().AcknowledgedAt;
            var portal = PortalStore.Load();
            var items = new List<WhatsNewItem>();
            var everSeen = false;

            foreach (var tracked in cases.All)
            {
                var changes = CaseChangeLog.Load(tracked.StorageKey);
                if (changes.BaselineAt is not null) everSeen = true;

                var entry = portal.Cases.FirstOrDefault(c =>
                    PortalCaseCollector.CoreNumber(c.CaseNumber)
                    == PortalCaseCollector.CoreNumber(tracked.Display));

                items.AddRange(changes.Recent
                    .Where(c => acknowledgedAt is null || c.FirstSeenAt > acknowledgedAt)
                    .Select(c => new WhatsNewItem(
                        c.Id, c.Kind, c.KindLabel, c.Title, c.Date, c.Source, c.FirstSeenAt,
                        tracked.StorageKey,
                        tracked.Display,
                        // Whatever the lawyer would recognise it by. The API has no field
                        // for a case name at all, so without these it is a bare number.
                        tracked.Nickname ?? entry?.CaseName)));
            }

            return Results.Ok(new
            {
                acknowledgedAt,
                // Tells an empty panel which empty it is. "Nothing new since Tuesday" and
                // "nothing has ever been synced" look identical as a count of zero, and
                // only the first one means the case files are quiet.
                everSynced = everSeen,
                count = items.Count,
                items = items.OrderByDescending(i => i.FirstSeenAt).Take(30),
            });
        });

        // Marks everything currently listed as read. Explicit, because a panel that cleared
        // itself on a timer would hide a decision from anyone who was interrupted.
        api.MapPost("/whats-new/ack", () =>
        {
            var at = DateTimeOffset.Now;
            WhatsNewStore.Acknowledge(at);
            return Results.Ok(new { acknowledgedAt = at });
        });

        api.MapGet("/cases/{storageKey}/decisions", (string storageKey, CaseStore cases, Func<NetHamishpatClient> client) =>
            ListEndpoint(storageKey, cases, client, (c, key, ct) => c.GetDecisionsAsync(key, ct)));

        api.MapGet("/cases/{storageKey}/processes", (string storageKey, CaseStore cases, Func<NetHamishpatClient> client) =>
            ListEndpoint(storageKey, cases, client, (c, key, ct) => c.GetProcessEntitiesAsync(key, ct)));

        api.MapGet("/cases/{storageKey}/protocols", (string storageKey, CaseStore cases, Func<NetHamishpatClient> client) =>
            ListEndpoint(storageKey, cases, client, (c, key, ct) => c.GetProtocolsAsync(key, ct)));

        // Hearings for the calendar.
        //
        // The real source is MeetingSI.GetSittingsByCaseID, which is locked. Rather than
        // returning 423 and leaving the calendar blank, this derives what it can from the
        // protocols — a protocol exists because a hearing sat, so this yields real past
        // hearings — and reports which source it used. The UI states the difference; a
        // calendar that silently showed an empty future would read as "nothing scheduled".
        api.MapGet("/cases/{storageKey}/hearings",
            async (string storageKey, CaseStore cases, Func<NetHamishpatClient> client) =>
            {
                var tracked = cases.Find(storageKey);
                if (tracked is null) return Results.NotFound(new { error = "התיק אינו ברשימת המעקב." });

                var key = CaseStore.ToCaseKey(tracked);
                if (key is null) return Results.BadRequest(new { error = "פרטי התיק השמורים אינם שלמים." });

                try
                {
                    var protocols = await client().GetProtocolsAsync(key);
                    var hearings = protocols.Items
                        .Where(p => p.SignedAt is not null)
                        .Select(p => Hearing.FromProtocol(p, storageKey))
                        .OrderBy(h => h.StartsAt)
                        .ToList();

                    return Results.Ok(new
                    {
                        items = hearings,
                        source = "protocol",
                        // Said once, here, so every view can render the same caveat without
                        // each one inventing its own wording.
                        sourceNote =
                            "הדיונים נגזרים מהפרוטוקולים בתיק, ולכן מוצגים רק דיונים שכבר " +
                            "התקיימו ותועדו. דיונים עתידיים אינם זמינים דרך הממשק כרגע.",
                        complete = false,
                    });
                }
                catch (Exception ex)
                {
                    return Failure(ex);
                }
            });

        // The four locked services answer here with 423, not 501: the endpoint exists and
        // will work, it is just not currently permitted. One status code for the SPA to
        // branch on when rendering the "טרם זמין" panel.
        foreach (var (route, operation) in new[]
                 {
                     ("pleas", Operations.GetPleaList),
                     ("submissions", Operations.GetCaseSubmission),
                     ("sittings", Operations.GetSittingsByCaseId),
                 })
        {
            api.MapGet($"/cases/{{storageKey}}/{route}", () => Results.Json(
                new
                {
                    locked = true,
                    operation.Service,
                    operation = operation.Name,
                    reason = "השירות דוחה כל בקשה בשגיאה 2627 ‏(הXML לא חוקי), ללא קשר למבנה שנשלח.",
                },
                statusCode: StatusCodes.Status423Locked));
        }
    }

    private static void MapDocuments(RouteGroupBuilder api)
    {
        // Says whether a document can be shown instantly, without asking the UI to wait
        // 70 seconds to find out.
        api.MapGet("/documents/{documentId:long}/status", (long documentId) =>
            Results.Ok(new
            {
                local = CaseArchive.TryFindDocument(documentId, out _, out var name),
                fileName = name,
            }));

        api.MapGet("/documents/{documentId:long}/content",
            async (long documentId, HttpContext http, Func<NetHamishpatClient> client) =>
            {
                // Local copy first. Fetching from נט המשפט costs about 70 seconds, and a
                // document already synced to disk is byte-identical — there is nothing to
                // gain by asking again, and a blank viewer for over a minute to lose.
                if (CaseArchive.TryFindDocument(documentId, out var localPath, out var localName))
                {
                    var localExtension = Path.GetExtension(localName);
                    return Results.File(
                        localPath,
                        DocumentServing.PrepareForViewer(http.Response, localExtension, $"{documentId}{localExtension}"),
                        enableRangeProcessing: true);
                }

                try
                {
                    var buffer = new MemoryStream();
                    var meta = await client().DownloadDocumentAsync(
                        documentId, buffer, includeAttachments: false, http.RequestAborted);

                    buffer.Position = 0;
                    return Results.Stream(
                        buffer,
                        DocumentServing.PrepareForViewer(http.Response, meta.Extension, meta.SafeFileName),
                        enableRangeProcessing: true);
                }
                catch (Exception ex)
                {
                    return Failure(ex);
                }
            });
    }

    /// <summary>
    /// A document's attachment (נספח), from the case's archive.
    /// </summary>
    /// <remarks>
    /// Disk only. Attachments are collected by the sync; asking נט המשפט for one from here
    /// would put a viewer in front of the Bridge service that the request goes through,
    /// and that service fails often enough that the wait would usually end in an error.
    /// </remarks>
    private static void MapAttachments(RouteGroupBuilder api)
    {
        api.MapGet("/cases/{storageKey}/documents/{documentId:long}/attachments/{number:int}/content",
            (string storageKey, long documentId, int number, HttpContext http) =>
            {
                if (!CaseArchive.TryFindAttachment(storageKey, documentId, number, out var path, out var name))
                    return Results.NotFound(new { error = "הנספח אינו שמור במחשב. הוא יורד בסנכרון התיק." });

                var extension = Path.GetExtension(name);
                return Results.File(
                    path,
                    DocumentServing.PrepareForViewer(http.Response, extension, $"{documentId}-{number}{extension}"),
                    enableRangeProcessing: true);
            });
    }

    /// <summary>
    /// The document a portal row points at: fetch it once, then serve it from disk.
    /// </summary>
    /// <remarks>
    /// The key is the row's own document postback — "83878714&amp;515489919" for a plea, a
    /// bare id for a motion — and it travels as a query parameter rather than in the path
    /// because it can contain an ampersand.
    ///
    /// Fetching is never implicit. A document is pulled from נט המשפט only when the lawyer
    /// asks for that document: the portal rate-limits, the route costs a full navigation,
    /// and storing court documents on a machine is a decision about privileged material
    /// rather than a default (see docs/PRIVACY.md).
    /// </remarks>
    private static void MapPortalDocuments(RouteGroupBuilder api)
    {
        api.MapGet("/portal/documents/status",
            (string storageKey, string key, CaseStore cases, SyncJobs jobs) =>
            {
                var tracked = cases.Find(storageKey);
                if (tracked is null) return Results.NotFound(new { error = "התיק אינו ברשימת המעקב." });

                var local = CaseArchive.TryFindPortalDocument(storageKey, key, out _, out var entry);

                // The last failure is carried too. A button offered again with nothing to
                // explain the previous attempt invites the same wait and the same result.
                var manifest = CaseArchive.Load(storageKey, tracked.Display);
                var record = manifest.PortalDocuments.FirstOrDefault(d => d.Key == key);

                return Results.Ok(new
                {
                    local,
                    fileName = entry?.FileName,
                    pages = entry?.Pages ?? 0,
                    sizeBytes = entry?.SizeBytes ?? 0,
                    downloadedAt = entry?.DownloadedAt,
                    lastError = record?.LastError,
                    activeJobId = jobs.ActiveForDocument(storageKey, key)?.Id,
                });
            });

        api.MapPost("/portal/documents/fetch",
            (string storageKey, string key, string folder, string target, string argument,
             string? title, CaseStore cases, SyncJobs jobs) =>
            {
                var tracked = cases.Find(storageKey);
                if (tracked is null) return Results.NotFound(new { error = "התיק אינו ברשימת המעקב." });

                if (!Enum.TryParse<PortalCaseCollector.Folder>(folder, ignoreCase: true, out var which))
                    return Results.BadRequest(new { error = "מסך לא מוכר." });

                // The postback comes from the row the server itself collected, so it is
                // checked against what that screen is allowed to do rather than trusted.
                // A target naming anything but the document button is refused: this route
                // must never become a way to press an arbitrary control on a live court
                // system.
                if (target != DocumentButton && !IsListedAttachment(tracked, which, target, argument))
                    return Results.BadRequest(new { error = "פעולה זו פותחת מסמכים בלבד." });

                var job = jobs.StartDocumentFetch(
                    storageKey, tracked.Display, tracked.Display, which,
                    new PortalPostback(target, argument), key, title);

                return Results.Accepted($"/api/jobs/{job.Id}", job);
            });

        api.MapGet("/portal/documents/content", (string storageKey, string key) =>
        {
            if (!CaseArchive.TryFindPortalDocument(storageKey, key, out var path, out var entry))
                return Results.NotFound(new { error = "המסמך טרם הורד." });

            // inline, so the viewer shows it rather than the browser saving it.
            return Results.File(path, "application/pdf", enableRangeProcessing: true,
                fileDownloadName: null);
        });
    }

    /// <summary>
    /// The only control this application will press on a portal folder screen.
    ///
    /// An allow-list of one. The rows also carry buttons for viewing history, parties and
    /// details, and a route that took whatever target it was handed would be a way to press
    /// any control the page happens to render — on a live court system, unattended.
    /// </summary>
    private const string DocumentButton = "_ctl0:btnDocument";

    /// <summary>
    /// Whether this is an attachment button the case's own folder screen offered.
    /// </summary>
    /// <remarks>
    /// The one widening of the allow-list above, and as narrow as it can be made: the motions
    /// screen's attachment button, with an argument found on an attachment of a row this
    /// application itself read from this case. A client that names the control is not
    /// believed; the stored screen is.
    /// </remarks>
    internal static bool IsListedAttachment(
        TrackedCase tracked, PortalCaseCollector.Folder folder, string target, string argument)
    {
        if (!PortalAttachments.IsDocumentButton(folder, target)) return false;

        var snapshot = PortalStore.Load();
        if (!snapshot.CaseDetails.TryGetValue(PortalCaseCollector.CoreNumber(tracked.Display), out var detail))
            return false;

        var table = folder switch
        {
            PortalCaseCollector.Folder.Pleas => detail.Pleas,
            PortalCaseCollector.Folder.Motions => detail.Motions,
            PortalCaseCollector.Folder.Protocols => detail.Protocols,
            _ => null,
        };

        return table?.Rows.Any(r => r.Attachments?.Any(a =>
            a.Open is { } open && open.Target == target && open.Argument == argument) == true) == true;
    }

    /// <summary>
    /// The stored name of an identity, when it happens to be the one that is pinned.
    ///
    /// Only the pinned identity's name is known without asking נט המשפט. A case listed
    /// under another one keeps its value and gets its name the next time the identities are
    /// read — a number is enough to open the case with, which is what it is for.
    /// </summary>
    private static string? IdentityLabel(string? identity)
    {
        if (identity is null) return null;
        var settings = Settings.Load();
        return settings.PortalIdentity == identity ? settings.PortalIdentityLabel : null;
    }


    /// <summary>
    /// Reaches נט המשפט's home page and reads the identity picker, waiting for the card.
    /// </summary>
    /// <remarks>
    /// The first navigation of a fresh browser profile is what triggers the client
    /// certificate handshake, and that raises the card's PIN prompt — a human action which
    /// takes as long as it takes. The navigation returns before anyone has answered it, on
    /// a page that is not the signed-in home page, so a single read finds no picker and
    /// reports that נט המשפט has changed its layout. It has not. Nobody has typed the code
    /// yet.
    ///
    /// That is why this retries rather than failing on the first look, and it is the whole
    /// difference between a first run that finishes and one that stops on the screen whose
    /// only job is to fetch the cases.
    ///
    /// Every attempt is recorded — where the browser actually landed, what the engine says
    /// about the certificate exchange, and why the read failed. It used to fail here
    /// without writing a single line, which left a red box on screen and an empty log.
    /// </remarks>
    private static async Task<PortalIdentityList> ReadIdentitiesAsync(
        IPortalBrowser portal, CancellationToken cancellationToken)
    {
        // Long enough for someone to find the card reader and type a code, and bounded so
        // that a genuinely changed page is still reported rather than waited on forever.
        const int attempts = 15;
        var wait = TimeSpan.FromSeconds(6);

        PortalIdentityList last = new() { Problem = "דף הבית של נט המשפט לא נקרא." };

        for (var attempt = 1; attempt <= attempts; attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var home = await portal.NavigateAsync(portal.ApplicationRoot + "HomePage.aspx", cancellationToken);

            PortalLog.Write(
                $"זהויות: ניסיון {attempt}/{attempts} — {home.Url} " +
                $"(\"{home.Title}\"), HTTP {home.HttpStatus}" +
                (home.Blocked ? ", נחסם" : string.Empty) +
                (home.ErrorStatus is not null ? $", {home.ErrorStatus}" : string.Empty) +
                $". {portal.Diagnostics}");

            if (home.HttpStatus == 200)
            {
                last = await new PortalIdentities(portal).ReadAsync(cancellationToken);
                if (last.Problem is null) return last;
            }
            else
            {
                last = new PortalIdentityList
                {
                    Problem = $"דף הבית של נט המשפט לא נטען " +
                              $"({home.ErrorStatus ?? home.HttpStatus.ToString()}).",
                };
            }

            PortalLog.Write($"זהויות: ניסיון {attempt} לא הצליח — {last.Problem}");

            if (attempt < attempts)
                await Task.Delay(wait, cancellationToken);
        }

        return new PortalIdentityList
        {
            // Names the likeliest cause rather than only the symptom. "The page changed" is
            // what the reader saw; "the code was not entered" is what usually happened.
            Problem =
                $"{last.Problem} ניסינו {attempts} פעמים במשך כדקה וחצי. " +
                (portal.SignInRequired
                    ? "הכניסה לנט המשפט פגה — היכנסו מחדש בהזדהות לאומית ונסו שוב."
                    : "אם חלון קוד הכרטיס נפתח ולא הוזן — הזינו אותו ונסו שוב."),
        };
    }

    private static void MapPortal(RouteGroupBuilder api)
    {
        MapPortalDocuments(api);

        // The identities this card can act as. Read live, because the list is the portal's
        // and it is short — but it costs a navigation, so the screen asks for it when the
        // lawyer opens the picker rather than on every render.
        api.MapPost("/portal/identities", async (HttpContext http, AhabalHost host, SyncJobs jobs) =>
        {
            var portal = await host.EnsurePortalAsync();

            if (portal is null)
            {
                return Results.Json(
                    new { error = host.PortalUnavailableReason },
                    statusCode: StatusCodes.Status503ServiceUnavailable);
            }

            // Reading the picker navigates to the home page, and a sync walking a case at the
            // same moment would be navigated out from under. See SyncJobs.EnterExclusivePortalAsync.
            await using var exclusive = await jobs.EnterExclusivePortalAsync(http.RequestAborted);

            var list = await ReadIdentitiesAsync(portal, http.RequestAborted);

            // Kept, so every screen that needs to name an identity can do it from disk
            // rather than paying a navigation and possibly a PIN to draw a dropdown.
            if (list.Problem is null)
            {
                var snapshot = PortalStore.Load();
                snapshot.Identities = [.. list.Identities];
                snapshot.IdentitiesCollectedAt = list.CollectedAt;
                PortalStore.Save(snapshot);
            }

            return list.Problem is not null
                ? Results.Json(new { error = list.Problem }, statusCode: StatusCodes.Status502BadGateway)
                : Results.Ok(new { list.Identities, list.Selected, list.CollectedAt });
        });

        // Adds every case נט המשפט lists to the tracked set.
        //
        // The API has no case search — every operation is keyed by a case number you
        // already know — so the tracked list has always been something typed in by hand.
        // The portal's own list is the one place that knows which cases exist, and it is
        // already on disk after a collection.
        api.MapPost("/portal/track-all", (CaseStore cases, SyncJobs jobs) =>
        {
            var snapshot = PortalStore.Load();

            if (snapshot.Cases.Count == 0)
            {
                return Results.BadRequest(new
                {
                    error = "רשימת התיקים מנט המשפט טרם נאספה. סנכרנו תיק אחד תחילה, " +
                            "או ודאו שאיסוף מנט המשפט מופעל בהגדרות.",
                });
            }

            var added = new List<string>();
            var addedKeys = new HashSet<string>();
            var skipped = new List<string>();

            foreach (var portalCase in snapshot.Cases)
            {
                var number = PortalCaseCollector.CoreNumber(portalCase.CaseNumber);

                // A number the application cannot key by is not silently dropped: the
                // portal prints the case type into the same field, and a format nobody has
                // seen before should be reported rather than guessed at.
                if (!CaseKey.TryParseNew(number, out var key, out _) || key is null)
                {
                    skipped.Add(portalCase.CaseNumber);
                    continue;
                }

                var existing = cases.Find(key.StorageKey);

                // Stamped with the identity it was listed under. A case is in exactly one
                // identity's list, and that is the only identity it can be opened as.
                cases.Add(key, identity: portalCase.Identity, identityLabel: IdentityLabel(portalCase.Identity));

                if (existing is null)
                {
                    added.Add(key.Display);
                    addedKeys.Add(key.StorageKey);
                }
            }

            // More than twenty at once: the newest keep automatic updating, the rest wait for a
            // press. See CaseStore.KeepSyncToNewest.
            var syncOff = cases.KeepSyncToNewest(addedKeys).Select(c => c.Display).ToList();

            PortalLog.Write(
                $"מעקב: נוספו {added.Count} תיקים מרשימת נט המשפט" +
                (skipped.Count > 0 ? $"; {skipped.Count} לא זוהו: {string.Join(" · ", skipped)}" : ""));

            // The sweep rather than a sync each: twenty cases added at once would be twenty
            // jobs queued on one card, each of them something the user appears to be
            // waiting for. The sweep does the same work at a pace the portal tolerates and
            // stands aside for anything actually asked for.
            if (added.Count > 0) jobs.StartBackgroundSweep();

            if (syncOff.Count > 0)
            {
                PortalLog.Write($"מעקב: {syncOff.Count} מהתיקים שנוספו נשארו בלי עדכון אוטומטי — מעבר ל‑{CaseStore.DefaultSyncLimit} החדשים.");
            }

            return Results.Ok(new { added, skipped, syncOff, total = cases.All.Count });
        });

        // Collects the case list of every identity the card carries, in one pass.
        //
        // The single-identity collection can only ever see one list, so a lawyer with three
        // identities had to pin each one and sync again to discover the rest — and the
        // stored list is scoped per identity precisely so that the three can coexist.
        api.MapPost("/portal/collect-all-identities",
            async (HttpContext http, AhabalHost host, CaseStore cases, SyncJobs jobs) =>
            {
                // Both PIN prompts first, one after the other.
                //
                // The scan below runs for a minute and a half, and it used to sit *between*
                // the two: the card prompt for the interface came up at once, the scan then
                // reported itself finished, and only after that did the site's prompt
                // appear — with nothing on screen to explain it. Whatever the scan needs is
                // asked for before it starts.
                //
                // And with no card in the reader, nothing is asked for at all: the scan would
                // only meet Windows' own "insert your card" prompt halfway through.
                if (host.CardMissingReason() is { } missing) return CardMissing(missing);

                await host.WarmCardAsync(cancellationToken: http.RequestAborted);

                // The whole scan holds the portal, after the PIN prompts and not before them. It
                // switches identity once per identity and reads each list in between; a sync
                // running beside it — seen live on 13.9 — switched the identity under it, the scan
                // could not select the next identity, and the sync saved an empty list.
                await using var exclusive = await jobs.EnterExclusivePortalAsync(http.RequestAborted);

                // Started on demand rather than assumed: the browser used to come up once
                // at launch, so a certificate chosen afterwards had no effect until the
                // application was restarted, and nothing said so.
                var portal = await host.EnsurePortalAsync();

                if (portal is null)
                {
                    return Results.Json(
                        new { error = host.PortalUnavailableReason },
                        statusCode: StatusCodes.Status503ServiceUnavailable);
                }

                var list = await ReadIdentitiesAsync(portal, http.RequestAborted);

                if (list.Problem is not null)
                {
                    // Recorded as well as returned. This route is the first run's one job,
                    // and it used to end in a red box with an empty log behind it.
                    PortalLog.Write($"כל הזהויות: נעצר לפני האיסוף — {list.Problem}");

                    return Results.Json(
                        new { error = list.Problem }, statusCode: StatusCodes.Status502BadGateway);
                }

                var snapshot = PortalStore.Load();
                var report = new List<object>();
                var added = new List<string>();
                var addedKeys = new HashSet<string>();

                foreach (var identity in list.Identities)
                {
                    http.RequestAborted.ThrowIfCancellationRequested();

                    var collector = new PortalCollector(portal) { Identity = identity.Value };
                    var result = await collector.CollectMyCasesAsync(http.RequestAborted);

                    // Scoped to this identity, so the previous one's list is untouched.
                    var outcome = PortalStore.MergeCases(snapshot, result, identity.Value);

                    var hearings = await collector.CollectMyHearingsAsync(http.RequestAborted);
                    PortalStore.MergeHearings(snapshot, hearings, identity.Value);

                    var forThis = 0;

                    foreach (var portalCase in result.Rows
                                 .Select(r => PortalMapper.ToCase(r, result.CollectedAt))
                                 .OfType<PortalCase>())
                    {
                        var number = PortalCaseCollector.CoreNumber(portalCase.CaseNumber);
                        if (!CaseKey.TryParseNew(number, out var key, out _) || key is null) continue;

                        var existing = cases.Find(key.StorageKey);
                        cases.Add(key, identity: identity.Value, identityLabel: identity.Label);

                        if (existing is null)
                        {
                            added.Add(key.Display);
                            addedKeys.Add(key.StorageKey);
                            forThis++;
                        }
                    }

                    report.Add(new
                    {
                        identity.Value,
                        identity.Label,
                        outcome = outcome.ToString(),
                        listed = result.Rows.Count,
                        added = forThis,
                        problem = result.Problem,
                    });

                    PortalLog.Write(
                        $"כל הזהויות: {identity.Label} — {result.Rows.Count} תיקים, {forThis} חדשים" +
                        (result.Problem is not null ? $"; {result.Problem}" : ""));
                }

                PortalStore.Save(snapshot);

                // Across every identity at once, so "the newest twenty" means the practice's newest
                // and not each identity's.
                var syncOff = cases.KeepSyncToNewest(addedKeys).Select(c => c.Display).ToList();

                if (syncOff.Count > 0)
                {
                    PortalLog.Write($"כל הזהויות: {syncOff.Count} מהתיקים שנוספו נשארו בלי עדכון אוטומטי — מעבר ל‑{CaseStore.DefaultSyncLimit} החדשים.");
                }

                if (added.Count > 0) jobs.StartBackgroundSweep();

                return Results.Ok(new { identities = report, added, syncOff, total = cases.All.Count });
            });

        api.MapGet("/portal/status", (AhabalHost host) => Results.Ok(new
        {
            available = host.Portal?.IsReady ?? false,
            reason = host.Portal is { IsReady: true } ? null : host.PortalUnavailableReason,
        }));

        // What has already been collected, served from disk.
        //
        // Separate from the collection endpoints on purpose: reading the stored snapshot
        // must never touch נט המשפט. The portal rate-limits, and a screen that collected
        // on every render would trip it and then look like a portal that had broken.
        api.MapGet("/portal/snapshot", (AhabalHost host) =>
        {
            // Demo mode has no card and never touches the portal, but every screen still
            // has to be usable — that is the whole point of it. Without this the hearings
            // panel would be the one blank spot in an otherwise complete demo.
            if (host.UseFixtures && host.FixtureDirectory is { } fixtures)
            {
                var fixture = Path.Combine(fixtures, "PortalSnapshot.demo.json");
                if (File.Exists(fixture))
                    return Results.Content(File.ReadAllText(fixture), "application/json");
            }

            var snapshot = PortalStore.Load();

            return Results.Ok(new
            {
                hasData = snapshot.HasData,
                // The notice is why the data on screen may not be current. It is part of
                // the payload rather than an error, because there is data to show — it is
                // simply older than this moment.
                notice = snapshot.Notice,
                casesCollectedAt = snapshot.CasesCollectedAt,
                hearingsCollectedAt = snapshot.HearingsCollectedAt,
                cases = snapshot.Cases,
                // Both collections that hold hearings, not just the account-wide one. A
                // case belonging to an identity other than the pinned one is absent from
                // that list entirely, so the calendar was missing hearings the case file
                // itself was drawing. See PortalStore.AllHearings.
                hearings = PortalStore.AllHearings(snapshot),
                // Keyed by bare case number, which is how the client looks one up.
                caseDetails = snapshot.CaseDetails,
                // The identities this card can act as, as last listed. Read-only here:
                // refreshing them is an explicit action, because it reaches נט המשפט.
                identities = snapshot.Identities,
                identitiesCollectedAt = snapshot.IdentitiesCollectedAt,
                // Stated by the server rather than assumed by the client: everything in
                // this payload was read off a web page, not returned by the API, and the
                // UI has to be able to say so.
                source = "portal",
            });
        });

        // The three things the SOAP API has no operation for at all.
        foreach (var (route, label) in new[]
                 {
                     ("my-cases", "התיקים שלי"),
                     ("my-hearings", "הדיונים שלי"),
                     ("judge-hearings", "דיונים לשופט"),
                 })
        {
            api.MapPost($"/portal/{route}", async (HttpContext http, AhabalHost host) =>
            {
                // Started on demand rather than assumed: the browser used to come up once
                // at launch, so a certificate chosen afterwards had no effect until the
                // application was restarted, and nothing said so.
                var portal = await host.EnsurePortalAsync();

                if (portal is null)
                {
                    return Results.Json(
                        new { error = host.PortalUnavailableReason },
                        statusCode: StatusCodes.Status503ServiceUnavailable);
                }

                var collector = new PortalCollector(portal);

                var result = route switch
                {
                    "my-cases" => await collector.CollectMyCasesAsync(http.RequestAborted),
                    "my-hearings" => await collector.CollectMyHearingsAsync(http.RequestAborted),
                    _ => await collector.CollectJudgeHearingsAsync(http.RequestAborted),
                };

                // A failed read is reported as a failure, never as an empty list. Zero rows
                // because a page would not load must never read as "you have no hearings".
                return result.Success
                    ? Results.Ok(result)
                    : Results.Json(result, statusCode: StatusCodes.Status502BadGateway);
            });
        }

        // Navigates and reports the page's structure without interpreting it.
        //
        // Deliberately a discovery tool rather than a feature. The portal is ASP.NET
        // WebForms rendering ag-Grid, and extraction written against a page nobody has
        // looked at is guesswork — the browser extension that reads these same grids
        // carries fallbacks at every step for exactly that reason. This reports the grids,
        // headers, row counts and postback targets that are really on the page, so the
        // parsing built next is written against observed shape.
        api.MapPost("/portal/describe", async (HttpContext http, AhabalHost host) =>
        {
            var portal = await host.EnsurePortalAsync();

            if (portal is null)
            {
                return Results.Json(
                    new { error = host.PortalUnavailableReason },
                    statusCode: StatusCodes.Status503ServiceUnavailable);
            }

            var body = await http.Request.ReadFromJsonAsync<PortalProbeRequest>();
            if (string.IsNullOrWhiteSpace(body?.Path))
            {
                return Results.BadRequest(new { error = "נדרש נתיב." });
            }

            // Only this host. The browser holds the lawyer's certificate, and it must not
            // be pointable at an arbitrary address by anything that reaches this endpoint.
            // The browser's own host — the card's, or the SSO host a national-identity session
            // lives on — and never one the request names.
            var origin = new Uri(portal.ApplicationRoot).GetLeftPart(UriPartial.Authority);
            var url = $"{origin}{(body.Path.StartsWith('/') ? body.Path : "/" + body.Path)}";

            try
            {
                var page = await portal.NavigateAsync(url, http.RequestAborted);
                var description = await portal.DescribeAsync(http.RequestAborted);

                return Results.Ok(new
                {
                    page.Url,
                    page.HttpStatus,
                    page.Blocked,
                    page.Title,
                    description = System.Text.Json.JsonDocument.Parse(description).RootElement,
                });
            }
            catch (Exception ex)
            {
                return Results.Json(
                    new { error = ex.Message },
                    statusCode: StatusCodes.Status502BadGateway);
            }
        });
    }

    private sealed record PortalProbeRequest(string? Path);

    private static void MapArchive(RouteGroupBuilder api)
    {
        // Everything the case screen needs, straight off the disk.
        //
        // This is what makes the application feel instant. Asking נט המשפט for the three
        // lists costs about 75 seconds; the snapshot answers in milliseconds and the
        // refresh runs behind it. The response carries syncedAt so the UI can always say
        // how old what it is showing actually is, rather than implying it is live.
        api.MapGet("/cases/{storageKey}/snapshot", (string storageKey, CaseStore cases, SyncJobs jobs) =>
        {
            var tracked = cases.Find(storageKey);
            if (tracked is null) return Results.NotFound(new { error = "התיק אינו ברשימת המעקב." });

            var snapshot = CaseArchive.LoadSnapshot(storageKey);
            var active = jobs.ActiveFor(storageKey);

            return Results.Ok(new
            {
                caseDisplay = tracked.Display,
                hasData = snapshot?.HasData ?? false,
                syncedAt = snapshot?.SyncedAt,
                decisions = snapshot?.Decisions ?? [],
                processes = snapshot?.Processes ?? [],
                protocols = snapshot?.Protocols ?? [],
                // So the screen can show a sync already in flight rather than starting a
                // second one when the user navigates back into the case.
                activeJobId = active?.Id,
                // Whether opening this case should start an update by itself. Off means the
                // lawyer has switched automatic updating off for it, and the screen offers
                // the update as a button instead of starting one unasked.
                syncEnabled = tracked.SyncEnabled,
                // Why the three API-fed tabs are empty, when the reason is that נט המשפט
                // will not serve this case through ממשק בתי תוכנה at all. Without it they
                // say the case has never been synced, which reads as "wait" for something
                // that is never going to arrive.
                apiProblem = CaseArchive.Load(storageKey, tracked.Display).ApiProblem,
                // How many of the documents the lists name are on this machine. The lists
                // landing is not the case being here: the files behind them come down after,
                // and a strip that said "מעודכן" over a case with none of them was wrong.
                documents = jobs.Coverage([tracked]).GetValueOrDefault(storageKey),
            });
        });

        // State of the local copy. Cheap and offline — safe to call on every page load.
        api.MapGet("/cases/{storageKey}/archive", (string storageKey, CaseStore cases) =>
        {
            var tracked = cases.Find(storageKey);
            if (tracked is null) return Results.NotFound(new { error = "התיק אינו ברשימת המעקב." });

            var manifest = CaseArchive.Load(storageKey, tracked.Display);
            return Results.Ok(new
            {
                manifest.LastSyncedAt,
                manifest.DownloadedCount,
                manifest.FailedCount,
                sizeBytes = CaseArchive.SizeOnDisk(storageKey),
                folder = CaseArchive.DirectoryFor(storageKey),
                documents = manifest.Documents.OrderByDescending(d => d.DownloadedAt),
            });
        });

        // Starts a background sync. Returns immediately: a case with twenty documents
        // takes twenty minutes, which no HTTP request should be holding open.
        // priority=true: this case before every other, its documents and attachments included.
        api.MapPost("/cases/{storageKey}/sync", (string storageKey, bool? force, bool? priority, SyncJobs jobs) =>
            Results.Accepted($"/api/jobs/{storageKey}",
                priority == true ? jobs.StartPriority(storageKey) : jobs.Start(storageKey, force ?? false)));

        api.MapGet("/jobs/{jobId}", (string jobId, SyncJobs jobs) =>
        {
            var job = jobs.Get(jobId);
            return job is null ? Results.NotFound() : Results.Ok(job);
        });

        api.MapGet("/jobs", (SyncJobs jobs) => Results.Ok(jobs.All));

        // Everything the one status strip shows, in one answer. See SyncJobs.Snapshot for
        // why it is one and not three.
        api.MapGet("/sync/status", (SyncJobs jobs) => Results.Ok(jobs.Snapshot()));

        // Cancelling keeps whatever has already been downloaded.
        api.MapPost("/jobs/{jobId}/cancel", (string jobId, SyncJobs jobs) =>
            jobs.Cancel(jobId) ? Results.Ok(new { cancelled = true }) : Results.NotFound());

        api.MapDelete("/cases/{storageKey}/archive", (string storageKey) =>
        {
            CaseArchive.Delete(storageKey);
            return Results.NoContent();
        });

        // Opens the folder in Explorer. The whole point of an archive is that the files
        // are usable outside this application.
        //
        // The documents folder itself rather than the case's folder above it: that one holds
        // the encrypted manifest and snapshot, which are not what anyone opened it to see.
        api.MapPost("/cases/{storageKey}/archive/open", (string storageKey) =>
        {
            var folder = CaseArchive.OpenableFolderFor(storageKey);
            if (folder is null) return Results.NotFound(new { error = "טרם נשמרו במחשב קבצים של התיק הזה." });

            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
            {
                FileName = folder,
                UseShellExecute = true,
            });
            return Results.Ok(new { folder });
        });
    }

    private static void MapSubmissions(RouteGroupBuilder api)
    {
        api.MapGet("/submissions/drafts", (SubmissionStore store) => Results.Ok(store.All));

        api.MapGet("/submissions/drafts/{id}", (string id, SubmissionStore store) =>
        {
            var draft = store.Find(id);
            return draft is null ? Results.NotFound() : Results.Ok(draft);
        });

        // Autosaved on every change. Drafts are permanent, not session state — SC 2.2.6
        // wants data to survive 20 hours of inactivity, and a lawyer assembling a filing
        // may well be interrupted for a day.
        api.MapPut("/submissions/drafts/{id}", async (string id, HttpContext http, SubmissionStore store) =>
        {
            var incoming = await http.Request.ReadFromJsonAsync<SubmissionDraft>();
            if (incoming is null) return Results.BadRequest(new { error = "גוף הבקשה אינו תקין." });

            incoming.Id = id;

            // The attached files are the server's record, not the screen's. They are added and
            // removed only through the file routes, which name them by generated id; a list
            // sent back here could otherwise carry any name or id at all into the packager.
            // docs/SECURITY-AUDIT.md, S4.
            incoming.Files = store.Find(id)?.Files ?? [];

            return Results.Ok(store.Save(incoming));
        });

        api.MapDelete("/submissions/drafts/{id}", (string id, SubmissionStore store) =>
            store.Remove(id) ? Results.NoContent() : Results.NotFound());

        // Attaching a file. Both the picker and a drop hand over bytes rather than a path,
        // and taking the bytes is the right thing anyway: the draft then holds what the
        // lawyer reviewed, rather than a reference that a later move or delete would break.
        api.MapPost("/submissions/drafts/{id}/files",
            async (string id, HttpContext http, SubmissionStore store) =>
            {
                var draft = store.Find(id);
                if (draft is null) return Results.NotFound(new { error = "הטיוטה לא נמצאה." });

                if (!http.Request.HasFormContentType)
                {
                    return Results.BadRequest(new { error = "הבקשה אינה מכילה קובץ." });
                }

                var form = await http.Request.ReadFormAsync(http.RequestAborted);
                if (form.Files.Count == 0) return Results.BadRequest(new { error = "לא נבחר קובץ." });

                var added = new List<DraftFile>();
                foreach (var file in form.Files)
                {
                    if (file.Length == 0) continue;

                    await using var stream = file.OpenReadStream();
                    added.Add(await DraftFileStore.AddAsync(
                        id, file.FileName, file.ContentType, stream, http.RequestAborted));
                }

                if (added.Count == 0) return Results.BadRequest(new { error = "הקבצים שנבחרו ריקים." });

                draft.Files.AddRange(added);
                store.Save(draft);

                return Results.Ok(new { added, files = draft.Files });
            })
            // A filing can legitimately carry a large scanned exhibit; the framework's
            // default multipart cap would reject it before the handler ever runs.
            .DisableAntiforgery();

        api.MapDelete("/submissions/drafts/{id}/files/{fileId}",
            (string id, string fileId, SubmissionStore store) =>
            {
                var draft = store.Find(id);
                if (draft is null) return Results.NotFound();

                var file = draft.Files.FirstOrDefault(f => f.Id == fileId);
                if (file is null) return Results.NotFound();

                DraftFileStore.Remove(id, file);
                draft.Files.Remove(file);
                store.Save(draft);

                return Results.Ok(new { files = draft.Files });
            });

        // The wizard's terminal step while CaseSubmissionSI is locked: assemble everything
        // into a folder the lawyer can hand to the official portal, so the work they have
        // already done is never thrown away.
        api.MapPost("/submissions/drafts/{id}/package", (string id, SubmissionStore store) =>
        {
            var draft = store.Find(id);
            if (draft is null) return Results.NotFound(new { error = "הטיוטה לא נמצאה." });

            try
            {
                var package = SubmissionPackager.Build(draft);

                draft.CompletedAs = "package";
                draft.CompletedAt = DateTimeOffset.Now;
                store.Save(draft);

                return Results.Ok(new { package.Directory, package.Files });
            }
            catch (Exception ex)
            {
                return Failure(ex);
            }
        });

        // Reserved for when signing is solved. It answers 423 today rather than silently
        // doing nothing, so the UI can say plainly which path it is on.
        api.MapPost("/submissions/drafts/{id}/submit", () => Results.Json(
            new
            {
                locked = true,
                Operations.SubmitDocInSubmissionTask.Service,
                operation = Operations.SubmitDocInSubmissionTask.Name,
                reason = "שירות ההגשה דוחה כל בקשה בשגיאה 2627. ניתן לייצא חבילת הגשה במקום.",
            },
            statusCode: StatusCodes.Status423Locked));
    }

    private static async Task<IResult> ListEndpoint<T>(
        string storageKey,
        CaseStore cases,
        Func<NetHamishpatClient> client,
        Func<NetHamishpatClient, CaseKey, CancellationToken, Task<ListResult<T>>> call)
    {
        var tracked = cases.Find(storageKey);
        if (tracked is null) return Results.NotFound(new { error = "התיק אינו ברשימת המעקב." });

        var key = CaseStore.ToCaseKey(tracked);
        if (key is null) return Results.BadRequest(new { error = "פרטי התיק השמורים אינם שלמים." });

        try
        {
            var result = await call(client(), key, CancellationToken.None);
            cases.MarkSynced(storageKey);

            // An empty result is reported as an empty result, never as an error — the
            // server's 1868 means "nothing here", which is a normal state for a new case.
            return Results.Ok(new { items = result.Items, empty = result.WasEmptyResult });
        }
        catch (Exception ex)
        {
            return Failure(ex);
        }
    }

    /// <summary>The card is not in the reader: the same 503 shape a CardUnavailableException gets.</summary>
    private static IResult CardMissing(string reason) =>
        Results.Json(new { card = true, error = reason }, statusCode: StatusCodes.Status503ServiceUnavailable);

    private static IResult Failure(Exception ex) => ex switch
    {
        PayloadRejectedException e => Results.Json(
            new { locked = true, error = e.Message, code = e.MessageId },
            statusCode: StatusCodes.Status423Locked),

        CardUnavailableException e => Results.Json(
            new { card = true, error = e.Message },
            statusCode: StatusCodes.Status503ServiceUnavailable),

        // Not a card problem, and so not a 503: every 503 is read on screen as "insert the
        // card", and this installation chose to work without one.
        ApiNotInModeException e => Results.Json(
            new { error = e.Message, code = "notInThisMode" },
            statusCode: StatusCodes.Status409Conflict),

        NetHamishpatException e => Results.Json(
            // MessageDesc is the server's own Hebrew and is safe to show; the code is kept
            // alongside it so the diagnostics screen can be specific.
            new { error = e.Message, code = e.MessageId, detail = e.MessageDesc },
            statusCode: StatusCodes.Status502BadGateway),

        // 499 is nginx's "client closed request". There is no StatusCodes constant for it,
        // and it is the honest code when the user pressed "בטל" mid-call.
        OperationCanceledException => Results.Json(
            new { error = "הפעולה בוטלה." }, statusCode: 499),

        _ => Results.Json(
            new { error = "אירעה תקלה בלתי צפויה." }, statusCode: StatusCodes.Status500InternalServerError),
    };

    /// <summary>One arrival, with enough of its case attached to be clicked through to.</summary>
    private sealed record WhatsNewItem(
        string Id,
        string Kind,
        string KindLabel,
        string Title,
        DateTimeOffset? Date,
        string Source,
        DateTimeOffset FirstSeenAt,
        string CaseStorageKey,
        string CaseDisplay,
        string? CaseName);

    private sealed record AddCaseRequest(
        string? CaseNumber, string? Nickname, string? PortalIdentity, string? PortalIdentityLabel);

    /// <summary>
    /// Reads a case number out of whatever the person typed or pasted.
    /// </summary>
    /// <remarks>
    /// Strict first, so a number given on its own keeps the parser's own wording and its
    /// acceptance of a slash. Only when that fails does it go looking inside the text — which
    /// is the common case for a watch, where the number arrives inside a line copied out of a
    /// decision.
    ///
    /// The three routes that take a typed number all go through here, so a paste that works
    /// on one form works on all of them.
    /// </remarks>
    private static bool TryReadCaseNumber(string? typed, out CaseKey.New? key, out string? error)
    {
        if (CaseKey.TryParseNew(typed, out key, out error)) return true;

        // The strict parser's message is kept when there is nothing to find: "יש להזין מספר
        // תיק" is a better answer to an empty box than "לא נמצא מספר תיק בטקסט".
        if (!CaseNumberText.TryFind(typed, out var core, out var findError))
        {
            error = string.IsNullOrWhiteSpace(typed) ? error : findError;
            return false;
        }

        return CaseKey.TryParseNew(core, out key, out error);
    }

    private sealed record ProbeCaseRequest(string? CaseNumber, bool Live);

    private sealed record WatchCaseRequest(string? CaseNumber, string? Nickname, string? Note);

    private sealed record SetIdentityRequest(string? PortalIdentity, string? PortalIdentityLabel);

    private sealed record SetSyncEnabledRequest(bool Enabled);

    private sealed record SetFavoriteRequest(bool Favorite);

    private static object SkillView(Core.Claude.ClaudeSkill.Status status) => new
    {
        state = status.State switch
        {
            Core.Claude.ClaudeSkill.State.UpToDate => "upToDate",
            Core.Claude.ClaudeSkill.State.Outdated => "outdated",
            Core.Claude.ClaudeSkill.State.NotOurs => "notOurs",
            _ => "notInstalled",
        },
        path = status.Path,
        name = Core.Claude.ClaudeSkill.Name,
    };

    private sealed record SetCrmCaseIdRequest(int? CrmCaseId);
}
