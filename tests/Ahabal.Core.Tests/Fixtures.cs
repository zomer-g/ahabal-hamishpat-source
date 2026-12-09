namespace Ahabal.Core.Tests;

/// <summary>
/// Locates the scrubbed fixture corpus, which the csproj copies next to the test binary.
/// </summary>
internal static class Fixtures
{
    public static string Directory =>
        Path.Combine(AppContext.BaseDirectory, "fixtures");

    public static string Path_(string name) => Path.Combine(Directory, name);

    public static string Read(string name) =>
        File.ReadAllText(Path_(name), System.Text.Encoding.UTF8);

    public const string DecisionsOk = "GetDecisionList.ok.xml";
    public const string ProcessesOk = "GetProcessList.ok.xml";
    public const string ProtocolsEmpty = "GetProtocolList.nodata_1868.xml";
    public const string ProcessesBadRoot = "GetProcessList.badroot_5533.xml";
    public const string SystemTableRejected = "GetSystemTable.rejected_2627.xml";
    public const string SittingsRejected = "GetSittings.rejected_2627.xml";
    public const string DocumentOk = "GetDocument.ok.xml";
}
