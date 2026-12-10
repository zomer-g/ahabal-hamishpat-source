using System.Globalization;
using System.Text;

namespace Ahabal.Core.Storage;

/// <summary>What is being recorded, and since when.</summary>
/// <param name="File">The recording's full path.</param>
/// <param name="StartedAt">When it was switched on.</param>
/// <param name="EndsAt">When it switches itself off, if nobody does first.</param>
public sealed record DiagnosticRecordingInfo(string File, DateTimeOffset StartedAt, DateTimeOffset EndsAt);

/// <summary>A recording on disk, finished or not.</summary>
public sealed record DiagnosticRecordingFile(string Name, string Path, long Bytes, DateTimeOffset Modified, bool Current);

/// <summary>
/// A diagnostic recording the lawyer switches on in settings, reproduces a problem under, and
/// sends to whoever is helping them.
/// </summary>
/// <remarks>
/// Asked for after a report nobody could reproduce: "the code is asked for once, not twice, and
/// the cases do not sync". The answer was in portal.log already — and in a dozen other places
/// that only a session on the lawyer's own machine can read. So this gathers, while it runs,
/// everything that explains a sync and a PIN prompt into one plain-text file: every portal.log
/// line, every step of the card's unlock and which half failed and why, every PIN window the
/// application saw open and close, the reader as each look saw it, and every request the
/// screens made that changed something or failed.
///
/// **Off unless switched on, and off again by itself.** The same reasoning as the request trace
/// (`AHABAL_TRACE`): this application writes as little about a lawyer's work as it can, and a
/// running account of what they opened is not nothing. A recording therefore ends on its own
/// after <see cref="Lifetime"/>, and the settings screen says when.
///
/// What it holds, and what it never holds: case numbers, step names, error messages, durations
/// and Windows error codes. Never a document, a page body, a party's name, the certificate's
/// subject (which carries the lawyer's name and ID number), and never — anywhere in this
/// application — the code itself, which nothing here can read. See docs/PRIVACY.md.
///
/// Survives a restart: a problem that shows itself at launch is recorded only if the recording
/// is still on when the application comes back up, so its state is a small file, not memory.
/// </remarks>
public static class DiagnosticRecording
{
    /// <summary>How long a recording runs before it switches itself off.</summary>
    public static readonly TimeSpan Lifetime = TimeSpan.FromDays(3);

    /// <summary>Past this size the recording stops writing, and says so in its last line.</summary>
    public const long MaxBytes = 50L * 1024 * 1024;

    private static readonly Lock Gate = new();
    private static DiagnosticRecordingInfo? _current;
    private static bool _loaded;
    private static bool _full;

    public static string Folder => Path.Combine(AppPaths.LogDirectory, "diagnostics");

    private static string StateFile => Path.Combine(Folder, "recording.state");

    /// <summary>Whether a recording is running right now.</summary>
    public static bool IsRecording => Current is not null;

    /// <summary>The running recording, or null.</summary>
    public static DiagnosticRecordingInfo? Current
    {
        get
        {
            lock (Gate)
            {
                LoadOnce();
                ExpireIfDue(DateTimeOffset.Now);
                return _current;
            }
        }
    }

    /// <summary>
    /// Starts a recording, or returns the one already running. The header is written first —
    /// the version, the machine and the card as the application sees them.
    /// </summary>
    public static DiagnosticRecordingInfo Start(IEnumerable<string> header)
    {
        lock (Gate)
        {
            LoadOnce();
            ExpireIfDue(DateTimeOffset.Now);
            if (_current is not null) return _current;

            Directory.CreateDirectory(Folder);

            var now = DateTimeOffset.Now;
            var file = Path.Combine(Folder, $"ahabal-diagnostic-{now:yyyyMMdd-HHmmss}.log");
            _current = new DiagnosticRecordingInfo(file, now, now + Lifetime);
            _full = false;

            SaveState();

            var lines = new List<string>
            {
                "אהבל המשפט — יומן אבחון",
                $"התחיל: {now.ToString("yyyy-MM-dd HH:mm:ss zzz", CultureInfo.InvariantCulture)}",
                $"יסתיים מעצמו: {_current.EndsAt.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture)}",
                "אין ביומן תוכן מסמכים, שמות צדדים, פרטי התעודה האישיים או קוד הכרטיס.",
                new string('-', 60),
            };
            lines.AddRange(header);
            lines.Add(new string('-', 60));

            Append(string.Join(Environment.NewLine, lines) + Environment.NewLine);
            return _current;
        }
    }

    /// <summary>Stops the running recording. Returns its path, or null when none was running.</summary>
    public static string? Stop(string reason = "הוקלט עד כאן — ההקלטה הופסקה בהגדרות.")
    {
        lock (Gate)
        {
            LoadOnce();
            if (_current is null) return null;

            var file = _current.File;
            WriteLocked("הקלטה", reason);

            _current = null;
            _full = false;

            try
            {
                System.IO.File.Delete(StateFile);
            }
            catch (Exception)
            {
                // The state file is re-read at launch; a leftover would only resume a recording
                // that was asked to end, and the next Stop removes it.
            }

            return file;
        }
    }

