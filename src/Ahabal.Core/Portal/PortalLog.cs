using System.Text;

using Ahabal.Core.Storage;

namespace Ahabal.Core.Portal;

/// <summary>
/// A plain-text trail of what the portal collection did, step by step.
///
/// This exists because five live rounds were diagnosed blind. The collection runs in a
/// hidden browser, its results are written DPAPI-encrypted, and the only visible outcome
/// was a case screen with nothing on it — so every round ended in guessing what the
/// portal had shown, and each guess cost a PIN entry. A line per step, readable in any
/// editor, turns the next failure into something that can be read rather than inferred.
///
/// What goes in: which screen was opened, which row matched, what the click did, where
/// the browser landed, and whether the check passed. What does not: document content,
/// page bodies, or anything from the portal beyond case numbers and problem messages. See
/// docs/PRIVACY.md.
/// </summary>
public static class PortalLog
{
    private static readonly Lock Gate = new();

    /// <summary>Past this size the current file is rotated aside, once.</summary>
    private const long MaxBytes = 2 * 1024 * 1024;

    public static string File => Path.Combine(AppPaths.LogDirectory, "portal.log");

    /// <summary>
    /// Where lines go instead of the file, when set. Tests capture the trail here rather
    /// than writing into the user's real log directory.
    /// </summary>
    internal static Action<string>? Sink { get; set; }

    /// <summary>Appends one line. Never throws: a log that can break the sync is worse than none.</summary>
    public static void Write(string message)
    {
        // Every line, into a diagnostic recording when one is running. This trail is most of
        // what explains a sync, and a recording without it would be the half that does not.
        DiagnosticRecording.Write("יומן", message);

        if (Sink is { } sink)
        {
            sink(message);
            return;
        }

        try
        {
            lock (Gate)
            {
                Directory.CreateDirectory(AppPaths.LogDirectory);

                if (System.IO.File.Exists(File) && new FileInfo(File).Length > MaxBytes)
                {
                    System.IO.File.Move(File, File + ".1", overwrite: true);
                }

                // Without a BOM, so the file reads the same in every editor and so a tail
                // of it concatenates cleanly.
                System.IO.File.AppendAllText(
                    File,
                    $"{DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss.fff} {message}{Environment.NewLine}",
                    new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
            }
        }
        catch
        {
            // Deliberately swallowed. See the summary.
        }
    }
}
