namespace Ahabal.Server;

/// <summary>
/// What ממשק בתי תוכנה did about one case in one sync.
/// </summary>
/// <remarks>
/// Three answers, because two of them used to be one. A case the API refused and a case the API
/// was never asked about — this installation works through national identity and has no card —
/// both end with nothing from the API, and only the first is something the API said. Reporting
/// the second as a refusal would put a sentence about the API over a case it never saw.
/// </remarks>
public enum ApiOutcome
{
    /// <summary>The API returned the case's lists.</summary>
    Answered,

    /// <summary>The API was asked and said no — 5893, 2483, and the like.</summary>
    Refused,

    /// <summary>The API was not asked: this installation has no card.</summary>
    NotUsed,
}
