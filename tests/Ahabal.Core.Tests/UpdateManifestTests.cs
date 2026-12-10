using System.Security.Cryptography;
using System.Text;

using Ahabal.Core.Updates;

using Xunit;

namespace Ahabal.Core.Tests;

/// <summary>
/// What the update channel refuses, which is the half worth pinning down.
/// </summary>
/// <remarks>
/// This mechanism can put executable code on a machine that holds a smart card and
/// privileged court documents. Every test here is a way in that has to stay closed, so they
/// are written as "this is rejected" rather than "this is accepted" — an accidental
/// loosening shows up as a failing test rather than as a feature that keeps working.
/// </remarks>
public class UpdateManifestTests
{
    /// <summary>A throwaway signing key, so no test depends on what a build happens to trust.</summary>
    private static (ECDsa Key, string PublicBase64) NewKey()
    {
        var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        return (key, Convert.ToBase64String(key.ExportSubjectPublicKeyInfo()));
    }

    private static string Sign(ECDsa key, byte[] payload) =>
        Convert.ToBase64String(key.SignData(
            payload, HashAlgorithmName.SHA256,
            DSASignatureFormat.IeeeP1363FixedFieldConcatenation));

    private static byte[] Manifest(
        string version = "9.9.9",
        string url = "https://example.invalid/ahabal.zip",
        long size = 1024,
        string? sha256 = null,
        int schema = 1,
        string extra = "\"expiresAt\": \"2099-01-01T00:00:00+02:00\", \"product\": \"ahabal\", \"channel\": \"stable\",") =>
        Encoding.UTF8.GetBytes($$"""
        {
          "schema": {{schema}},
          "version": "{{version}}",
          "releasedAt": "2026-09-01T10:00:00+03:00",
          {{extra}}
          "notes": "בדיקה",
          "package": {
            "url": "{{url}}",
            "sizeBytes": {{size}},
            "sha256": "{{sha256 ?? new string('a', 64)}}"
          }
        }
        """);

    [Fact]
    public void A_manifest_signed_by_a_trusted_key_verifies()
    {
        var (key, publicKey) = NewKey();
        var bytes = Manifest();

        var result = ManifestSignature.Verify(bytes, Sign(key, bytes), [publicKey]);

        Assert.True(result.Verified);
        Assert.Equal(ReleaseKeys.Fingerprint(publicKey), result.KeyFingerprint);
    }

    [Fact]
    public void A_manifest_altered_after_signing_is_refused()
    {
        var (key, publicKey) = NewKey();
        var signature = Sign(key, Manifest(version: "9.9.9"));

        // The version the signature covers, changed. This is the attack the signature
        // exists for: a real release, re-pointed at a different payload.
        var tampered = Manifest(version: "9.9.9", url: "https://elsewhere.invalid/x.zip");

        Assert.False(ManifestSignature.Verify(tampered, signature, [publicKey]).Verified);
    }

    [Fact]
    public void A_manifest_signed_by_an_untrusted_key_is_refused()
    {
        var (attacker, _) = NewKey();
        var (_, ours) = NewKey();
        var bytes = Manifest();

        var result = ManifestSignature.Verify(bytes, Sign(attacker, bytes), [ours]);

        Assert.False(result.Verified);
        Assert.Null(result.KeyFingerprint);
    }

    [Fact]
    public void Any_of_several_trusted_keys_may_sign_it()
    {
        // Rotation has to be possible without stranding installations that have not updated
        // yet: the new key ships alongside the old, and only later does the old one go.
        var (retiring, retiringPublic) = NewKey();
        var (incoming, incomingPublic) = NewKey();
        var bytes = Manifest();

        Assert.True(ManifestSignature
            .Verify(bytes, Sign(retiring, bytes), [retiringPublic, incomingPublic]).Verified);
        Assert.True(ManifestSignature
            .Verify(bytes, Sign(incoming, bytes), [retiringPublic, incomingPublic]).Verified);
    }

    [Fact]
    public void With_no_trusted_key_nothing_verifies()
    {
        var (key, _) = NewKey();
        var bytes = Manifest();

        // A build with no key compiled in must not be a build that accepts anything. This is
        // the default state of the source tree, so it is the one most likely to ship by
        // accident.
        Assert.False(ManifestSignature.Verify(bytes, Sign(key, bytes), []).Verified);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("not base64 at all !!")]
    public void A_missing_or_malformed_signature_is_refused(string? signature)
    {
        var (_, publicKey) = NewKey();
        Assert.False(ManifestSignature.Verify(Manifest(), signature, [publicKey]).Verified);
    }

    [Fact]
    public void A_well_formed_manifest_parses()
    {
        Assert.True(ReleaseManifest.TryParse(Manifest(version: "1.2.3"), out var manifest, out _));
        Assert.Equal("1.2.3", manifest.Version);
        Assert.Equal(new Version(1, 2, 3, 0), manifest.ParsedVersion);
    }

    [Fact]
    public void A_package_served_over_plain_http_is_refused()
    {
        // The signature is what establishes trust, so this is not about tampering — it is
        // about not announcing over the wire which version of a legal-practice tool a given
        // machine is running.
        Assert.False(ReleaseManifest.TryParse(
            Manifest(url: "http://example.invalid/ahabal.zip"), out _, out var problem));
        Assert.Contains("https", problem);
    }

    [Theory]
    [InlineData("file:///C:/windows/system32/x.zip")]
    [InlineData("ftp://example.invalid/x.zip")]
    [InlineData("not a url")]
    public void A_package_url_that_is_not_https_is_refused(string url)
    {
        Assert.False(ReleaseManifest.TryParse(Manifest(url: url), out _, out _));
    }

