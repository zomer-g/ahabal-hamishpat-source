using System.Security.Cryptography;

using Ahabal.Core.Updates;

using Xunit;

namespace Ahabal.Core.Tests;

/// <summary>
/// Whether this build would actually accept what <c>scripts/release.ps1</c> just produced.
/// </summary>
/// <remarks>
/// The one agreement no unit test on either side can establish alone. The signer is a
/// PowerShell script calling a file-based C# app; the verifier is
/// <see cref="ManifestSignature"/>; and they have to concur on the curve, the hash, the
/// signature encoding, the file's exact bytes and the trusted key. Each of those is
/// individually tested and any one of them can still be wrong *between* the two — and the
/// symptom on a lawyer's machine is "the signature does not match any key", which is
/// indistinguishable from tampering.
///
/// Skipped when there is nothing in <c>artifacts/</c>, so an ordinary <c>dotnet test</c> is
/// unaffected. After a release build it runs, and it is the last thing worth seeing before
/// publishing:
///
///   .\scripts\release.ps1 -Version X.Y.Z
///   dotnet test --filter FullyQualifiedName~ReleaseArtifact
/// </remarks>
public class ReleaseArtifactTests
{
    private static string Directory =>
        Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "artifacts");

    private static string Manifest => Path.Combine(Directory, "manifest.json");
    private static string Signature => Path.Combine(Directory, "manifest.json.sig");

    private static bool Built => File.Exists(Manifest) && File.Exists(Signature);

    [SkippableFact]
    public void The_signed_manifest_verifies_against_this_builds_own_key()
    {
        Skip.IfNot(Built, "No release built. Run scripts/release.ps1 first.");

        var manifest = File.ReadAllBytes(Manifest);

        // No key list passed: this asks whether the *shipped* trust anchor accepts it, which
        // is the actual question. Passing a key here would only prove the artifacts are
        // self-consistent, which the signing script already checks for itself.
        var result = ManifestSignature.Verify(manifest, File.ReadAllText(Signature));

        Assert.True(result.Verified, result.Problem);
        Assert.Contains(result.KeyFingerprint, ReleaseKeys.Fingerprints);
    }

    [SkippableFact]
    public void And_refuses_it_once_a_single_byte_has_changed()
    {
        Skip.IfNot(Built, "No release built. Run scripts/release.ps1 first.");

        var manifest = File.ReadAllBytes(Manifest);
        // The last byte is '}'. Anything altered anywhere must break it; this is simply the
        // cheapest place to prove the signature covers the whole file rather than a prefix.
        manifest[^1] = (byte)' ';

        Assert.False(ManifestSignature.Verify(manifest, File.ReadAllText(Signature)).Verified);
    }

    [SkippableFact]
    public void The_manifest_parses_and_describes_the_package_that_was_built()
    {
        Skip.IfNot(Built, "No release built. Run scripts/release.ps1 first.");

        Assert.True(
            ReleaseManifest.TryParse(File.ReadAllBytes(Manifest), out var manifest, out var problem),
            problem);

        var package = Path.Combine(Directory, Path.GetFileName(new Uri(manifest.Package.Url).LocalPath));
        Skip.IfNot(File.Exists(package), "The package itself is not beside the manifest.");

        // The digest the manifest commits to, against the file on disk. A release whose
        // manifest describes the *previous* build — an interrupted run, a stale artifacts
        // folder — would publish a package every installation then refuses.
        using var stream = File.OpenRead(package);
        var digest = Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();

        Assert.Equal(manifest.Package.Sha256, digest);
        Assert.Equal(manifest.Package.SizeBytes, new FileInfo(package).Length);
    }
}
