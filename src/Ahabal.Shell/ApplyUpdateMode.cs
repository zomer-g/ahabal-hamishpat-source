using Ahabal.Core.Updates;

namespace Ahabal.Shell;

/// <summary>
/// The launch that installs a downloaded version, rather than opening the application.
/// </summary>
/// <remarks>
/// Reached only as the staged executable, started by the installed one with
/// <see cref="UpdateApplier.Flag"/>. It shows no window and touches nothing but the install
/// directory: no server, no WebView2, no smart card, no network. The last thing it does is
/// start the application it just installed.
///
/// The mode sits here beside the portal diagnostic modes for the same reason they do — the
/// shell is where a launch decides what kind of launch it is.
/// </remarks>
internal static class ApplyUpdateMode
{
    internal const string Flag = UpdateApplier.Flag;

    internal static Task<int> RunAsync(string[] args) => UpdateApplier.RunAsync(args);
}
