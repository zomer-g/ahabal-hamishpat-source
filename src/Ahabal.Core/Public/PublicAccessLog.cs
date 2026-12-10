using System.Globalization;
using System.Text;

using Ahabal.Core.Storage;

namespace Ahabal.Core.Public;

/// <summary>One recorded look at the public site.</summary>
/// <param name="At">When it happened, in local time with its offset.</param>
/// <param name="CaseNumber">Which case was asked about.</param>
/// <param name="Outcome">What came of it, in one Hebrew phrase.</param>
/// <param name="Decisions">How many rows came back, when any did.</param>
public sealed record PublicAccess(DateTimeOffset At, string CaseNumber, string Outcome, int Decisions);

/// <summary>
/// Every anonymous look this machine has taken at the public site, written down.
/// </summary>
/// <remarks>
/// The second exception to "this application reaches נט המשפט only when asked", and it takes
/// the same two obligations the first one took. The update check runs as the window comes up;
/// a watch on a public case runs on a timer, for hours, at moments chosen by nothing but the
/// clock. Both are network calls made while nobody is looking at the screen, so the banner —
/// which is the half for someone who is looking — cannot be all of it.
///
/// This is the half that survives not being watched. A line per look, with the case, the time
/// and the result, so that "does this program talk to anyone by itself" is a question the disk
/// answers rather than the documentation.
///
/// Plain text and not DPAPI, exactly like <see cref="Updates.UpdateAccessLog"/>: a record the
/// user cannot read without the application that wrote it is a record they have to take on
/// trust, which is not a record. What it reveals to anyone reading the disk is the case
/// numbers being watched — which is why the watch list itself is encrypted and this file
/// carries no name, no party and no content, only the number that was asked about.
/// </remarks>
public static class PublicAccessLog
{
    public static string FilePath => Path.Combine(AppPaths.PublicDirectory, "access.log");

    /// <summary>
    /// How many lines are kept. Beyond this the oldest are dropped on the next write.
    /// </summary>
    /// <remarks>
    /// A watch list of twenty cases checked four times a day reaches thirty thousand lines a
    /// year, so this is a few months rather than the update log's several years. The trade is
    /// deliberate: this file answers "what has it been doing lately", and a log that grows
    /// without bound in the same folder as the case archive is a disk problem waiting to be
    /// discovered by somebody who does not know what wrote it.
    /// </remarks>
    private const int MaxEntries = 5000;

    private static readonly Lock Gate = new();

    /// <summary>
    /// Records one look.
    /// </summary>
    /// <remarks>
    /// Never throws. A log that can fail a check is worse than no log, because the check then
    /// fails for a reason that has nothing to do with the server it was asking.
    ///
    /// **But never silent either**, and that distinction cost a live run. The first version
    /// swallowed IOException and UnauthorizedAccessException and returned; a check then ran
    /// against נט המשפט, wrote its results to disk, and left no line here at all — and the
    /// only way to notice was to compare two files by their timestamps. This log *is* the
    /// accountability mechanism for a network call nobody asked for at that moment, so a log
    /// that quietly stops working is the exact failure it exists to prevent, and it has to be
    /// as loud as anything else that goes wrong.
    /// </remarks>
    public static void Record(string caseNumber, string outcome, int decisions = 0)
    {
        try
        {
            Directory.CreateDirectory(AppPaths.PublicDirectory);

            var line = string.Join('\t', [
                DateTimeOffset.Now.ToString("o", CultureInfo.InvariantCulture),
                Sanitise(caseNumber),
                Sanitise(outcome),
                decisions.ToString(CultureInfo.InvariantCulture),
            ]);

            lock (Gate)
            {
                var before = File.Exists(FilePath) ? new FileInfo(FilePath).Length : 0;

                File.AppendAllText(FilePath, line + Environment.NewLine, Encoding.UTF8);

                // Checked, not assumed. A write that returns and changes nothing would be exactly
                // as silent as a swallowed exception, and this file is the record of calls nobody
                // asked for at that moment — so it gets the same loud line.
                var after = new FileInfo(FilePath).Length;
                if (after <= before)
                {
                    Portal.PortalLog.Write(
                        $"יומן הפניות לאתר הציבורי: השורה נכתבה אבל הקובץ לא גדל " +
                        $"({FilePath}, {before} → {after} בייטים). השורה: {line}");
                }

                Trim();
            }
        }
        catch (Exception ex)
        {
            // Into the diagnostic log, which is the one place left to say it.
            Portal.PortalLog.Write(
                $"יומן הפניות לאתר הציבורי לא נכתב ({FilePath}) — " +
                $"{ex.GetType().Name}: {ex.Message}");
        }
    }

    /// <summary>The most recent looks, newest first.</summary>
    public static IReadOnlyList<PublicAccess> Recent(int limit = 50)
    {
        try
        {
            if (!File.Exists(FilePath)) return [];

            lock (Gate)
            {
                return File.ReadLines(FilePath)
                    .Reverse()
                    .Select(Parse)
                    .OfType<PublicAccess>()
                    .Take(limit)
                    .ToList();
            }
        }
        catch (IOException)
        {
            return [];
        }
    }

    private static PublicAccess? Parse(string line)
    {
        var parts = line.Split('\t');
        if (parts.Length < 4) return null;

        if (!DateTimeOffset.TryParse(
                parts[0], CultureInfo.InvariantCulture, DateTimeStyles.None, out var at))
        {
            return null;
        }

        _ = int.TryParse(parts[3], CultureInfo.InvariantCulture, out var decisions);
        return new PublicAccess(at, parts[1], parts[2], decisions);
    }

    /// <summary>Keeps the tail and drops the head, once the file has grown past the cap.</summary>
    private static void Trim()
    {
        var lines = File.ReadAllLines(FilePath);
        if (lines.Length <= MaxEntries) return;

        // Through a temporary file: truncating in place would leave an empty log behind if
        // the process died mid-write, and an empty log reads as "this program has never
        // contacted anyone" — the one thing it must never be able to say by accident.
        var temp = FilePath + ".tmp";
        File.WriteAllLines(temp, lines.Skip(lines.Length - MaxEntries), Encoding.UTF8);
        File.Move(temp, FilePath, overwrite: true);
    }

    /// <summary>
    /// Strips the field and line separators out of a value.
    /// </summary>
    /// <remarks>
    /// Outcomes carry the site's own messages, and one containing a tab or a newline would
    /// write two half-records — one of which parses as a look that never happened.
    /// </remarks>
    private static string Sanitise(string value) =>
        value.Replace('\t', ' ').ReplaceLineEndings(" ").Trim();
}
