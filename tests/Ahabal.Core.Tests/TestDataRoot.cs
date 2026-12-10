using System.Runtime.CompilerServices;

namespace Ahabal.Core.Tests;

/// <summary>
/// Points every test at a throwaway data directory, before any test runs.
/// </summary>
/// <remarks>
/// Without this the suite reads and writes the lawyer's real archive: AppPaths resolves to
/// LocalApplicationData, and nothing about a CaseStore or a PortalStore constructed in a
/// test says otherwise. It was not theoretical — a test that tracked a case to have
/// something to query wrote that case, with a test nickname, into the live case list, and
/// raced the running application over the same file.
///
/// A module initializer rather than a fixture, because it has to win: it runs when the
/// test assembly is loaded, before the first test class is constructed, and AppPaths.Root
/// is resolved once and then cached for the life of the process.
/// </remarks>
internal static class TestDataRoot
{
    [ModuleInitializer]
    internal static void Redirect()
    {
        var root = Path.Combine(
            Path.GetTempPath(), "ahabal-tests", Guid.NewGuid().ToString("N"));

        Directory.CreateDirectory(root);
        Environment.SetEnvironmentVariable("AHABAL_DATA_ROOT", root);
    }
}
