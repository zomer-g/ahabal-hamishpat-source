using System.Runtime.InteropServices;
using System.Security.Cryptography.X509Certificates;

namespace Ahabal.Core.Security;

/// <summary>
/// Which key provider stands behind a certificate — read from the certificate store, never
/// from the key.
/// </summary>
/// <remarks>
/// Every live test of this application ran on one card with one driver, and the first report
/// from another lawyer's machine ("one prompt, not two, and nothing syncs") is exactly the kind
/// of thing a different driver does. The provider's name tells the drivers apart, so a
/// diagnostic recording carries it.
///
/// It must not prompt, and opening the key can: some providers ask for the PIN the moment a key
/// handle is acquired. So this reads <c>CERT_KEY_PROV_INFO_PROP_ID</c> — the property the store
/// keeps beside the certificate, naming the provider and the key container — and never touches
/// the key itself.
/// </remarks>
public static class CardKeyProvider
{
    private const uint CertKeyProvInfoPropId = 2;

    /// <summary>The provider in words, or why it could not be read. Never throws.</summary>
    public static string Describe(X509Certificate2 certificate)
    {
        try
        {
            uint size = 0;
            if (!CertGetCertificateContextProperty(certificate.Handle, CertKeyProvInfoPropId, IntPtr.Zero, ref size) ||
                size == 0)
            {
                return $"לא רשום ספק מפתח לתעודה (0x{Marshal.GetLastWin32Error():X8})";
            }

            var buffer = Marshal.AllocHGlobal((int)size);
            try
            {
                if (!CertGetCertificateContextProperty(certificate.Handle, CertKeyProvInfoPropId, buffer, ref size))
                {
                    return $"ספק המפתח לא נקרא (0x{Marshal.GetLastWin32Error():X8})";
                }

                var info = Marshal.PtrToStructure<CryptKeyProvInfo>(buffer);

                // Provider type 0 is a CNG key storage provider; anything else is a legacy CSP,
                // which is where the older card drivers live.
                var kind = info.ProvType == 0 ? "CNG (KSP)" : $"CAPI (CSP, סוג {info.ProvType})";
                var spec = info.KeySpec switch
                {
                    1 => "AT_KEYEXCHANGE",
                    2 => "AT_SIGNATURE",
                    0xFFFFFFFF => "CNG",
                    var other => other.ToString(),
                };

                return $"{info.ProvName ?? "ללא שם"} · {kind} · KeySpec {spec}";
            }
            finally
            {
                Marshal.FreeHGlobal(buffer);
            }
        }
        catch (Exception ex)
        {
            return $"ספק המפתח לא נקרא: {ex.GetType().Name}";
        }
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct CryptKeyProvInfo
    {
        [MarshalAs(UnmanagedType.LPWStr)]
        public string? ContainerName;

        [MarshalAs(UnmanagedType.LPWStr)]
        public string? ProvName;

        public uint ProvType;
        public uint Flags;
        public uint ProvParamCount;
        public IntPtr ProvParams;
        public uint KeySpec;
    }

    [DllImport("crypt32.dll", SetLastError = true)]
    private static extern bool CertGetCertificateContextProperty(
        IntPtr certificateContext, uint propertyId, IntPtr data, ref uint dataSize);
}
