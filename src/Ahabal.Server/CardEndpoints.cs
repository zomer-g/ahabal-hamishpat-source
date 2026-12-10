using Ahabal.Core.Storage;

using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace Ahabal.Server;

/// <summary>The card's state and its one button, and the notifications panel behind the bell.</summary>
public static class CardEndpoints
{
    public static void MapCard(this RouteGroupBuilder api)
    {
        // What the last minute's look saw. Reads memory; never touches the card or the reader.
        api.MapGet("/card", (AhabalHost host) => Results.Ok(host.Card?.State ?? CardState.NotMonitoring));

        // The button. Raises both PIN prompts and, once the card is open, syncs every case.
        //
        // Held open until the prompts are answered, like the first-run wizard's collection, so
        // the screen can say "waiting for the code" for exactly as long as that is true. Not tied
        // to the request's own cancellation: a page that reloads while a dialog is up must not
        // abandon a code the lawyer is halfway through typing.
        api.MapPost("/card/unlock", async (AhabalHost host) =>
        {
            if (host.Card is not { } card)
            {
                return Unavailable("בדיקת הכרטיס אינה פעילה — במצב הדגמה אין כרטיס.");
            }

            // Looked at again rather than trusted from up to a minute ago. A card that went in
            // thirty seconds before the press is a card, whatever the last tick said.
            card.Tick(DateTimeOffset.Now);
            var state = card.State;

            if (!state.CertificateConfigured)
                return Unavailable("טרם נבחרה תעודה. בחרו אותה במסך ההגדרות.");

            if (!state.CertificateOnCard)
            {
                return Unavailable(state.CardInReader
                    ? "בקורא יש כרטיס, אך התעודה שנבחרה בהגדרות אינה זמינה ממנו."
                    : "הכרטיס החכם אינו מחובר לקורא.");
            }

            return Results.Ok(await card.UnlockAsync(CancellationToken.None));
        });

        api.MapPost("/card/dismiss", (AhabalHost host) =>
            Results.Ok(host.Card?.Dismiss() ?? CardState.NotMonitoring));
    }

    public static void MapNotifications(this RouteGroupBuilder api)
    {
        // Read from disk. Raising a notification is the watch's business; this only lists them.
        api.MapGet("/notifications", (NotificationStore store) => Results.Ok(Listing(store)));

        // Marks one as read, or — with no id — all of them. Explicit, never on a timer: see
        // NotificationStore for why.
        api.MapPost("/notifications/read", async (HttpContext http, NotificationStore store) =>
        {
            MarkReadRequest? body = null;

            if (http.Request.ContentLength is > 0)
            {
                try
                {
                    body = await http.Request.ReadFromJsonAsync<MarkReadRequest>();
                }
                catch (System.Text.Json.JsonException)
                {
                    return Results.BadRequest(new { error = "גוף הבקשה אינו תקין." });
                }
            }

            var at = DateTimeOffset.Now;

            if (body?.Id is { } id && !string.IsNullOrWhiteSpace(id))
            {
                if (!store.MarkRead(id, at))
                    return Results.NotFound(new { error = "ההתראה אינה קיימת עוד." });
            }
            else
            {
                store.MarkAllRead(at);
            }

            return Results.Ok(Listing(store));
        });
    }

    private static object Listing(NotificationStore store) =>
        new { unread = store.UnreadCount, items = store.All };

    private static IResult Unavailable(string error) =>
        Results.Json(new { error }, statusCode: StatusCodes.Status503ServiceUnavailable);

    private sealed record MarkReadRequest(string? Id);
}
