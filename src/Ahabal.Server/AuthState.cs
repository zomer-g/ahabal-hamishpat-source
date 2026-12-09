using Ahabal.Core.Portal;
using Ahabal.Core.Storage;

namespace Ahabal.Server;

/// <summary>What the last national-identity sign-in showed, in the shape a screen reads.</summary>
/// <param name="State">
/// <see cref="PortalSessionState"/> by name: <c>SignedIn</c>, <c>SignInRequired</c> or <c>Unknown</c>.
/// </param>
/// <param name="Reason">One sentence a screen can show as it is.</param>
/// <param name="LandingRoot">The court application the window came back to, when it did.</param>
/// <param name="CheckedAt">When the window closed.</param>
/// <param name="SignedIn">
/// True only for a completed window on a verified root with the identity selector present —
/// the one reading that lets anything collect.
/// </param>
public sealed record NationalIdSessionStatus(
    string State,
    string Reason,
    string? LandingRoot,
    DateTimeOffset CheckedAt,
    bool SignedIn);

/// <summary>
/// Whether this installation has a way into נט המשפט set up — asked of the settings, not guessed
/// by a screen.
/// </summary>
/// <remarks>
/// The first-run gate used to ask one question of its own: is a certificate configured? That was
/// the whole answer while the card was the only way in. With a second way in that has no
/// certificate at all, the question moves here, where both answers can be given.
/// </remarks>
public static class AuthState
{
    /// <summary>
    /// Set up means: card mode with a certificate chosen; or national identity with a sign-in
    /// that has actually completed at least once.
    /// </summary>
    /// <remarks>
    /// National identity is not complete merely because it was chosen. A choice with no sign-in
    /// behind it is an installation that cannot reach anything, and sending its owner to an
    /// empty case list rather than the wizard hides the one step that is missing.
    /// </remarks>
    public static bool SetupComplete(Settings settings) => settings.EffectiveAuthMode switch
    {
        AuthModes.Card => !string.IsNullOrWhiteSpace(settings.CertificateThumbprint),
        AuthModes.NationalId => settings.NationalIdSignedInAt is not null,
        _ => false,
    };

    /// <summary>
    /// Writes a signed-in status into the settings, so the wizard counts setup as done.
    /// </summary>
    /// <returns>True when the settings changed and want saving.</returns>
    /// <remarks>
    /// Anything short of signed in leaves them alone — including a window that completed on a root
    /// nobody has verified. Setup that counted that as done would send the lawyer from the wizard
    /// to a case list nothing can fill.
    /// </remarks>
    public static bool Stamp(Settings settings, NationalIdSessionStatus status)
    {
        if (!status.SignedIn) return false;

        settings.NationalIdSignedInAt = status.CheckedAt;
        return true;
    }

    /// <summary>The status a recorded sign-in amounts to.</summary>
    /// <remarks>
    /// Signed in needs both halves: the window completed, and the classifier read the page it
    /// came back to as a session. A window that completed on a root nobody has verified is
    /// recorded — that record is how a root gets verified — and still collects nothing.
    /// </remarks>
    public static NationalIdSessionStatus SessionFrom(NationalIdDiscovery discovery) => new(
        discovery.State,
        discovery.Reason,
        discovery.LandingRoot,
        discovery.At,
        discovery.Completed && discovery.State == nameof(PortalSessionState.SignedIn));
}
