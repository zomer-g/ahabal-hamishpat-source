using System.Diagnostics;
using System.Globalization;
using System.Text;

using Ahabal.Core.Storage;

using Microsoft.AspNetCore.Http;

namespace Ahabal.Server;

/// <summary>
/// Every request the screens make, written down, for a session someone is diagnosing.
/// </summary>
/// <remarks>
/// <c>portal.log</c> records what the collection did inside נט המשפט. This records what the
/// application was asked for and what it answered — and the two together are what turn "מלא
/// בלאגן, רק חלק מהתיקים סונכרנו" into a list of specific cases with specific reasons.
///
/// Without it, a report like that has to be reconstructed from a case list showing final
/// states: which case was even attempted, in what order, what came back and how long it took
/// are all gone by the time anyone looks. The one question a stale screen cannot answer is
/// what happened *before* it went stale.
///
/// **Off unless <c>AHABAL_TRACE=1</c>.** Not because it is expensive — it is a line of text
/// per request — but because this application writes as little about a lawyer's work as it
/// can, and a permanent record of every screen they opened is not nothing. It is switched on
/// for a diagnostic session and off again afterwards.
///
/// What it does not record, in any mode: request and response bodies, and every header. The
/// per-launch token is a header; a document's bytes are a body; a case's contents are a body.
/// A path and a status code are enough to reconstruct a sequence, and are the most this can
/// keep without becoming a copy of the case file.
/// </remarks>
public static class SessionTrace
{
    public static bool Enabled { get; } =
        Environment.GetEnvironmentVariable("AHABAL_TRACE") == "1";

    public static string File => Path.Combine(AppPaths.LogDirectory, "session.log");

    private static readonly Lock Gate = new();

    /// <summary>Notes something worth seeing beside the requests, such as a launch.</summary>
    public static void Note(string message)
    {
        if (!Enabled) return;
        Write($"·  {message}");
    }

    public static async Task InvokeAsync(HttpContext context, RequestDelegate next)
    {
        if (!Enabled && !DiagnosticRecording.IsRecording)
        {
            await next(context);
            return;
        }

        var method = context.Request.Method;

        // The path only. A query string carries a case number and a document key, which is
        // more than a trace needs to be useful and more than it should hold.
        var path = context.Request.Path.Value ?? "/";
        var clock = Stopwatch.StartNew();

        try
        {
            await next(context);
        }
        catch (Exception ex)
        {
            // Logged before it is rethrown. An exception that reached here is the most
            // informative line the trace can hold, and the pipeline is about to turn it into
            // a bare 500 that says nothing.
            clock.Stop();
            var threw = $"{method,-6} {path} → threw {ex.GetType().Name}: {Flatten(ex.Message)} ({clock.ElapsedMilliseconds}ms)";
            Write(threw);
            DiagnosticRecording.Write("בקשה", threw);
            throw;
        }

        clock.Stop();

        var status = context.Response.StatusCode;

        // Slow is not an error, and it is exactly what a report of "it hangs" is about: a
        // list call against נט המשפט is around 25 seconds, a document about 70, and anything
        // far outside that is the thing to look at first.
        var slow = clock.ElapsedMilliseconds >= 5000 ? "  ⟵ slow" : "";
        var line = $"{method,-6} {path} → {status} ({clock.ElapsedMilliseconds}ms){slow}";

        Write(line);

        // A diagnostic recording keeps what the lawyer did and what went wrong: every request
        // that changes something, and every one that failed or crawled. Not the screens' own
        // polling — a strip reading the card's state every five seconds would be most of the
        // file and none of the story.
        if (!HttpMethods.IsGet(method) || status >= 400 || slow.Length > 0)
        {
            DiagnosticRecording.Write("בקשה", line);
        }
    }

    private static void Write(string line)
    {
        if (!Enabled) return;

        try
        {
            Directory.CreateDirectory(AppPaths.LogDirectory);

            var stamped =
                $"{DateTimeOffset.Now.ToString("HH:mm:ss.fff", CultureInfo.InvariantCulture)}  {line}";

            lock (Gate)
            {
                System.IO.File.AppendAllText(File, stamped + Environment.NewLine, Encoding.UTF8);
            }
        }
        catch (IOException)
        {
            // A trace that can fail a request would be worse than no trace at all.
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    private static string Flatten(string value) => value.ReplaceLineEndings(" ").Trim();
}
