using Ahabal.Core.Storage;

namespace Ahabal.Core.Updates;

/// <summary>
/// The two addresses an update check reads, and nothing else.
/// </summary>
/// <remarks>
/// A public repository holding only releases, separate from the source, which is private.
/// GitHub's <c>releases/latest/download/</c> is a permanent redirect onto whichever release
/// is newest, so this address never changes and no index has to be maintained: publishing a
/// release is what moves it.
///
/// Two files rather than one. The manifest is signed by a detached signature over its exact
/// bytes, so the bytes have to arrive unaltered and be verified before anything parses them
/// — see <see cref="ManifestSignature"/>. Folding the signature into the JSON would mean
/// verifying a re-serialised document instead of the document itself.
/// </remarks>
public static class UpdateFeed
{
    /// <summary>
    /// Where releases are published. Overridable per installation via
    /// <see cref="Settings.UpdateFeedUrl"/>.
    /// </summary>
    public const string DefaultBaseUrl =
        "https://github.com/zomer-g/ahabal-releases/releases/latest/download/";

    public const string ManifestFileName = "manifest.json";
    public const string SignatureFileName = "manifest.json.sig";

    /// <summary>The base address in force, given what the settings say.</summary>
    public static string BaseUrl(Settings settings) =>
        string.IsNullOrWhiteSpace(settings.UpdateFeedUrl)
            ? DefaultBaseUrl
            : settings.UpdateFeedUrl.TrimEnd('/') + "/";

    /// <summary>
    /// The manifest address, or null when the configured base is not a usable https address.
    /// </summary>
    /// <remarks>
    /// Returns null rather than throwing, and the caller reports it as a configuration
    /// problem. A typed feed address is the one setting on the update screen that can be
    /// wrong in a way that looks exactly like a server being down.
    /// </remarks>
    public static Uri? ManifestUrl(Settings settings) => Resolve(settings, ManifestFileName);

    public static Uri? SignatureUrl(Settings settings) => Resolve(settings, SignatureFileName);

    private static Uri? Resolve(Settings settings, string fileName) =>
        Uri.TryCreate(BaseUrl(settings) + fileName, UriKind.Absolute, out var url)
        && url.Scheme == Uri.UriSchemeHttps
            ? url
            : null;

    /// <summary>The host, for a sentence that names who is being contacted.</summary>
    public static string DisplayHost(Settings settings) =>
        Uri.TryCreate(BaseUrl(settings), UriKind.Absolute, out var url) ? url.Host : BaseUrl(settings);
}
