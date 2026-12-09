using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Ahabal.Core.Storage;

/// <summary>
/// Reads and writes JSON encrypted at rest with DPAPI, scoped to the current user.
///
/// Court documents and the metadata around them are privileged client material. DPAPI at
/// CurrentUser scope means the ciphertext can only be unwrapped by this Windows account
/// while logged in — another account on the same machine, or someone who walks off with
/// the disk, gets bytes they cannot read.
///
/// This is not a substitute for full-disk encryption and does not defend against malware
/// running as this user. It defends against the realistic case: a shared or stolen laptop.
/// </summary>
public static class ProtectedStore
{
    /// <summary>
    /// Additional entropy mixed into DPAPI. Not a secret, and not a boundary: the source is
    /// public, so any program running as this Windows user can pass the same bytes to
    /// Unprotect. It only keeps our blobs from being unwrapped by a call that passes no
    /// entropy at all. What DPAPI protects against is another account and a stolen disk —
    /// never code running as the lawyer. docs/SECURITY-AUDIT.md, S21.
    /// </summary>
    private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("Ahabal.HaMishpat.v1");

    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = false,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,

        // Case-insensitive, and not as a nicety. Files on disk outlive the shape of the
        // type that reads them: a snapshot written by an earlier build stored camelCase
        // at the top level and PascalCase inside its lists, so a case-sensitive reader
        // matched nothing, returned every property null, and the app reported a case
        // synced minutes earlier as "never synced". A store whose whole job is to survive
        // across versions must not be brittle about capitalisation.
        PropertyNameCaseInsensitive = true,
    };

    public static void Write<T>(string path, T value)
    {
        var plaintext = JsonSerializer.SerializeToUtf8Bytes(value, Json);
        var protectedBytes = ProtectedData.Protect(plaintext, Entropy, DataProtectionScope.CurrentUser);

        Directory.CreateDirectory(Path.GetDirectoryName(path)!);

        // Write to a temp file and move into place, so a crash mid-write cannot leave the
        // user with a settings file that no longer decrypts.
        var temp = path + ".tmp";
        using (var stream = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None))
        {
            stream.Write(protectedBytes);

            // To the disk, not just the OS cache, before the rename makes it the only copy.
            // A power cut between the two would otherwise leave a renamed file of zeros.
            stream.Flush(flushToDisk: true);
        }

        File.Move(temp, path, overwrite: true);
    }

    public static T? Read<T>(string path) where T : class
    {
        if (!File.Exists(path)) return null;

        try
        {
            var plaintext = ProtectedData.Unprotect(
                File.ReadAllBytes(path), Entropy, DataProtectionScope.CurrentUser);
            return JsonSerializer.Deserialize<T>(plaintext, Json);
        }
        catch (CryptographicException)
        {
            // Written by a different Windows account, or the profile's master key changed.
            // Returning null restarts from defaults rather than blocking the app on a file
            // the user cannot do anything about — but the file is set aside first, because
            // every caller treats null as empty and its next save would overwrite it.
            KeepUnreadable(path);
            return null;
        }
        catch (JsonException)
        {
            KeepUnreadable(path);
            return null;
        }
    }

    /// <summary>
    /// Copies a file that could not be read to a name next to it, once per distinct content.
    /// </summary>
    /// <remarks>
    /// "A bad read does not delete a good one" (docs/STATUS.md §7). A file that fails to
    /// decrypt today may decrypt tomorrow — after the profile's keys are restored, or on the
    /// account that wrote it — and a save that overwrote it would make that impossible.
    /// Named by a hash of its bytes, so a file read a thousand times is kept once and a second,
    /// different failure is kept as well. Best effort: failing to keep the copy must not turn
    /// a recoverable read into a crash. docs/SECURITY-AUDIT.md, S12.
    /// </remarks>
    internal static string? KeepUnreadable(string path)
    {
        try
        {
            var bytes = File.ReadAllBytes(path);
            var tag = Convert.ToHexString(SHA256.HashData(bytes).AsSpan(0, 6)).ToLowerInvariant();
            var kept = $"{path}.unreadable-{tag}";

            if (!File.Exists(kept)) File.WriteAllBytes(kept, bytes);
            return kept;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>Encrypts an arbitrary byte payload, e.g. a cached document.</summary>
    public static byte[] ProtectBytes(byte[] plaintext) =>
        ProtectedData.Protect(plaintext, Entropy, DataProtectionScope.CurrentUser);

    public static byte[] UnprotectBytes(byte[] ciphertext) =>
        ProtectedData.Unprotect(ciphertext, Entropy, DataProtectionScope.CurrentUser);
}