    /// <summary>
    /// Writes one line, when a recording is running. Never throws: a diagnostic that can break
    /// what it is diagnosing would be worse than none.
    /// </summary>
    /// <param name="area">A short word for where the line comes from: "כרטיס", "בקשה", "יומן".</param>
    public static void Write(string area, string message)
    {
        try
        {
            lock (Gate)
            {
                LoadOnce();
                if (_current is null) return;
                if (ExpireIfDue(DateTimeOffset.Now)) return;

                WriteLocked(area, message);
            }
        }
        catch (Exception)
        {
            // Deliberately swallowed. See the summary.
        }
    }

    /// <summary>Every recording in the folder, newest first.</summary>
    public static IReadOnlyList<DiagnosticRecordingFile> Files()
    {
        var current = Current?.File;

        try
        {
            if (!Directory.Exists(Folder)) return [];

            return [.. new DirectoryInfo(Folder)
                .GetFiles("ahabal-diagnostic-*.log")
                .OrderByDescending(f => f.LastWriteTimeUtc)
                .Select(f => new DiagnosticRecordingFile(
                    f.Name,
                    f.FullName,
                    f.Length,
                    new DateTimeOffset(f.LastWriteTime),
                    string.Equals(f.FullName, current, StringComparison.OrdinalIgnoreCase)))];
        }
        catch (Exception)
        {
            return [];
        }
    }

    /// <summary>Forgets what is in memory, so a test can start from the state file. Tests only.</summary>
    internal static void ResetForTests()
    {
        lock (Gate)
        {
            _current = null;
            _loaded = false;
            _full = false;
        }
    }

    private static void WriteLocked(string area, string message)
    {
        if (_current is null || _full) return;

        var line =
            $"{DateTimeOffset.Now.ToString("yyyy-MM-dd HH:mm:ss.fff", CultureInfo.InvariantCulture)}  " +
            $"[{area}] {message.ReplaceLineEndings(" ⏎ ")}{Environment.NewLine}";

        try
        {
            if (System.IO.File.Exists(_current.File) && new FileInfo(_current.File).Length > MaxBytes)
            {
                _full = true;
                Append($"--- היומן הגיע ל‑{MaxBytes / (1024 * 1024)}MB ולא ירשום עוד. הפסיקו את ההקלטה והתחילו חדשה. ---{Environment.NewLine}");
                return;
            }
        }
        catch (Exception)
        {
        }

        Append(line);
    }

    private static void Append(string text)
    {
        if (_current is null) return;

        try
        {
            Directory.CreateDirectory(Folder);

            // Without a BOM, like portal.log, so it reads the same in every editor.
            System.IO.File.AppendAllText(_current.File, text, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        }
        catch (Exception)
        {
        }
    }

    /// <summary>Ends a recording whose time is up. True when it did.</summary>
    private static bool ExpireIfDue(DateTimeOffset now)
    {
        if (_current is null || now < _current.EndsAt) return false;

        WriteLocked("הקלטה", $"ההקלטה הסתיימה מעצמה אחרי {Lifetime.TotalDays:0} ימים.");
        _current = null;

        try
        {
            System.IO.File.Delete(StateFile);
        }
        catch (Exception)
        {
        }

        return true;
    }

    private static void LoadOnce()
    {
        if (_loaded) return;
        _loaded = true;

        try
        {
            if (!System.IO.File.Exists(StateFile)) return;

            var parts = System.IO.File.ReadAllText(StateFile).Split('\n', StringSplitOptions.TrimEntries);
            if (parts.Length < 3) return;

            var file = parts[0];

            // Only a file in our own folder. The state file is ours, but a path read from disk
            // is not where this should start appending on trust.
            if (!string.Equals(Path.GetDirectoryName(Path.GetFullPath(file)), Path.GetFullPath(Folder),
                    StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            if (!DateTimeOffset.TryParse(parts[1], CultureInfo.InvariantCulture, DateTimeStyles.None, out var started) ||
                !DateTimeOffset.TryParse(parts[2], CultureInfo.InvariantCulture, DateTimeStyles.None, out var ends))
            {
                return;
            }

            _current = new DiagnosticRecordingInfo(file, started, ends);
        }
        catch (Exception)
        {
            _current = null;
        }
    }

    private static void SaveState()
    {
        if (_current is null) return;

        try
        {
            Directory.CreateDirectory(Folder);
            System.IO.File.WriteAllText(
                StateFile,
                string.Join('\n',
                    _current.File,
                    _current.StartedAt.ToString("O", CultureInfo.InvariantCulture),
                    _current.EndsAt.ToString("O", CultureInfo.InvariantCulture)));
        }
        catch (Exception)
        {
        }
    }
}
