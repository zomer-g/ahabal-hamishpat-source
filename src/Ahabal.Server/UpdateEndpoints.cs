using Ahabal.Core.Storage;
using Ahabal.Core.Updates;

using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;

namespace Ahabal.Server;

/// <summary>
/// The update mechanism, as the application's own screens see it.
/// </summary>
/// <remarks>
/// Deliberately under <c>/api</c> and not under <c>/api/local/v1</c>. The integration
/// surface answers from disk, never reaches נט המשפט and starts nothing — and these routes
/// reach a server and can begin a download, which is the exact opposite. The guard's
/// allow-list is by method and path, so they are closed to the integration key without
/// anything having to be added; <c>LocalApiIntegrationTests</c> holds that to be true.
/// </remarks>
public static class UpdateEndpoints
{
    public static void MapUpdates(this RouteGroupBuilder api)
    {
        // Everything the banner and the settings screen need, in one poll. Reads memory and
        // two small files; it never contacts anyone, so a screen may ask as often as it
        // likes without that being a network access the user was not told about.
        api.MapGet("/updates", (UpdateService updates) => Results.Ok(updates.Snapshot()));

        // Every contact this machine has made with the release host, newest first. The half
        // of the indication that survives nobody having been at the screen — see
        // UpdateAccessLog.
        api.MapGet("/updates/log", (int? limit) => Results.Ok(new
        {
            file = UpdateAccessLog.FilePath,
            entries = UpdateAccessLog.Recent(Math.Clamp(limit ?? 50, 1, 500)),
        }));

        // The manual check. Answers as soon as the check finishes rather than returning a
        // job id: it is two small requests, and a user who pressed a button is entitled to
        // the result of that button.
        api.MapPost("/updates/check", async (UpdateService updates, CancellationToken ct) =>
            Results.Ok(await updates.CheckAsync(downloadIfAvailable: true, ct)));

        // SC 2.2.3 again, and the same reasoning as the sync banner: the user decides when a
        // transfer stops. A cancelled download leaves the installation untouched.
        api.MapPost("/updates/cancel", (UpdateService updates) =>
            Results.Ok(new { cancelled = updates.Cancel() }));

        // Throws away a downloaded version without installing it. The counterpart to a
        // channel that fetches on its own: whatever it fetched, the lawyer can be rid of.
        api.MapDelete("/updates/staged", (UpdateService updates) =>
        {
            var state = UpdateState.Load();
            var discarded = state.StagedVersion;

            state.ClearStaged();
            state.ApplyProblem = null;
            state.Save();
            UpdatePackage.Discard();

            return Results.Ok(new { discarded, snapshot = updates.Snapshot() });
        });

        // The "what changed" note for the running version has been shown. Remembered so it is
        // said once per version rather than on every launch; touches nothing but the state file.
        api.MapPost("/updates/release-notes/seen", (UpdateService updates) =>
            Results.Ok(new { seen = updates.MarkReleaseNotesSeen() }));

        // Restarting to install now, for someone who does not want to wait for the next
        // launch. The shell does the work: the process has to end for its own executable to
        // be replaceable, and only the shell can end it cleanly.
        api.MapPost("/updates/restart", (AhabalHost host) =>
        {
            if (UpdateState.Load().StagedVersion is null)
            {
                return Results.BadRequest(new { error = "אין גרסה מוכנה להתקנה." });
            }

            if (host.RequestRestart is null)
            {
                return Results.Json(
                    new { error = "התוכנה לא יכולה להפעיל את עצמה מחדש מהמצב הזה. סגרו ופתחו אותה." },
                    statusCode: StatusCodes.Status503ServiceUnavailable);
            }

            host.RequestRestart();
            return Results.Ok(new { restarting = true });
        });
    }
}
