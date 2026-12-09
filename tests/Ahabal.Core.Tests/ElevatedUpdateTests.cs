using Ahabal.Core.Storage;
using Ahabal.Core.Updates;

using Xunit;

namespace Ahabal.Core.Tests;

/// <summary>
/// The install that runs with administrator rights, into Program Files.
/// </summary>
/// <remarks>
/// What matters here is everything it refuses. It is handed paths by a process running as the
/// user, from a folder the user can write, and an elevated process that believes what it is
/// handed is a way into the administrator's account.
/// </remarks>
[Collection(UpdateStateBound.Name)]
public class ElevatedUpdateTests : IDisposable
{
    private readonly string _root =
        Path.Combine(Path.GetTempPath(), "ahabal-elevated", Guid.NewGuid().ToString("N"));

    public ElevatedUpdateTests() => Directory.CreateDirectory(_root);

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

    private static string Here => Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory);

    [Fact]
    public void A_folder_the_user_can_write_needs_no_elevation()
    {
        Assert.False(ElevatedUpdate.NeedsElevation(_root));
    }

    [Fact]
    public void Writes_nowhere_but_the_folder_it_is_installed_in()
    {
        var elsewhere = Directory.CreateDirectory(Path.Combine(_root, "elsewhere")).FullName;

        Assert.Equal(2, ElevatedUpdate.Run([ElevatedUpdate.Flag, elsewhere, _root]));
    }

    [Fact]
    public void Does_nothing_without_the_package_and_its_manifest()
    {
        Assert.Equal(2, ElevatedUpdate.Run([ElevatedUpdate.Flag, Here, _root]));
    }

    [Fact]
    public void Refuses_a_manifest_no_trusted_key_signed()
    {
        File.WriteAllText(Path.Combine(_root, ElevatedUpdate.ManifestFileName), "{\"version\":\"99.0.0\"}");
        File.WriteAllText(Path.Combine(_root, ElevatedUpdate.SignatureFileName), Convert.ToBase64String(new byte[64]));
        File.WriteAllBytes(Path.Combine(_root, ElevatedUpdate.PackageFileName), [1, 2, 3]);

        Assert.Equal(3, ElevatedUpdate.Run([ElevatedUpdate.Flag, Here, _root]));

        // And leaves nothing of its own behind in the folder it was asked to update.
        Assert.False(Directory.Exists(Path.Combine(Here, ".update")));
        Assert.False(File.Exists(Path.Combine(Here, ".update.zip")));
    }

    /// <summary>
    /// The executable is renamed aside mid-install, and a single-file build reads assemblies
    /// out of it by path. In 0.6.0 the first one not yet loaded was System.Linq, and every
    /// update into Program Files failed there.
    /// </summary>
    [Fact]
    public void Has_everything_it_references_loaded_before_the_executable_moves()
    {
        ElevatedUpdate.LoadDependencies();

        var loaded = AppDomain.CurrentDomain.GetAssemblies()
            .Select(a => a.GetName().Name)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        Assert.Contains("System.Linq", loaded);
        foreach (var reference in typeof(ElevatedUpdate).Assembly.GetReferencedAssemblies())
        {
            Assert.Contains(reference.Name, loaded);
        }
    }

    [Fact]
    public void Says_in_words_what_each_outcome_was()
    {
        foreach (var code in new[] { 0, 2, 3, 4, 5, 6, 7, 42 })
        {
            Assert.False(string.IsNullOrWhiteSpace(ElevatedUpdate.Describe(code)));
        }
    }
}

/// <summary>The setup program's choice of installation, carried to the first-run wizard.</summary>
[Collection(UpdateStateBound.Name)]
public class SetupModeTests
{
    [Fact]
    public void Remembers_the_choice_the_setup_program_passed()
    {
        SetupMode.RememberFrom(["--setup=quick"]);
        Assert.Equal(SetupMode.Quick, SetupMode.Current);

        SetupMode.RememberFrom(["--setup=custom"]);
        Assert.Equal(SetupMode.Custom, SetupMode.Current);
    }

    [Fact]
    public void Ignores_anything_else_on_the_command_line()
    {
        SetupMode.RememberFrom(["--setup=quick"]);
        SetupMode.RememberFrom(["--setup=everything", "--after", "123"]);

        Assert.Equal(SetupMode.Quick, SetupMode.Current);
    }
}
