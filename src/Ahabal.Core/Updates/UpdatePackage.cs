using System.Security.Cryptography;

using Ahabal.Core.Storage;

namespace Ahabal.Core.Updates;

/// <summary>
/// The downloaded package: hashing it, and unpacking it somewhere it can be applied from.
/// </summary>
public static class UpdatePackage
{
    /// <summary>Where a verified, unpacked version waits for the launch that installs it.</summary>
    public static string StagingDirectory => Path.Combine(AppPaths.UpdatesDirectory, "staged");

    /// <summary>Where the archive is written while it downloads.</summary>
    public static string DownloadPath => Path.Combine(AppPaths.UpdatesDirectory, "download.zip");

    /// <summary>The digest of a file on disk, in the lower-case hex a manifest uses.</summary>
    public static async Task<string> Sha256Async(string path, CancellationToken ct = default)
    {
        await using var stream = File.OpenRead(path);
        var digest = await SHA256.HashDataAsync(stream, ct).ConfigureAwait(false);
        return Convert.ToHexString(digest).ToLowerInvariant();
    }

    /// <inheritdoc cref="PackageArchive.Unpack"/>
    public static string Unpack(string archivePath, string? destination = null) =>
        PackageArchive.Unpack(archivePath, destination ?? StagingDirectory);

    /// <inheritdoc cref="PackageArchive.LooksInstallable"/>
    public static bool LooksInstallable(string stagingDirectory, string executableName) =>
        PackageArchive.LooksInstallable(stagingDirectory, executableName);

    /// <summary>Removes a staged version and the archive it came from.</summary>
    public static void Discard()
    {
        try
        {
            if (Directory.Exists(StagingDirectory)) Directory.Delete(StagingDirectory, recursive: true);
            if (File.Exists(DownloadPath)) File.Delete(DownloadPath);
            ElevatedUpdate.Discard(AppPaths.UpdatesDirectory);
        }
        catch (IOException)
        {
            // Held open by the process that is applying it, or by a virus scanner. The next
            // unpack clears it, and until then the state file is what says whether a staged
            // version counts.
        }
        catch (UnauthorizedAccessException)
        {
        }
    }
}
