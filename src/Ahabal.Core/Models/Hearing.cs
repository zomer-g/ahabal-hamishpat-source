namespace Ahabal.Core.Models;

/// <summary>Where a hearing record came from. The UI must say which.</summary>
public enum HearingSource
{
    /// <summary>MeetingSI.GetSittingsByCaseID — the real thing, including future hearings.</summary>
    Sittings,

    /// <summary>
    /// Derived from ProtocolListSI. A protocol exists because a hearing was held and
    /// recorded, so this yields past hearings only — never anything scheduled ahead.
    /// </summary>
    Protocol,

    /// <summary>Entered by the user, to cover what the API cannot give us yet.</summary>
    Manual,
}

/// <summary>
/// One hearing on the calendar.
///
/// Two sources feed this type and they are not equivalent. Until MeetingSI is unlocked
/// the calendar shows only hearings reconstructed from protocols — i.e. the past. A
/// calendar that quietly showed an empty next month would read as "no hearings scheduled",
/// which is a dangerous thing for a legal tool to imply, so <see cref="Source"/> travels
/// with every record and the UI states it plainly.
/// </summary>
public sealed record Hearing
{
    public required string Id { get; init; }
    public required HearingSource Source { get; init; }

    /// <summary>Local date and time as the court recorded it, offset preserved.</summary>
    public required DateTimeOffset StartsAt { get; init; }

    /// <summary>
    /// True when only a date is known and the time is not meaningful. Protocol-derived
    /// records carry a signature timestamp, which is when the protocol was signed — not
    /// when the hearing sat. Rendering that as a start time would be an invention.
    /// </summary>
    public bool TimeIsApproximate { get; init; }

    public Coded SittingType { get; init; } = Coded.None;
    public string? Judge { get; init; }
    public long? DocumentId { get; init; }
    public string? CaseStorageKey { get; init; }

    public static Hearing FromProtocol(Protocol protocol, string caseStorageKey) => new()
    {
        Id = $"protocol-{protocol.DecisionId}",
        Source = HearingSource.Protocol,
        StartsAt = protocol.SignedAt ?? DateTimeOffset.MinValue,
        // The date is the protocol's signature date, which is close to the hearing date
        // but is not it. Marked approximate rather than presented as a start time.
        TimeIsApproximate = true,
        SittingType = protocol.SittingType,
        Judge = protocol.SignedBy,
        DocumentId = protocol.DocumentId,
        CaseStorageKey = caseStorageKey,
    };
}
