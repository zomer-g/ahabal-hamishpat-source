using System.Runtime.InteropServices;
using System.Security.Cryptography.X509Certificates;

namespace Ahabal.Core.Security;

/// <summary>What the smart-card readers said, without the card having been asked anything.</summary>
/// <param name="CardInReader">A card sits in at least one reader.</param>
/// <param name="Readers">How many readers Windows knows about.</param>
/// <param name="Problem">
/// Why the answer is "no", when there is more to it than an empty reader: no reader plugged in,
/// or a smart-card service Windows would not let us talk to.
/// </param>
/// <param name="ReaderNames">The readers' names, for a diagnostic recording. Null when none were read.</param>
public sealed record CardReading(bool CardInReader, int Readers, string? Problem, IReadOnlyList<string>? ReaderNames = null);

/// <summary>
/// Whether the smart card is in the reader — asked of Windows, never of the card.
/// </summary>
/// <remarks>
/// This runs once a minute for as long as the application is open, so what it must not do is
/// the thing every other card path here does: open a key. Opening a key is what raises a PIN
/// dialog, and a dialog that appears once a minute because a timer fired is exactly the
/// unrequested prompt this application refuses to make.
///
/// So it asks two questions that cannot prompt. The smart-card service (<c>winscard</c>) is
/// asked which readers exist and whether a card sits in one; that reads reader state, the way
/// the Windows tray does, and involves no key and no PIN. The certificate store is asked
/// whether the chosen certificate is there; on this machine Windows' certificate propagation
/// adds a card's certificates when it is inserted and removes them when it is taken out — the
/// launch log on 10.9 shows "התעודה שנבחרה אינה זמינה" at exactly the moment the card was out —
/// so the pair together means "the card whose certificate was chosen is in", rather than
/// "some card is in".
/// </remarks>
public static class CardPresence
{
    private const uint ScopeUser = 0;
    private const int StatePresent = 0x20;
    private const int ErrorTimeout = unchecked((int)0x8010000A);
    private const int ErrorNoService = unchecked((int)0x8010001D);
    private const int ErrorServiceStopped = unchecked((int)0x8010001E);
    private const int ErrorNoReaders = unchecked((int)0x8010002E);

    private const string NoReader = "לא נמצא קורא כרטיסים מחובר.";

    /// <summary>Asks the smart-card service whether a card is in any reader. Never throws.</summary>
    public static CardReading Read()
    {
        try
        {
            var result = SCardEstablishContext(ScopeUser, IntPtr.Zero, IntPtr.Zero, out var context);

            // The service is manual-start and comes up when a reader is plugged in, so a
            // service that is not running is, in practice, no reader.
            if (result is ErrorNoService or ErrorServiceStopped) return new CardReading(false, 0, NoReader);
            if (result != 0) return new CardReading(false, 0, $"לא ניתן היה לשאול את שירות הכרטיסים (0x{result:X8}).");

            try
            {
                var length = 0;
                result = SCardListReaders(context, null, null, ref length);
                if (result == ErrorNoReaders) return new CardReading(false, 0, NoReader);
                if (result != 0) return new CardReading(false, 0, $"לא ניתן היה למנות את הקוראים (0x{result:X8}).");

                var buffer = new char[length];
                result = SCardListReaders(context, null, buffer, ref length);
                if (result == ErrorNoReaders) return new CardReading(false, 0, NoReader);
                if (result != 0) return new CardReading(false, 0, $"לא ניתן היה למנות את הקוראים (0x{result:X8}).");

                var names = new string(buffer, 0, Math.Clamp(length, 0, buffer.Length))
                    .Split('\0', StringSplitOptions.RemoveEmptyEntries);

                if (names.Length == 0) return new CardReading(false, 0, NoReader);

                var states = names
                    .Select(name => new ReaderState { Reader = name, Atr = new byte[36] })
                    .ToArray();

                // A zero timeout with every reader marked "unaware" returns the current state
                // at once rather than waiting for it to change.
                result = SCardGetStatusChange(context, 0, states, states.Length);
                if (result != 0 && result != ErrorTimeout)
                {
                    return new CardReading(false, names.Length, $"לא ניתן היה לקרוא את מצב הקורא (0x{result:X8}).");
                }

                return new CardReading(states.Any(s => (s.EventState & StatePresent) != 0), names.Length, null, names);
            }
            finally
            {
                _ = SCardReleaseContext(context);
            }
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or MarshalDirectiveException)
        {
            return new CardReading(false, 0, $"שירות הכרטיסים של ווינדוס אינו זמין: {ex.Message}");
        }
    }

    /// <summary>
    /// Whether the chosen certificate is in the store with a key behind it. Reads the store only.
    /// </summary>
    public static bool CertificateInStore(string thumbprint)
    {
        if (string.IsNullOrWhiteSpace(thumbprint)) return false;

        using var store = new X509Store(StoreName.My, StoreLocation.CurrentUser);
        store.Open(OpenFlags.ReadOnly);

        var found = store.Certificates.Find(
            X509FindType.FindByThumbprint, thumbprint.Replace(" ", string.Empty).Trim(), validOnly: false);

        try
        {
            return found.Any(c => c.HasPrivateKey);
        }
        finally
        {
            foreach (var certificate in found) certificate.Dispose();
        }
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct ReaderState
    {
        [MarshalAs(UnmanagedType.LPWStr)]
        public string Reader;

        public IntPtr UserData;
        public int CurrentState;
        public int EventState;
        public int AtrLength;

        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 36)]
        public byte[] Atr;
    }

    [DllImport("winscard.dll")]
    private static extern int SCardEstablishContext(
        uint scope, IntPtr reserved1, IntPtr reserved2, out IntPtr context);

    [DllImport("winscard.dll")]
    private static extern int SCardReleaseContext(IntPtr context);

    [DllImport("winscard.dll", CharSet = CharSet.Unicode)]
    private static extern int SCardListReaders(
        IntPtr context, string? groups, char[]? readers, ref int length);

    [DllImport("winscard.dll", CharSet = CharSet.Unicode)]
    private static extern int SCardGetStatusChange(
        IntPtr context, int timeout, [In, Out] ReaderState[] states, int count);
}
