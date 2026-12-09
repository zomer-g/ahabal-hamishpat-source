using Ahabal.Core.Storage;

using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;

namespace Ahabal.Server;

/// <summary>Where the application lives, and where it keeps what it collects.</summary>
/// <remarks>
/// Two locations that used to be one question and are deliberately two. The program can sit
/// in the Downloads folder; the archive must not, and must not follow it there. Everything
/// here is about the first four minutes, and none of it touches נט המשפט or the card.
/// </remarks>
public static class SetupEndpoints
{
    public static void MapSetup(this RouteGroupBuilder api)
    {
        // Where the data is, where it would be by default, and how much is already there.
        // The last one is what decides whether moving is a choice or a warning.
        api.MapGet("/setup/data-location", () => Results.Ok(new
        {
            root = AppPaths.Root,
            defaultRoot = AppPaths.DefaultRoot,
            isDefault = AppPaths.IsDefaultRoot,
            pointerFile = AppPaths.LocationFile,
            existingBytes = DirectorySize(AppPaths.Root),
            // A first run has nothing to lose; anything else does, and this application does
            // not move a court archive. See AppPaths.SetRoot.
            hasCollectedData = File.Exists(AppPaths.CasesFile),
        }));

        api.MapPut("/setup/data-location", async (HttpContext http) =>
        {
            var body = await http.Request.ReadFromJsonAsync<DataLocationRequest>();

            if (body?.Root is not { Length: > 0 } chosen)
            {
                return Results.BadRequest(new { error = "לא נמסר נתיב." });
            }

            if (AppPaths.SetRoot(chosen.Trim()) is { } problem)
            {
                return Results.BadRequest(new { error = problem });
            }

            return Results.Ok(new
            {
                saved = true,
                root = chosen.Trim(),
                // Said plainly rather than implied. Root is resolved once and already handed
                // to a case store, an archive, a log and a browser profile; pretending the
                // change is live would put the next screen's data in the old place.
                restartRequired = !string.Equals(
                    Path.TrimEndingDirectorySeparator(chosen.Trim()),
                    Path.TrimEndingDirectorySeparator(AppPaths.Root),
                    StringComparison.OrdinalIgnoreCase),
            });
        });

        // The Windows folder picker, so a location is chosen rather than typed.
        api.MapPost("/setup/pick-folder", async (HttpContext http, AhabalHost host) =>
        {
            if (host.PickFolder is null)
            {
                return Results.Json(
                    new { error = "לא ניתן לפתוח את חלון בחירת התיקייה מהמצב הזה." },
                    statusCode: StatusCodes.Status503ServiceUnavailable);
            }

            var body = await http.Request.ReadFromJsonAsync<PickFolderRequest>();
            var picked = await host.PickFolder(body?.StartAt);

            return picked is null
                ? Results.Ok(new { cancelled = true, path = (string?)null })
                : Results.Ok(new { cancelled = false, path = picked });
        });

        // Whether the program is running from somewhere it should not stay.
        api.MapGet("/setup/app-location", () => Results.Ok(AppLocation.Describe()));

        // Which installation the setup program was asked for — the quick one keeps the
        // first-run wizard to the screens that cannot be decided for the lawyer.
        api.MapGet("/setup/mode", () => Results.Ok(new { mode = SetupMode.Current }));

        // Copies the program to the recommended folder and reopens it from there. The shell
        // does the last part: only it can close the window cleanly and start the new one.
        api.MapPost("/setup/install", (AhabalHost host) =>
        {
            if (host.RequestInstall is null)
            {
                return Results.Json(
                    new { error = "התוכנה לא יכולה להתקין את עצמה מהמצב הזה." },
                    statusCode: StatusCodes.Status503ServiceUnavailable);
            }

            var result = AppInstaller.Install();

            if (!result.Installed) return Results.BadRequest(new { error = result.Problem });

            host.RequestInstall(result.Executable!);
            return Results.Ok(new { installed = true, executable = result.Executable });
        });
    }

    private sealed record DataLocationRequest(string? Root);

    private sealed record PickFolderRequest(string? StartAt);

    /// <summary>How much is already in the data directory. Best effort; never throws.</summary>
    private static long DirectorySize(string path)
    {
        try
        {
            if (!Directory.Exists(path)) return 0;

            return new DirectoryInfo(path)
                .EnumerateFiles("*", SearchOption.AllDirectories)
                .Sum(f => f.Length);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return 0;
        }
    }
}
