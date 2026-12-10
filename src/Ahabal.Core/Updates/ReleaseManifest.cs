using System.Diagnostics.CodeAnalysis;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Ahabal.Core.Updates;

/// <summary>The package a manifest points at.</summary>
/// <param name="Url">Where to fetch it. HTTPS only — see <see cref="ReleaseManifest.Parse"/>.</param>
/// <param name="SizeBytes">Its exact length, so a download can be bounded before it starts.</param>
/// <param name="Sha256">Its digest, in lower-case hex. The only thing that decides whether the
/// bytes that arrived are the bytes that were signed for.</param>
public sealed record ReleasePackage(
    [property: JsonPropertyName("url")] string Url,
    [property: JsonPropertyName("sizeBytes")] long SizeBytes,
    [property: JsonPropertyName("sha256")] string Sha256);

/// <summary>
/// What the release host says the newest version is.
/// </summary>
/// <remarks>
/// Only ever constructed from bytes whose signature has already been verified — see
/// <see cref="ManifestSignature"/>. Every field is therefore something the author of the
/// application asserted, rather than something the host or the network offered.
/// </remarks>
public sealed record ReleaseManifest(
    [property: JsonPropertyName("schema")] int Schema,
    [property: JsonPropertyName("version")] string Version,
    [property: JsonPropertyName("releasedAt")] DateTimeOffset? ReleasedAt,
    [property: JsonPropertyName("notes")] string? Notes,
    [property: JsonPropertyName("package")] ReleasePackage Package,
    [property: JsonPropertyName("expiresAt")] DateTimeOffset? ExpiresAt = null,
    [property: JsonPropertyName("product")] string? Product = null,
    [property: JsonPropertyName("channel")] string? Channel = null)
{
    /// <summary>The product every manifest this build accepts names. See <see cref="Product"/>.</summary>
    public const string ExpectedProduct = "ahabal";

    /// <summary>The one channel there is.</summary>
    public const string ExpectedChannel = "stable";

    /// <summary>
    /// Whether this manifest is past the date its author said it stops being true.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Without an expiry, an old manifest is valid forever. Whoever controls the release
    /// repository — or the feed address — could keep serving the manifest of a version every
    /// installation already has, and every installation would say "up to date" while a fix
    /// it needed was never offered: a freeze, which no signature check notices, because the
    /// manifest is genuine. docs/SECURITY-AUDIT.md, S7.
    /// </para>
    /// <para>
    /// The expiry is inside the signed bytes, so it cannot be extended by anyone without the
    /// key. <c>release.ps1 -Resign</c> re-signs the current manifest with a new expiry when no
    /// version has been released for a while.
    /// </para>
    /// </remarks>
    public bool IsExpired(DateTimeOffset now) => ExpiresAt is not { } expires || now > expires;

    /// <summary>The schema this build understands. A manifest declaring another is refused.</summary>
    public const int SupportedSchema = 1;

    /// <summary>
    /// The largest package this build will agree to download, whatever the manifest claims.
    /// </summary>
    /// <remarks>
    /// The application publishes at roughly 75MB, so 400MB is generous by a wide margin and
    /// still bounds the damage from a manifest that says four terabytes — which would
    /// otherwise be a signed instruction to fill the lawyer's disk. Signed input is
    /// trustworthy, not infallible; a typo in a release script is the realistic case.
    /// </remarks>
    public const long MaxPackageBytes = 400L * 1024 * 1024;

    /// <summary>The version as a comparable value. Null when the manifest's text is not one.</summary>
    public System.Version? ParsedVersion =>
        System.Version.TryParse(Version, out var parsed) ? Normalise(parsed) : null;

    /// <summary>
    /// Reads a manifest, refusing anything it cannot fully make sense of.
    /// </summary>
    /// <remarks>
    /// Every rule here rejects rather than repairs, and that is the point. This object
    /// decides what code gets copied over an installed application; a parser that filled in
    /// a plausible default for a field it could not read would be inventing part of that
    /// decision. A manifest that is wrong in any respect is a manifest whose author did not
    /// mean what this machine is about to do with it.
    /// </remarks>
    /// <param name="problem">Why it was refused, in words the settings screen can show.</param>
    public static bool TryParse(
        ReadOnlySpan<byte> bytes,
        [NotNullWhen(true)] out ReleaseManifest? manifest,
        [NotNullWhen(false)] out string? problem)
    {
        manifest = null;

        ReleaseManifest? parsed;
        try
        {
            parsed = JsonSerializer.Deserialize(bytes, ReleaseManifestJson.Default.ReleaseManifest);
        }
        catch (JsonException)
        {
            problem = "קובץ פרטי הגרסה אינו JSON תקין.";
            return false;
        }

        if (parsed is null)
        {
            problem = "קובץ פרטי הגרסה ריק.";
            return false;
        }

        if (parsed.Schema != SupportedSchema)
        {
            // Forward-compatibility deliberately absent. A later schema may mean something
            // this build would apply incorrectly, and "apply the parts I recognise" is how
            // an update mechanism installs half of an intention.
            problem =
                $"קובץ פרטי הגרסה כתוב בתסדיר {parsed.Schema}, והתוכנה הזו מכירה תסדיר " +
                $"{SupportedSchema} בלבד. יש להתקין גרסה חדשה ידנית.";
            return false;
        }

        if (parsed.ParsedVersion is null)
        {
            problem = $"מספר הגרסה בקובץ ('{parsed.Version}') אינו מספר גרסה תקין.";
            return false;
        }

        var package = parsed.Package;
        if (package is null)
        {
            problem = "קובץ פרטי הגרסה אינו מציין חבילה להורדה.";
            return false;
        }

        if (!Uri.TryCreate(package.Url, UriKind.Absolute, out var url) ||
            url.Scheme != Uri.UriSchemeHttps)
        {
            // HTTPS is required even though the signature is what establishes trust. The
            // signature says the package is genuine; it says nothing about who watched it
            // being fetched, and a plain-HTTP download tells anyone on the path which
            // version of a legal-practice tool this machine runs.
            problem = "כתובת החבילה בקובץ פרטי הגרסה אינה כתובת https תקינה.";
            return false;
        }

        if (package.SizeBytes is <= 0 or > MaxPackageBytes)
        {
            problem =
                $"גודל החבילה בקובץ פרטי הגרסה ({package.SizeBytes} בתים) אינו סביר, " +
                "והורדה לא תתחיל.";
            return false;
        }

        if (!IsSha256Hex(package.Sha256))
        {
            problem = "טביעת האצבע של החבילה בקובץ פרטי הגרסה אינה SHA-256 תקין.";
            return false;
        }

        // Bound to this product and this channel, and to a date. All three are in the signed
        // bytes. A manifest without them is one written before they existed — exactly the
        // manifest a replay would use — and it is refused rather than read as "up to date".
        if (!string.Equals(parsed.Product, ExpectedProduct, StringComparison.Ordinal)
            || !string.Equals(parsed.Channel, ExpectedChannel, StringComparison.Ordinal))
        {
            problem = "קובץ פרטי הגרסה אינו מיועד לתוכנה הזו או לערוץ העדכונים שלה.";
            return false;
        }

        if (parsed.ExpiresAt is null)
        {
            problem = "לקובץ פרטי הגרסה אין תאריך תפוגה, ולכן אי אפשר לדעת שהוא עדכני.";
            return false;
        }

        manifest = parsed;
        problem = null;
        return true;
    }

    /// <summary>64 lower-case hex characters, and nothing else.</summary>
    private static bool IsSha256Hex(string? value)
    {
        if (value is not { Length: 64 }) return false;

        foreach (var c in value)
        {
            if (c is not (>= '0' and <= '9' or >= 'a' and <= 'f')) return false;
        }

        return true;
    }

    /// <summary>
    /// Fills in the parts of a version that were left off, so two of them compare.
    /// </summary>
    /// <remarks>
    /// <c>Version.Parse("0.2")</c> leaves Build and Revision at -1, and a -1 sorts below 0 —
    /// so an unnormalised "0.2" would read as older than "0.2.0", and a manifest announcing
    /// a new minor version would be silently discarded as a downgrade.
    /// </remarks>
    internal static System.Version Normalise(System.Version version) =>
        new(version.Major, version.Minor, Math.Max(version.Build, 0), Math.Max(version.Revision, 0));
}

/// <summary>
/// The manifest's parser, generated at build time.
/// </summary>
/// <remarks>
/// Generated rather than reflected, because the update helper (src/Ahabal.Updater) is compiled
/// ahead of time to native code and has no reflection to read a type with. The rules are the
/// ones the manifest has always been read by: case-insensitive names, no comments and no
/// trailing commas — anything this build does not know about is a field from a later
/// schema, and the schema check decides whether that is acceptable, not the parser.
/// </remarks>
[JsonSourceGenerationOptions(
    PropertyNameCaseInsensitive = true,
    ReadCommentHandling = JsonCommentHandling.Disallow,
    AllowTrailingCommas = false)]
[JsonSerializable(typeof(ReleaseManifest))]
internal sealed partial class ReleaseManifestJson : JsonSerializerContext;
