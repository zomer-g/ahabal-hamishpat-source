using Ahabal.Core.Storage;

using Xunit;

namespace Ahabal.Core.Tests;

/// <summary>
/// Where the program sits, and where what it collects goes — two questions, kept apart.
/// </summary>
/// <remarks>
/// They used to be one in practice: the package is a zip, so the usual first run is out of
/// the Downloads folder, and anything derived from the executable's own folder would have
/// kept a court archive there. Downloads is a folder people empty.
/// </remarks>
public class AppLocationTests : IDisposable
{
    private readonly string _scratch =
        Path.Combine(Path.GetTempPath(), "ahabal-location", Guid.NewGuid().ToString("N"));

    public AppLocationTests() => Directory.CreateDirectory(_scratch);

    public void Dispose()
    {
        GC.SuppressFinalize(this);
        try
        {
            Directory.Delete(_scratch, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    [Fact]
    public void The_archive_does_not_live_where_the_program_happens_to_sit()
    {
        // The property the whole separation exists for. AppPaths resolves from an override,
        // a pointer file, or the default — and from none of them is the executable's own
        // directory reachable.
        Assert.DoesNotContain(
            Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory),
            AppPaths.Root,
            StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void The_pointer_stays_at_the_default_location()
    {
        // It is the fixed point the lookup starts from. A pointer that moved with the thing
        // it points at would point at nothing.
        Assert.StartsWith(AppPaths.DefaultRoot, AppPaths.LocationFile, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void A_relative_path_is_refused_rather_than_resolved()
    {
        // Resolved, it would depend on the working directory — which for a shortcut, a
        // scheduled task and a double-click are three different folders.
        Assert.NotNull(AppPaths.SetRoot("Ahabal"));
        Assert.NotNull(AppPaths.SetRoot(""));
        Assert.NotNull(AppPaths.SetRoot("   "));
    }

    [Fact]
    public void A_location_that_cannot_be_written_is_refused_at_the_moment_of_choosing()
    {
        // Not at the next launch. A path that fails then falls back to the default silently,
        // which looks exactly like the choice having been ignored.
        var problem = AppPaths.SetRoot(@"Z:\a-drive-that-is-not-there\Ahabal");

        Assert.NotNull(problem);
    }

    [Fact]
    public void The_recommended_directory_needs_no_administrator()
    {
        // Per-user, so setup never raises a UAC prompt. An installer that needs an
        // administrator is an installer a lawyer has to book their IT support for.
        Assert.StartsWith(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            AppLocation.RecommendedDirectory,
            StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void A_folder_nobody_empties_raises_no_notice()
    {
        // The counterpart to the checks below, and the more important half: a notice that
        // appears every launch is a notice nobody reads on the launch it matters.
        var info = AppLocation.Describe(_scratch.Replace(
            Path.TrimEndingDirectorySeparator(Path.GetTempPath()), @"C:\Programs", StringComparison.OrdinalIgnoreCase));

        Assert.False(info.IsTemporary);
        Assert.Null(info.Reason);
    }

    [Fact]
    public void The_recommended_location_is_reported_as_already_installed()
    {
        var info = AppLocation.Describe(AppLocation.RecommendedDirectory);

        Assert.True(info.AlreadyInstalled);
        Assert.False(info.IsTemporary);
    }

    [Theory]
    [InlineData(Environment.SpecialFolder.Desktop)]
    [InlineData(Environment.SpecialFolder.MyDocuments)]
    public void A_folder_people_tidy_is_named_as_one(Environment.SpecialFolder folder)
    {
        var root = Environment.GetFolderPath(folder);
        Skip.If(root.Length == 0, "This machine does not report that folder.");

        var info = AppLocation.Describe(Path.Combine(root, "ahabal-0.1.1-win-x64"));

        Assert.True(info.IsTemporary);
        Assert.NotNull(info.Reason);
    }

    [Fact]
    public void Running_from_a_temporary_folder_is_noticed()
    {
        var info = AppLocation.Describe(Path.Combine(Path.GetTempPath(), "ahabal-0.1.1-win-x64"));

        Assert.True(info.IsTemporary);
        Assert.Contains("זמנית", info.Reason);
    }

    [Fact]
    public void Installing_refuses_a_source_with_no_executable_in_it()
    {
        // Better here than after copying seventy megabytes to a folder that then cannot be
        // launched, which is a half-install with nothing to say for itself.
        var result = AppInstaller.Install(_scratch, Path.Combine(_scratch, "target"));

        Assert.False(result.Installed);
        Assert.Contains("קובץ ההרצה", result.Problem);
    }

    [Fact]
    public void Installing_over_the_place_it_already_runs_from_is_a_no_op()
    {
        var result = AppInstaller.Install(_scratch, _scratch);

        Assert.True(result.Installed);
        Assert.Null(result.Problem);
    }

    [Fact]
    public void Installing_into_a_parent_of_the_source_is_refused()
    {
        // It would copy the folder into a directory containing itself and recurse. Not a
        // realistic click; the failure it produces — a disk filling up — is worth one check.
        var nested = Path.Combine(_scratch, "app");
        Directory.CreateDirectory(nested);
        File.WriteAllText(Path.Combine(nested, "AhabalHaMishpat.exe"), "an executable");

        var result = AppInstaller.Install(nested, _scratch);

        Assert.False(result.Installed);
        Assert.Contains("מכילה את התוכנה", result.Problem);
    }

    [Fact]
    public void Installing_copies_the_program_without_removing_the_original()
    {
        // A copy, not a move. The folder left behind is the one this process is executing
        // from, and deleting a folder the lawyer unzipped themselves is not this program's
        // decision.
        var from = Path.Combine(_scratch, "downloads");
        var to = Path.Combine(_scratch, "programs");
        Directory.CreateDirectory(Path.Combine(from, "wwwroot"));
        File.WriteAllText(Path.Combine(from, "AhabalHaMishpat.exe"), "an executable");
        File.WriteAllText(Path.Combine(from, "wwwroot", "index.html"), "<!doctype html>");

        var result = AppInstaller.Install(from, to);

        Assert.True(result.Installed, result.Problem);
        Assert.True(File.Exists(Path.Combine(to, "AhabalHaMishpat.exe")));
        Assert.True(File.Exists(Path.Combine(to, "wwwroot", "index.html")));
        Assert.True(File.Exists(Path.Combine(from, "AhabalHaMishpat.exe")));
    }
}
