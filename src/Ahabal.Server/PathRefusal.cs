using Ahabal.Core.Storage;

using Microsoft.AspNetCore.Http;

namespace Ahabal.Server;

/// <summary>
/// Turns a refused path into 400 with a reason, wherever in a handler it was refused.
/// </summary>
internal static class PathRefusal
{
    public static async ValueTask<object?> Filter(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        try
        {
            return await next(context);
        }
        catch (UnsafePathException ex)
        {
            return Results.BadRequest(new { error = ex.Message, reason = "unsafe-path" });
        }
    }
}
