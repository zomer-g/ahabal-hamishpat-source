using System.Text.Json;

using Ahabal.Core.Storage;

namespace Ahabal.Core.Portal;

/// <summary>What one national-identity sign-in window produced.</summary>
/// <param name="Completed">
/// The window came back to a court application page on its own. False when it was closed, timed
/// out or was cancelled — none of which says anything about נט המשפט.
/// </param>
/// <param name="LandingUrl">Where it settled. Kept whole only in memory; recorded without its query.</param>
/// <param name="IdentitySelectorPresent">
/// Whether the settled page carries the identity selector. Null when it could not be asked.
/// </param>
/// <param name="IdentityOptions">How many identities the selector offers, when it is there.</param>
/// <param name="Route">Every address the window passed through, in order.</param>
/// <param name="Problem">Why it did not complete, in words a screen can show.</param>
public sealed record NationalIdSignInOutcome(
    bool Completed,
    string? LandingUrl,
    string? Title,
    bool? IdentitySelectorPresent,
    int? IdentityOptions,
    IReadOnlyList<string> Route,
    string? Problem);

/// <summary>
/// What a national-identity sign-in was seen to do, kept so the first live one can be read back.
/// </summary>
/// <remarks>
/// The gate before anything collects in this mode. Where הזדהות לאומית lands has not been
/// observed; this is the record of the first time it is, and it is what the verified root in
/// <see cref="PortalRoots.VerifiedNationalIdRoots"/> gets written from.
///
/// **No secrets and nothing personal.** Addresses are kept as scheme, host and path — the query,
/// where a SAML request or a token would travel, is dropped before anything is written. The
/// identities are counted, not named. Plain JSON, because a record that cannot be read without the
/// program that wrote it is a record that has to be taken on trust.
/// </remarks>
public sealed record NationalIdDiscovery(
    DateTimeOffset At,
    bool Completed,
    string State,
    string Reason,
    string? LandingRoot,
    string? LandingPage,
    string? Title,
    bool? IdentitySelectorPresent,
    int? IdentityOptions,
    IReadOnlyList<string> Route,
    string? SecuredHomeLanding = null,
    bool? SecuredHomeSelector = null,
    string? SecuredHomeProblem = null)
{
    public static string FilePath => Path.Combine(AppPaths.Root, "portal", "nationalid-discovery.json");

    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    /// <summary>The record of one outcome, with every address stripped of its query.</summary>
    public static NationalIdDiscovery From(
        NationalIdSignInOutcome outcome, PortalSessionReading reading, DateTimeOffset at) => new(
        at,
        outcome.Completed,
        reading.State.ToString(),
        outcome.Problem ?? reading.Reason,
        reading.LandingRoot,
        PortalAddress.WithoutQuery(outcome.LandingUrl),
        outcome.Title,
        outcome.IdentitySelectorPresent,
        outcome.IdentityOptions,
        [.. outcome.Route.Select(PortalAddress.WithoutQuery).OfType<string>()]);

    public void Save()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
        File.WriteAllText(FilePath, JsonSerializer.Serialize(this, Json));
    }

    public string ToJson() => JsonSerializer.Serialize(this, Json);

    /// <summary>The last record, or null when there is none or it cannot be read.</summary>
    public static NationalIdDiscovery? Load()
    {
        try
        {
            return File.Exists(FilePath)
                ? JsonSerializer.Deserialize<NationalIdDiscovery>(File.ReadAllText(FilePath), Json)
                : null;
        }
        catch (JsonException)
        {
            return null;
        }
        catch (IOException)
        {
            return null;
        }
    }
}

/// <summary>Addresses, as they may be written down.</summary>
public static class PortalAddress
{
    /// <summary>
    /// Scheme, host and path — nothing after them. Null for anything that is not a web address.
    /// </summary>
    /// <remarks>
    /// A sign-in passes a SAML request, a relay state and sometimes a token in the query. None of
    /// that belongs in a log or a file, and the path alone says where the browser went.
    /// </remarks>
    /// <summary>
    /// A page named for a sentence on screen: its title and its file, never its address.
    /// </summary>
    /// <remarks>
    /// A whole address is one unbroken word. Put into a failure message, it pushed a narrow
    /// document column wider than the table, and told the lawyer nothing the title does not.
    /// The address itself belongs in portal.log, which already records it.
    /// </remarks>
    public static string PageName(string? address, string? title)
    {
        var file = Uri.TryCreate(address, UriKind.Absolute, out var uri)
            ? Path.GetFileName(uri.AbsolutePath)
            : null;

        return (string.IsNullOrWhiteSpace(title), string.IsNullOrWhiteSpace(file)) switch
        {
            (false, false) => $"\"{title!.Trim()}\" ({file})",
            (false, true) => $"\"{title!.Trim()}\"",
            (true, false) => file!,
            _ => "דף לא מזוהה",
        };
    }

    public static string? WithoutQuery(string? address) =>
        Uri.TryCreate(address, UriKind.Absolute, out var uri) && uri.Scheme is "https" or "http"
            ? $"{uri.Scheme}://{uri.Host.ToLowerInvariant()}{uri.AbsolutePath}"
            : null;
}