    [Fact]
    public void A_manifest_from_a_later_schema_is_refused_rather_than_partly_understood()
    {
        Assert.False(ReleaseManifest.TryParse(Manifest(schema: 2), out _, out var problem));
        Assert.Contains("תסדיר", problem);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(4L * 1024 * 1024 * 1024)]
    public void An_implausible_package_size_is_refused(long size)
    {
        // A signed manifest is trustworthy, not infallible. The realistic case is a typo in
        // a release script, and the cost of believing it is the lawyer's disk.
        Assert.False(ReleaseManifest.TryParse(Manifest(size: size), out _, out _));
    }

    [Theory]
    [InlineData("")]
    [InlineData("abc")]
    [InlineData("ZZZZ0000000000000000000000000000000000000000000000000000000000ZZ")]
    public void A_digest_that_is_not_sha256_is_refused(string digest)
    {
        Assert.False(ReleaseManifest.TryParse(Manifest(sha256: digest), out _, out _));
    }

    [Fact]
    public void A_version_with_fewer_parts_still_compares_as_the_larger_release()
    {
        // Version.Parse leaves the missing components at -1, which sorts below 0 — so
        // unnormalised, "0.2" would read as older than "0.1.0" and a real release would be
        // discarded as a downgrade.
        Assert.True(ReleaseManifest.TryParse(Manifest(version: "0.2"), out var manifest, out _));
        Assert.True(manifest.ParsedVersion > ReleaseManifest.Normalise(new Version(0, 1, 9)));
    }

    [Fact]
    public void A_version_that_is_not_a_version_is_refused()
    {
        Assert.False(ReleaseManifest.TryParse(Manifest(version: "אחרון"), out _, out _));
    }

    [Fact]
    public void The_manifest_is_verified_as_bytes_before_it_is_parsed()
    {
        // Not a behaviour test so much as a statement of the ordering: bytes that are not
        // valid JSON still verify, because verification does not depend on parsing. That is
        // what lets the caller refuse to hand unverified input to a parser at all.
        var (key, publicKey) = NewKey();
        var garbage = Encoding.UTF8.GetBytes("{ this is not json");

        Assert.True(ManifestSignature.Verify(garbage, Sign(key, garbage), [publicKey]).Verified);
        Assert.False(ReleaseManifest.TryParse(garbage, out _, out _));
    }

    [Theory]
    [InlineData("\"product\": \"ahabal\", \"channel\": \"stable\",")]
    [InlineData("\"expiresAt\": \"2099-01-01T00:00:00+02:00\", \"channel\": \"stable\",")]
    [InlineData("\"expiresAt\": \"2099-01-01T00:00:00+02:00\", \"product\": \"ahabal\",")]
    [InlineData("\"expiresAt\": \"2099-01-01T00:00:00+02:00\", \"product\": \"other\", \"channel\": \"stable\",")]
    [InlineData("\"expiresAt\": \"2099-01-01T00:00:00+02:00\", \"product\": \"ahabal\", \"channel\": \"beta\",")]
    [InlineData("")]
    public void A_manifest_without_an_expiry_or_for_another_product_or_channel_is_refused(string extra)
    {
        // A manifest from before these fields existed is exactly what a replay would serve.
        // docs/SECURITY-AUDIT.md, S7.
        Assert.False(ReleaseManifest.TryParse(Manifest(extra: extra), out _, out var problem));
        Assert.NotNull(problem);
    }

    [Fact]
    public void Expiry_is_judged_against_the_clock()
    {
        Assert.True(ReleaseManifest.TryParse(
            Manifest(extra: "\"expiresAt\": \"2026-01-01T00:00:00+02:00\", \"product\": \"ahabal\", \"channel\": \"stable\","),
            out var manifest, out _));

        Assert.False(manifest.IsExpired(new DateTimeOffset(2025, 12, 31, 0, 0, 0, TimeSpan.FromHours(2))));
        Assert.True(manifest.IsExpired(new DateTimeOffset(2026, 1, 2, 0, 0, 0, TimeSpan.FromHours(2))));
    }
}

/// <summary>What the package archive refuses to unpack, whatever its signature says.</summary>
public sealed class PackageArchiveLimitTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"ahabal-zip-{Guid.NewGuid():N}");

    public PackageArchiveLimitTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch (IOException) { }
    }

    private string Zip(params string[] names)
    {
        var path = Path.Combine(_root, $"{Guid.NewGuid():N}.zip");
        using var archive = System.IO.Compression.ZipFile.Open(path, System.IO.Compression.ZipArchiveMode.Create);
        foreach (var name in names)
        {
            using var writer = new StreamWriter(archive.CreateEntry(name).Open());
            writer.Write("x");
        }
        return path;
    }

    [Theory]
    [InlineData("AhabalHaMishpat.exe:payload")]
    [InlineData("../escaped.txt")]
    public void An_entry_that_is_not_a_plain_file_inside_the_folder_is_refused(string name) =>
        Assert.Throws<InvalidDataException>(() =>
            PackageArchive.Unpack(Zip("wwwroot/index.html", name), Path.Combine(_root, "out")));

    [Fact]
    public void An_ordinary_package_unpacks()
    {
        var target = PackageArchive.Unpack(Zip("AhabalHaMishpat.exe", "AhabalUpdater.exe", "wwwroot/index.html"), Path.Combine(_root, "ok"));

        Assert.True(PackageArchive.LooksInstallable(target, ElevatedUpdate.InstalledExecutableName));
        Assert.True(File.Exists(Path.Combine(target, ElevatedUpdate.HelperExecutableName)));
    }

    [Fact]
    public void The_application_and_the_helper_agree_on_the_executable_name() =>
        Assert.Equal(UpdateService.InstalledExecutableName, ElevatedUpdate.InstalledExecutableName);
}
