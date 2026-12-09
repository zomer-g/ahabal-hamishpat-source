using Ahabal.Core.Portal;
using Ahabal.Core.Storage;

using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;

namespace Ahabal.Server;

/// <summary>
/// How this installation reaches נט המשפט, and the one route that changes it.
/// </summary>
/// <remarks>
/// Kept apart from <c>PUT /settings</c> on purpose. That route saves whatever the settings form
/// sends, and an older build's form — which has never heard of a mode — must not be able to
/// switch the engine, the browser profile and every source underneath the lawyer by saving a
/// checkbox. The mode changes here, deliberately, and takes a restart.
/// </remarks>
public static class AuthEndpoints
{
    private sealed record ModeRequest(string? Mode);

    public static void MapAuth(this RouteGroupBuilder api)
    {
        // Reads the settings, the host's memory and one small file. It never contacts נט המשפט,
        // so a screen may ask as often as it likes — and the sign-in screen does, while the
        // window is open.
        api.MapGet("/auth", (Settings settings, AhabalHost host) =>
        {
            var last = NationalIdDiscovery.Load();

            return Results.Ok(new
            {
                mode = settings.EffectiveAuthMode,
                setupComplete = AuthState.SetupComplete(settings),
                // The mode this run's engine follows. A different saved mode means a restart is
                // still owed: once an engine exists, its profile cannot change under it.
                runningMode = host.RunningAuthMode,
                restartRequired = host.RunningAuthMode is not null
                                  && host.RunningAuthMode != settings.EffectiveAuthMode,
                signedInAt = settings.NationalIdSignedInAt,
                signingIn = host.SigningIn,
                // נט המשפט ended the session since the last sign-in, and nobody has signed in again.
                signInRequired = host.Portal?.SignInRequired == true,
                // This process's own reading, or null when no window has closed since launch.
                session = host.NationalIdSession,
                // The last window that came back, from any run. History, not a session: shown so
                // a lawyer can see where the last sign-in landed, never used to collect.
                lastSignIn = last is null
                    ? null
                    : new
                    {
                        at = last.At,
                        state = last.State,
                        reason = last.Reason,
                        landingRoot = last.LandingRoot,
                    },
            });
        });

        api.MapPost("/auth/mode", async (HttpContext http, Settings settings, AhabalHost host) =>
        {
            var body = await http.Request.ReadFromJsonAsync<ModeRequest>();

            // An allow-list of two. A value nobody recognises is refused rather than saved,
            // because a mode this build cannot run is an installation that does nothing.
            if (body?.Mode is not (AuthModes.Card or AuthModes.NationalId))
            {
                return Results.BadRequest(new { error = "מצב עבודה לא מוכר." });
            }

            settings.AuthMode = body.Mode;

            // The certificate is kept when switching to national identity, so switching back
            // needs no second setup. It is simply not used.
            settings.Save();

            // In effect now when nothing stands in its way — a first run, before any engine has
            // been built — and otherwise from the next launch.
            var adopted = await host.TryAdoptAuthModeAsync(body.Mode);

            return Results.Ok(new
            {
                mode = settings.EffectiveAuthMode,
                setupComplete = AuthState.SetupComplete(settings),
                restartRequired = !adopted,
            });
        });

        // The button that opens the sign-in window, and the only thing that ever does.
        //
        // Returns as soon as the window is open. A sign-in can take minutes — an SMS, a passkey —
        // and a request held open that long is a request a screen change quietly abandons; the
        // screen asks GET /auth instead.
        //
        // Refusals are 409, not 503. Every 503 is read on screen as "insert the card", and this
        // installation chose to work without one.
        api.MapPost("/auth/sign-in", async (Settings settings, AhabalHost host) =>
        {
            if (host.RunningAuthMode != AuthModes.NationalId)
            {
                return Results.Json(
                    new
                    {
                        error = "כניסה בהזדהות לאומית זמינה רק כשהתוכנה פועלת במצב הזה. " +
                                "אם בחרתם בו זה עתה, הפעילו את התוכנה מחדש.",
                        code = "notInThisMode",
                    },
                    statusCode: StatusCodes.Status409Conflict);
            }

            if (host.UseFixtures)
            {
                return Results.Json(
                    new { error = "מצב הדגמה — אין גישה לנט המשפט.", code = "signInUnavailable" },
                    statusCode: StatusCodes.Status409Conflict);
            }

            if (host.SigningIn)
            {
                return Results.Ok(new { started = false, signingIn = true, reason = "חלון הכניסה כבר פתוח." });
            }

            if (await host.EnsurePortalAsync() is null || host.ShowSignIn is null)
            {
                return Results.Json(
                    new { error = host.PortalProblem ?? "הדפדפן לנט המשפט אינו זמין.", code = "signInUnavailable" },
                    statusCode: StatusCodes.Status409Conflict);
            }

            // The injected settings are the process's one instance, so stamping them is what the
            // next GET /auth reads — and saving them keeps it past a restart.
            var started = host.BeginSignIn(status =>
            {
                if (AuthState.Stamp(settings, status)) settings.Save();
            });

            return Results.Ok(new
            {
                started,
                signingIn = host.SigningIn,
                reason = started ? null : "חלון הכניסה כבר פתוח.",
            });
        });
    }
}
