using System.IO.Compression;

using Ahabal.Core.Updates;

using Xunit;

namespace Ahabal.Core.Tests;

/// <summary>
/// Unpacking a package and putting it over an installation.
/// </summary>
/// <remarks>
/// The half of the update that runs with no network and no signature left to check, and the
/// half where a wrong rule shows up as a missing file months later rather than as an error.
/// </remarks>
[Collection(UpdateStateBound.Name)]
public class UpdateApplyTests : IDisposable
{
    private readonly string _root =
        Path.Combine(Path.GetTempPath(), "ahabal-apply", Guid.NewGuid().ToString("N"));

    public UpdateApplyTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        GC.SuppressFinalize(this);
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    private string Dir(string name)
    {
        var path = Path.Combine(_root, name);
        Directory.CreateDirectory(path);
        return path;
    }

    private static void Write(string directory, string relative, string content)
    {
        var path = Path.Combine(directory, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
    }

    [Fact]
    public void Mirroring_replaces_files_the_package_carries()
    {
        var package = Dir("package");
        var installed = Dir("installed");

        Write(package, "AhabalHaMishpat.exe", "new");
        Write(installed, "AhabalHaMishpat.exe", "old");

        UpdateApplier.Mirror(package, installed);

        Assert.Equal("new", File.ReadAllText(Path.Combine(installed, "AhabalHaMishpat.exe")));
    }

    [Fact]
    public void Mirroring_removes_the_previous_web_bundles()
    {
        // The reason the subtree is mirrored rather than merged. Vite names every bundle by
        // a hash of its contents, so each release brings new names and leaves the old ones
        // in place — a folder that grows for ever, and in which nothing but index.html says
        // which bundle the running application actually loaded.
        var package = Dir("package");
        var installed = Dir("installed");

        Write(package, "wwwroot/assets/index-NEW.js", "new");
        Write(installed, "wwwroot/assets/index-OLD.js", "old");

        UpdateApplier.Mirror(package, installed);

        Assert.True(File.Exists(Path.Combine(installed, "wwwroot", "assets", "index-NEW.js")));
        Assert.False(File.Exists(Path.Combine(installed, "wwwroot", "assets", "index-OLD.js")));
    }

    [Fact]
    public void Mirroring_leaves_alone_a_root_file_the_package_knows_nothing_about()
    {
        // Add-at-the-root is deliberate. The install directory holds things this program did
        // not put there — a README from an earlier install, the demo launcher, whatever the
        // lawyer dropped in — and not recognising a file is not a reason to delete it.
        var package = Dir("package");
        var installed = Dir("installed");

        Write(package, "AhabalHaMishpat.exe", "new");
        Write(installed, "קרא אותי.txt", "a note from a previous install");

        UpdateApplier.Mirror(package, installed);

        Assert.True(File.Exists(Path.Combine(installed, "קרא אותי.txt")));
    }

    [Fact]
    public void Mirroring_creates_a_directory_the_installation_did_not_have()
    {
        var package = Dir("package");
        var installed = Dir("installed");

        Write(package, "wwwroot/index.html", "<!doctype html>");

        UpdateApplier.Mirror(package, installed);

        Assert.True(File.Exists(Path.Combine(installed, "wwwroot", "index.html")));
    }

    [Fact]
    public void Mirroring_replaces_a_read_only_file()
    {
        // The archive marks its documents read-only on purpose, and a file in the install
        // directory carrying the same attribute would otherwise stop an update dead.
        var package = Dir("package");
        var installed = Dir("installed");

        Write(package, "AhabalHaMishpat.exe", "new");
        Write(installed, "AhabalHaMishpat.exe", "old");
        File.SetAttributes(Path.Combine(installed, "AhabalHaMishpat.exe"), FileAttributes.ReadOnly);

        UpdateApplier.Mirror(package, installed);

        Assert.Equal("new", File.ReadAllText(Path.Combine(installed, "AhabalHaMishpat.exe")));
    }

    [Fact]
    public void An_archive_that_writes_outside_its_directory_is_refused()
    {
        // Reached only after the package has matched a signed digest, so these bytes are the
        // author's. The check is unconditional anyway: verification says who wrote the
        // archive, not what the archive does, and those are different questions.
        var archive = Path.Combine(_root, "evil.zip");

        using (var zip = ZipFile.Open(archive, ZipArchiveMode.Create))
        {
            var entry = zip.CreateEntry("../../escaped.txt");
            using var writer = new StreamWriter(entry.Open());
            writer.Write("outside");
        }

        var thrown = Assert.Throws<InvalidDataException>(
            () => UpdatePackage.Unpack(archive, Dir("staging")));

        Assert.Contains("מחוץ", thrown.Message);
        Assert.False(File.Exists(Path.Combine(_root, "escaped.txt")));
    }

    [Fact]
    public void Unpacking_clears_whatever_an_interrupted_attempt_left_behind()
    {
        var archive = Path.Combine(_root, "package.zip");
        var staging = Dir("staging");

        Write(staging, "leftover-from-a-failed-attempt.js", "half a version");

        using (var zip = ZipFile.Open(archive, ZipArchiveMode.Create))
        {
            using var writer = new StreamWriter(zip.CreateEntry("wwwroot/index.html").Open());
            writer.Write("<!doctype html>");
        }

        UpdatePackage.Unpack(archive, staging);

        // Merging into it would produce a staging folder that is neither version — and the
        // one thing worse than an update that fails is an update that half-succeeds.
        Assert.False(File.Exists(Path.Combine(staging, "leftover-from-a-failed-attempt.js")));
        Assert.True(File.Exists(Path.Combine(staging, "wwwroot", "index.html")));
    }

    [Fact]
    public void A_package_with_no_executable_is_not_installable()
    {
        var staging = Dir("staging");
        Write(staging, "wwwroot/index.html", "<!doctype html>");

        // The application replaces itself by handing control to the staged executable, so a
        // package without one is a launch that exits and never comes back. Cheaper to notice
        // while there is still a working installation and a screen to say so on.
        Assert.False(UpdatePackage.LooksInstallable(staging, "AhabalHaMishpat.exe"));

        Write(staging, "AhabalHaMishpat.exe", "an executable");
        Assert.True(UpdatePackage.LooksInstallable(staging, "AhabalHaMishpat.exe"));
    }

    [Fact]
    public void A_launch_with_nothing_waiting_sweeps_up_the_version_already_installed()
    {
        // Caught by running the real handover end to end: the install leaves the unpacked
        // package behind, because the process doing the installing is running out of it and
        // cannot delete its own executable. Nothing then removed it — 76MB per update,
        // accumulating in the same directory as the case archive, for ever.
        Directory.CreateDirectory(UpdatePackage.StagingDirectory);
        File.WriteAllText(
            Path.Combine(UpdatePackage.StagingDirectory, "AhabalHaMishpat.exe"), "an installed version");

        var state = UpdateState.Load();
        state.ClearStaged();
        state.Save();

        Assert.False(UpdateApplier.ShouldHandOff(_root, out _));
        Assert.False(Directory.Exists(UpdatePackage.StagingDirectory));
    }

    [Fact]
    public async Task The_digest_of_a_package_is_the_hex_a_manifest_carries()
    {
        var file = Path.Combine(_root, "package.zip");
        await File.WriteAllTextAsync(file, "hello");

        var digest = await UpdatePackage.Sha256Async(file);

        Assert.Equal(64, digest.Length);
        Assert.Equal(digest.ToLowerInvariant(), digest);
        Assert.Equal(
            "2cf24dba5fb0a30e26e83b2ac5b9e29e1b161e5c1fa7425e73043362938b9824", digest);
    }
}
