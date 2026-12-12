using System.Runtime.InteropServices;
using System.Security.Cryptography.X509Certificates;

namespace Ahabal.Core.Updates;

/// <summary>
/// Who signed an executable with Authenticode, and whether an update keeps the same signer.
/// </summary>
/// <remarks>
/// The signed manifest says which package to install; this says who built the executables
/// inside it. Once an installation is signed, an update whose executables are unsigned, or
/// signed by someone else, is refused, so getting hold of the manifest key alone is no longer
/// enough to put code into Program Files. An installation that is not signed yet (every version
/// before the first signed one) accepts what the manifest accepts, as before: there is nothing
/// to compare against, and refusing would leave it unable to reach the first signed version.
///
/// The signer is compared by the certificate's subject, not its thumbprint. A code-signing
/// certificate is valid for 459 days at most and is renewed with a new key and thumbprint, but the
/// same name. Changing the name (a different certificate holder) means every installation has to
/// be reinstalled from the setup program once: see docs/UPDATES.md.
///
/// Compiled into the update helper as well (src/Ahabal.Updater), so it depends on nothing but
/// the base library and Windows. It never goes to the network: revocation is not checked and
/// the chain is built from what is already on the machine, the same "no network" rule the
/// elevated step keeps.
/// </remarks>
public static class AuthenticodeSigner
{
    /// <summary>
    /// The subject of the certificate that validly signed <paramref name="path"/>, or null when
    /// the file is unsigned, its signature does not verify, or this is not Windows.
    /// </summary>
    public static string? Of(string path)
    {
        if (!OperatingSystem.IsWindows() || !File.Exists(path)) return null;
        if (!Verifies(path)) return null;

        try
        {
#pragma warning disable SYSLIB0057 // The signer of a signed file, not a certificate file.
            using var certificate = X509Certificate.CreateFromSignedFile(path);
#pragma warning restore SYSLIB0057
            return string.IsNullOrWhiteSpace(certificate.Subject) ? null : certificate.Subject;
        }
        catch (System.Security.Cryptography.CryptographicException)
        {
            return null;
        }
    }

    /// <summary>
    /// Whether an executable signed by <paramref name="offered"/> may replace one signed by
    /// <paramref name="installed"/>. Unsigned installed: anything. Signed installed: the same
    /// signer only, and never unsigned.
    /// </summary>
    public static bool Continues(string? installed, string? offered) =>
        installed is null || string.Equals(installed, offered, StringComparison.Ordinal);

    private static bool Verifies(string path)
    {
        var filePath = Marshal.StringToHGlobalUni(path);
        var fileInfo = IntPtr.Zero;
        try
        {
            var file = new WintrustFileInfo
            {
                cbStruct = (uint)Marshal.SizeOf<WintrustFileInfo>(),
                pcwszFilePath = filePath,
            };
            fileInfo = Marshal.AllocHGlobal(Marshal.SizeOf<WintrustFileInfo>());
            Marshal.StructureToPtr(file, fileInfo, false);

            var data = new WintrustData
            {
                cbStruct = (uint)Marshal.SizeOf<WintrustData>(),
                dwUIChoice = WtdUiNone,
                fdwRevocationChecks = WtdRevokeNone,
                dwUnionChoice = WtdChoiceFile,
                pFile = fileInfo,
                dwStateAction = WtdStateActionIgnore,
                dwProvFlags = WtdRevocationCheckNone | WtdCacheOnlyUrlRetrieval,
            };

            var action = GenericVerifyV2;
            return WinVerifyTrust(new IntPtr(-1), ref action, ref data) == 0;
        }
        finally
        {
            if (fileInfo != IntPtr.Zero) Marshal.FreeHGlobal(fileInfo);
            Marshal.FreeHGlobal(filePath);
        }
    }

    private static readonly Guid GenericVerifyV2 = new("00AAC56B-CD44-11d0-8CC2-00C04FC295EE");

    private const uint WtdUiNone = 2;
    private const uint WtdRevokeNone = 0;
    private const uint WtdChoiceFile = 1;
    private const uint WtdStateActionIgnore = 0;
    private const uint WtdRevocationCheckNone = 0x10;
    private const uint WtdCacheOnlyUrlRetrieval = 0x1000;

    [StructLayout(LayoutKind.Sequential)]
    private struct WintrustFileInfo
    {
        public uint cbStruct;
        public IntPtr pcwszFilePath;
        public IntPtr hFile;
        public IntPtr pgKnownSubject;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WintrustData
    {
        public uint cbStruct;
        public IntPtr pPolicyCallbackData;
        public IntPtr pSIPClientData;
        public uint dwUIChoice;
        public uint fdwRevocationChecks;
        public uint dwUnionChoice;
        public IntPtr pFile;
        public uint dwStateAction;
        public IntPtr hWVTStateData;
        public IntPtr pwszURLReference;
        public uint dwProvFlags;
        public uint dwUIContext;
        public IntPtr pSignatureSettings;
    }

    [DllImport("wintrust.dll", ExactSpelling = true)]
    private static extern int WinVerifyTrust(IntPtr hwnd, ref Guid action, ref WintrustData data);
}
