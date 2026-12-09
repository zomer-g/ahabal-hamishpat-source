using System.Text.Json;
using System.Text.Json.Serialization;

using Ahabal.Core.Storage;

namespace Ahabal.Core.Updates;

/// <summary>How the last check ended. Named states, because three of them look alike as text.</summary>
public enum UpdateCheckOutcome
{
    /// <summary>This machine has never asked.</summary>
    Never = 0,

    /// <summary>The host answered and named a version this build already is, or is newer than.</summary>
    UpToDate = 1,

    /// <summary>A newer version exists and has not been fetched yet.</summary>
    Available = 2,

    /// <summary>The check did not complete. Never to be shown as <see cref="UpToDate"/>.</summary>
    Failed = 3,
}

/// <summary>
/// What this machine knows about updates, across launches.
/// </summary>
/// <remarks>
/// Plain JSON rather than the DPAPI store everything else uses. It holds nothing private —
/// a version number, a timestamp and a failure message — and it is read by a second process
/// during the apply step, so keeping it legible is worth more here than encrypting a public
/// fact. It sits beside <see cref="UpdateAccessLog"/> for the same reason: what this
/// application does about updates should be readable without this application.
/// </remarks>
public sealed class UpdateState
{
    /// <summary>When the release host was last contacted. Null means never.</summary>
    public DateTimeOffset? LastCheckAt { get; set; }

    public UpdateCheckOutcome LastOutcome { get; set; } = UpdateCheckOutcome.Never;

    /// <summary>
    /// Why the last check did not complete.
    /// </summary>
    /// <remarks>
    /// Kept separately from the outcome and never collapsed into it. A check that failed and
    /// a check that found nothing are both "no update to install", and only one of them
    /// means the installation is current — reporting the first as the second is the same
    /// failure this application refuses everywhere else: a green tick over an unanswered
    /// question.
    /// </remarks>
    public string? LastProblem { get; set; }

    /// <summary>The address contacted, so the screen can name it rather than describe it.</summary>
    public string? LastUrl { get; set; }

    /// <summary>The newest version the host has offered, whether or not it has been fetched.</summary>
    public string? OfferedVersion { get; set; }

    public string? OfferedNotes { get; set; }
    public DateTimeOffset? OfferedReleasedAt { get; set; }
    public long OfferedSizeBytes { get; set; }

    /// <summary>The version sitting downloaded, verified and unpacked, waiting for a restart.</summary>
    public string? StagedVersion { get; set; }

    public DateTimeOffset? StagedAt { get; set; }

    /// <summary>Which trusted key signed the staged version. Shown, so the trust is inspectable.</summary>
    public string? StagedKeyFingerprint { get; set; }

    /// <summary>
    /// How many launches have tried and failed to put the staged version in place.
    /// </summary>
    /// <remarks>
    /// The counter is what keeps a bad package from becoming an unopenable application. The
    /// apply step hands control to the *new* build and exits; if that build cannot run, the
    /// installed one is untouched and the next launch would try again, forever, with the
    /// window never appearing. After <see cref="MaxApplyAttempts"/> the staged version is
    /// abandoned and said so on screen.
    /// </remarks>
    public int ApplyAttempts { get; set; }

    /// <summary>Why the staged version was abandoned, when it was.</summary>
    public string? ApplyProblem { get; set; }

    /// <summary>The version that was running before the last successful apply.</summary>
    public string? PreviousVersion { get; set; }

    /// <summary>When an update was last actually installed.</summary>
    public DateTimeOffset? AppliedAt { get; set; }

    /// <summary>The version installed then, so the screen can say what changed and when.</summary>
    public string? AppliedVersion { get; set; }

    /// <summary>
    /// The last version whose "what changed" note has been shown on this machine.
    /// </summary>
    /// <remarks>
    /// Null in every state file written before the note existed, and that absence is read
    /// carefully rather than as "never seen": see <see cref="UpdateService.ReleaseNotesPending"/>.
    /// </remarks>
    public string? ReleaseNotesSeenVersion { get; set; }

    /// <summary>Two goes, and then it is the user's problem to be told about rather than repeated.</summary>
    public const int MaxApplyAttempts = 2;

    public static string FilePath => Path.Combine(AppPaths.UpdatesDirectory, "state.json");

    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        Converters = { new JsonStringEnumConverter() },
    };

    private static readonly Lock Gate = new();

    public static UpdateState Load()
    {
        try
        {
            if (!File.Exists(FilePath)) return new UpdateState();

            lock (Gate)
            {
                return JsonSerializer.Deserialize<UpdateState>(File.ReadAllText(FilePath), Json)
                       ?? new UpdateState();
            }
        }
        catch (JsonException)
        {
            // A state file we cannot read is not a reason to refuse to run, and not a reason
            // to install anything either: starting from defaults means the next check simply
            // happens again.
            return new UpdateState();
        }
        catch (IOException)
        {
            return new UpdateState();
        }
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(AppPaths.UpdatesDirectory);

            lock (Gate)
            {
                var temp = FilePath + ".tmp";
                File.WriteAllText(temp, JsonSerializer.Serialize(this, Json));
                File.Move(temp, FilePath, overwrite: true);
            }
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    /// <summary>Forgets a staged version, and why. Called when it is applied or abandoned.</summary>
    public void ClearStaged()
    {
        StagedVersion = null;
        StagedAt = null;
        StagedKeyFingerprint = null;
        ApplyAttempts = 0;
    }
}
