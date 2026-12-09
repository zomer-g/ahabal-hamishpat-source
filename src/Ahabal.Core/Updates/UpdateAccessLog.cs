using System.Globalization;
using System.Text;

using Ahabal.Core.Storage;

namespace Ahabal.Core.Updates;

/// <summary>One recorded contact with the release host.</summary>
/// <param name="At">When it happened, in local time with its offset.</param>
/// <param name="Url">Exactly which address was fetched.</param>
/// <param name="Outcome">What came of it, in one Hebrew phrase.</param>
/// <param name="Bytes">How much was transferred, when that is meaningful.</param>
public sealed record UpdateAccess(DateTimeOffset At, string Url, string Outcome, long Bytes);

/// <summary>
/// Every time this application has reached the release host, written down.
/// </summary>
/// <remarks>
/// The banner tells the lawyer that a check is happening while it happens. That covers the
/// case where they are looking at the screen — and an update check is precisely the network
/// call most likely to happen while they are not: it runs as the window comes up, before
/// anyone has focused on anything.
///
/// So the indication is in two parts, and this is the half that survives not being watched.
/// A screen showing "the program contacts a server" is a claim about behaviour; a file
/// listing each contact with its address, its time and its result is the evidence. Someone
/// who wants to know whether this program has been talking to anyone can read it, and
/// nothing here is summarised away: a check that failed, a check that found nothing, and a
/// download of seventy megabytes are three separate lines.
///
/// Plain text, one line per contact, append-only. Not DPAPI, unlike most of what this
/// application writes — an audit record the user cannot open without the application that
/// produced it is an audit record they have to take on trust, which defeats it. It carries
/// no case data, no identifier and nothing about the lawyer; the most it reveals to anyone
/// reading the disk is which version of this program was installed and when it looked for a
/// newer one.
/// </remarks>
public static class UpdateAccessLog
{
    public static string FilePath => Path.Combine(AppPaths.UpdatesDirectory, "access.log");

    /// <summary>
    /// How many lines are kept. Beyond this the oldest are dropped on the next write.
    /// </summary>
    /// <remarks>
    /// A daily check and the occasional download reach a few hundred lines a year, so this
    /// is several years of history — long enough that the file answers "has this ever
    /// happened" and bounded enough that it never becomes a thing to manage.
    /// </remarks>
    private const int MaxEntries = 2000;

    private static readonly Lock Gate = new();

    /// <summary>Records one contact. Never throws: a log that can fail a check is worse than
    /// no log, because the check then fails for a reason unrelated to the server.</summary>
    public static void Record(string url, string outcome, long bytes = 0)
    {
        try
        {
            Directory.CreateDirectory(AppPaths.UpdatesDirectory);

            var line = string.Join('\t', [
                DateTimeOffset.Now.ToString("o", CultureInfo.InvariantCulture),
                Sanitise(url),
                Sanitise(outcome),
                bytes.ToString(CultureInfo.InvariantCulture),
            ]);

            lock (Gate)
            {
                File.AppendAllText(FilePath, line + Environment.NewLine, Encoding.UTF8);
                Trim();
            }
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    /// <summary>The most recent contacts, newest first.</summary>
    public static IReadOnlyList<UpdateAccess> Recent(int limit = 50)
    {
        try
        {
            if (!File.Exists(FilePath)) return [];

            lock (Gate)
            {
                return File.ReadLines(FilePath)
                    .Reverse()
                    .Select(Parse)
                    .OfType<UpdateAccess>()
                    .Take(limit)
                    .ToList();
            }
        }
        catch (IOException)
        {
            return [];
        }
    }

    private static UpdateAccess? Parse(string line)
    {
        var parts = line.Split('\t');
        if (parts.Length < 4) return null;

        if (!DateTimeOffset.TryParse(
                parts[0], CultureInfo.InvariantCulture, DateTimeStyles.None, out var at))
        {
            return null;
        }

        _ = long.TryParse(parts[3], CultureInfo.InvariantCulture, out var bytes);
        return new UpdateAccess(at, parts[1], parts[2], bytes);
    }

    /// <summary>Keeps the tail and drops the head, once the file has grown past the cap.</summary>
    private static void Trim()
    {
        var lines = File.ReadAllLines(FilePath);
        if (lines.Length <= MaxEntries) return;

        // Through a temporary file: truncating in place would leave an empty log behind if
        // the process died mid-write, which is the one state that would read as "this
        // program has never contacted anyone".
        var temp = FilePath + ".tmp";
        File.WriteAllLines(temp, lines.Skip(lines.Length - MaxEntries), Encoding.UTF8);
        File.Move(temp, FilePath, overwrite: true);
    }

    /// <summary>
    /// Strips the field and line separators out of a value.
    /// </summary>
    /// <remarks>
    /// Outcomes carry server messages, and a message containing a tab or a newline would
    /// otherwise write two half-records — one of which parses as a contact that never
    /// happened, at a time nobody chose.
    /// </remarks>
    private static string Sanitise(string value) =>
        value.Replace('\t', ' ').ReplaceLineEndings(" ").Trim();
}
