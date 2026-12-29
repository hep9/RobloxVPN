using System.Runtime.InteropServices;
using System.Security.Cryptography.X509Certificates;

namespace RobloxVpn.Core;

/// <summary>
/// Verifies Authenticode signatures on Windows PE files (for example the official Roblox
/// installer). Used as a defense-in-depth check before running a downloaded or locally
/// selected installer; it is not a replacement for code signing our own installer.
/// </summary>
public static class AuthenticodeVerifier
{
    private static readonly Guid WinTrustActionGenericVerifyV2 =
        new("00AAC56B-CD44-11d0-8CC2-00C04FC295EE");

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WintrustFileInfo
    {
        public int CbStruct;
        public string FilePath;
        public IntPtr FileHandle;
        public IntPtr KnownSubject;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WintrustData
    {
        public int CbStruct;
        public IntPtr PolicyCallbackData;
        public IntPtr SipClientData;
        public int UiChoice;
        public int RevocationChecks;
        public int UnionChoice;
        public IntPtr File;
        public int StateAction;
        public IntPtr WvtStateData;
        public IntPtr UrlReference;
        public int ProvFlags;
        public int UiContext;
        public IntPtr SignatureSettings;
    }

    [DllImport("wintrust.dll", ExactSpelling = true)]
    private static extern int WinVerifyTrust(IntPtr hwnd, ref Guid actionId, ref WintrustData data);

    /// <summary>
    /// True when the file has a valid, trusted Authenticode signature whose signer certificate
    /// subject contains <paramref name="requiredSubjectContains"/> (case-insensitive).
    /// </summary>
    public static bool IsValidlySignedBy(string path, string requiredSubjectContains)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) return false;
        if (string.IsNullOrWhiteSpace(requiredSubjectContains)) return false;
        if (!VerifyTrust(path)) return false;
        try
        {
#pragma warning disable SYSLIB0057 // X509CertificateLoader cannot extract the signer cert from a PE file.
            using var certificate = X509Certificate.CreateFromSignedFile(path);
#pragma warning restore SYSLIB0057
            return certificate.Subject.Contains(requiredSubjectContains, StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    }

    private static bool VerifyTrust(string path)
    {
        var fileInfo = new WintrustFileInfo
        {
            CbStruct = Marshal.SizeOf<WintrustFileInfo>(),
            FilePath = path
        };

        IntPtr fileInfoPtr = Marshal.AllocHGlobal(Marshal.SizeOf<WintrustFileInfo>());
        try
        {
            Marshal.StructureToPtr(fileInfo, fileInfoPtr, false);
            var data = new WintrustData
            {
                CbStruct = Marshal.SizeOf<WintrustData>(),
                UiChoice = 2,          // WTD_UI_NONE
                RevocationChecks = 0,  // WTD_REVOKE_NONE
                UnionChoice = 1,       // WTD_CHOICE_FILE
                File = fileInfoPtr,
                StateAction = 0,       // WTD_STATEACTION_VERIFY
                ProvFlags = 0x00001000 // WTD_CACHE_ONLY_URL_RETRIEVAL (stay offline-friendly)
            };

            Guid action = WinTrustActionGenericVerifyV2;
            int result = WinVerifyTrust(IntPtr.Zero, ref action, ref data);

            // Release the state data allocated by WinVerifyTrust.
            data.StateAction = 2; // WTD_STATEACTION_CLOSE
            Guid closeAction = WinTrustActionGenericVerifyV2;
            WinVerifyTrust(IntPtr.Zero, ref closeAction, ref data);

            return result == 0;
        }
        finally
        {
            Marshal.DestroyStructure<WintrustFileInfo>(fileInfoPtr);
            Marshal.FreeHGlobal(fileInfoPtr);
        }
    }
}
