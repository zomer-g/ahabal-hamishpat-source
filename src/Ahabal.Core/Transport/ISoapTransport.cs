namespace Ahabal.Core.Transport;

/// <summary>
/// Posts a SOAP body to a נט המשפט service and returns the raw response stream.
///
/// This seam exists to de-risk the single assumption the whole stack rests on: that
/// .NET's Schannel path drives the smart-card KSP as reliably as PowerShell's
/// Invoke-WebRequest -Certificate does. That is likely but unproven, and it cannot be
/// proven until the server is reachable again.
///
/// If .NET's card handling turns out to misbehave, PowerShellSoapTransport runs the
/// script that is already proven against the live server, and the product ships on a
/// config flag rather than a rewrite.
/// </summary>
public interface ISoapTransport
{
    Task<Stream> PostAsync(
        string service,
        string soapAction,
        ReadOnlyMemory<byte> body,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Raises this transport's PIN prompt now, if it has one and has not already.
    /// </summary>
    /// <remarks>
    /// Not a separate unlock: it is the *same* one the first call performs, moved earlier.
    /// That distinction is the whole point — a warm-up that unlocked the card on its own
    /// while the transport kept its own flag unset would leave the first call to ask again,
    /// and the lawyer would be prompted twice for one side.
    ///
    /// A transport with no card does nothing, which is why this has a body here rather than
    /// being left to each implementation to remember.
    /// </remarks>
    Task UnlockAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;

    /// <summary>
    /// Forgets that the card was unlocked, so the next call asks again before its handshake.
    /// </summary>
    /// <remarks>
    /// For a card that has been taken out of the reader. A transport with no card has nothing
    /// to forget.
    /// </remarks>
    void ForgetUnlock()
    {
    }
}
