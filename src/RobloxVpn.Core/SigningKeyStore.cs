using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using Org.BouncyCastle.Crypto.Parameters;

namespace RobloxVpn.Core;

public sealed class SigningKeyStoreException : Exception
{
    public SigningKeyStoreException(string message, Exception? inner = null) : base(message, inner) { }
}

public sealed record CngKeyProtectionInfo(
    string Format,
    string ProviderKind,
    string ProviderName,
    string KeyName,
    string Padding,
    string PublicKeyHex,
    string BlobPath);

/// <summary>
/// Protects the Ed25519 update-signing seed with a Windows CNG persisted RSA key.
///
/// The seed is encrypted with RSA-OAEP by a non-exportable CNG key. On a machine with a
/// working TPM the key is created in the "Microsoft Platform Crypto Provider" (TPM-backed,
/// non-exportable); otherwise the caller explicitly falls back to the "Microsoft Software
/// Key Storage Provider" (non-exportable software key in the Windows key store). The sealed
/// blob itself is not sensitive without that CNG key on this Windows user profile/machine.
/// The plaintext PEM is never required again once the CNG blob has been created and verified.
///
/// This class intentionally uses raw NCrypt P/Invoke (no extra dependency) and only knows
/// how to import an existing Ed25519 seed; it does not generate or export the Ed25519 key.
/// </summary>
public static class SigningKeyStore
{
    public const string BlobFormat = "RobloxVPN-CNG-Key-v1";
    public const string TpmProvider = "Microsoft Platform Crypto Provider";
    public const string SoftwareProvider = "Microsoft Software Key Storage Provider";
    public const string DefaultKeyName = "RobloxVPN-UpdateSigning-2026";
    private const int NcryptPadOaepFlag = 0x00000004;
    private const int NcryptSilentFlag = 0x00000040;

    private static readonly JsonSerializerOptions BlobJson = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true
    };

    private sealed class CngKeyBlob
    {
        public string? Format { get; set; }
        public string? ProviderKind { get; set; }
        public string? Provider { get; set; }
        public string? KeyName { get; set; }
        public string? Padding { get; set; }
        public string? KeyId { get; set; }
        public string? PublicKeyHex { get; set; }
        public string? SealedSeedBase64 { get; set; }
        public string? CreatedUtc { get; set; }
        public string? MachineName { get; set; }
        public string? Warning { get; set; }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BcryptOaepPaddingInfo
    {
        public IntPtr pszAlgId;
        public IntPtr pbLabel;
        public uint cbLabel;
    }

    /// <summary>
    /// Seals the Ed25519 seed from a PKCS#8 PEM into a CNG-protected blob and verifies the
    /// blob by unsealing it and comparing the derived public key.
    /// </summary>
    public static CngKeyProtectionInfo Protect(string pemPath, string blobPath, string keyName,
        string providerPreference = "auto", string keyId = "")
    {
        if (string.IsNullOrWhiteSpace(keyName)) throw new ArgumentException("keyName is required");
        string preference = (providerPreference ?? "auto").Trim().ToLowerInvariant();
        string[] providers = preference switch
        {
            "auto" => new[] { TpmProvider, SoftwareProvider },
            "tpm" => new[] { TpmProvider },
            "software" => new[] { SoftwareProvider },
            _ => throw new ArgumentException("provider must be auto, tpm or software")
        };

        var privateKey = UpdateManifestSigner.LoadPrivateKeyPem(pemPath);
        byte[] seed = privateKey.GetEncoded();
        if (seed.Length != 32)
            throw new SigningKeyStoreException(
                "The Ed25519 private key did not encode to a 32-byte seed; refusing to protect an unexpected key format.");
        string publicKeyHex = UpdateManifestSigner.GetPublicKeyHex(privateKey);

        Exception? lastError = null;
        foreach (string provider in providers)
        {
            try
            {
                string padding = SealSeed(provider, keyName, seed, out byte[] sealedSeed);
                string kind = provider == TpmProvider ? "tpm" : "software";
                var blob = new CngKeyBlob
                {
                    Format = BlobFormat,
                    ProviderKind = kind,
                    Provider = provider,
                    KeyName = keyName,
                    Padding = padding,
                    KeyId = keyId,
                    PublicKeyHex = publicKeyHex,
                    SealedSeedBase64 = Convert.ToBase64String(sealedSeed),
                    CreatedUtc = DateTimeOffset.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ"),
                    MachineName = Environment.MachineName,
                    Warning = kind == "software"
                        ? "Sealed by a CNG software KSP key (non-exportable, this Windows user/machine). Not TPM-backed."
                        : "Sealed by a TPM-backed CNG key (Microsoft Platform Crypto Provider)."
                };
                string? directory = Path.GetDirectoryName(Path.GetFullPath(blobPath));
                if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);
                File.WriteAllText(blobPath, JsonSerializer.Serialize(blob, BlobJson) + "\n", new UTF8Encoding(false));

                // Round-trip proof: the blob must unseal to the same Ed25519 key before we claim success.
                var roundTripped = Unprotect(blobPath);
                if (!string.Equals(UpdateManifestSigner.GetPublicKeyHex(roundTripped), publicKeyHex,
                        StringComparison.OrdinalIgnoreCase))
                    throw new SigningKeyStoreException("The CNG blob round-trip produced a different Ed25519 public key.");
                if (!string.IsNullOrEmpty(keyId) && keyId != UpdateManifestSigner.PinnedKeys[0].KeyId)
                {
                    // The caller may be preparing a rotated key; do not reject, just keep the metadata.
                }

                return new CngKeyProtectionInfo(BlobFormat, kind, provider, keyName, padding,
                    publicKeyHex, Path.GetFullPath(blobPath));
            }
            catch (Exception ex)
            {
                lastError = ex;
                if (preference != "auto") break;
            }
        }
        throw new SigningKeyStoreException(
            $"Could not protect the Ed25519 signing key with the requested CNG provider " +
            $"({string.Join(", ", providers)}). If the TPM provider is unavailable, pass --provider software " +
            $"or --provider auto. Details: {lastError?.Message}", lastError);
    }

    /// <summary>Unseals the Ed25519 seed from a CNG blob. The CNG key never leaves Windows.</summary>
    public static Ed25519PrivateKeyParameters Unprotect(string blobPath)
    {
        CngKeyBlob blob = ReadBlob(blobPath);
        if (string.IsNullOrWhiteSpace(blob.SealedSeedBase64))
            throw new SigningKeyStoreException("The signing-key blob is incomplete.");
        if (blob.Padding != "oaep-sha256" && blob.Padding != "oaep-sha1")
            throw new SigningKeyStoreException("The signing-key blob names an unsupported OAEP padding mode.");
        byte[] sealedSeed;
        try { sealedSeed = Convert.FromBase64String(blob.SealedSeedBase64); }
        catch (FormatException ex) { throw new SigningKeyStoreException("The sealed seed is not valid base64.", ex); }

        IntPtr hProvider = IntPtr.Zero;
        IntPtr hKey = IntPtr.Zero;
        try
        {
            Check(NCryptOpenStorageProvider(out hProvider, blob.Provider!, 0), "opening CNG provider " + blob.Provider);
            Check(NCryptOpenKey(hProvider, out hKey, blob.KeyName!, 0, 0), "opening CNG key " + blob.KeyName);
            byte[] seed = Decrypt(hKey, sealedSeed, blob.Padding == "oaep-sha256");
            if (seed.Length != 32)
                throw new SigningKeyStoreException("The unsealed Ed25519 seed has an unexpected length.");
            var key = new Ed25519PrivateKeyParameters(seed, 0);
            if (!string.IsNullOrWhiteSpace(blob.PublicKeyHex) &&
                !string.Equals(UpdateManifestSigner.GetPublicKeyHex(key), blob.PublicKeyHex,
                    StringComparison.OrdinalIgnoreCase))
                throw new SigningKeyStoreException("The unsealed Ed25519 key does not match the public key recorded in the blob.");
            return key;
        }
        finally
        {
            if (hKey != IntPtr.Zero) NCryptFreeObject(hKey);
            if (hProvider != IntPtr.Zero) NCryptFreeObject(hProvider);
        }
    }

    /// <summary>Deletes the persisted CNG key referenced by a blob (used for cleanup/rotation).</summary>
    public static void DeletePersistedKey(string blobPath)
    {
        CngKeyBlob blob = ReadBlob(blobPath);
        IntPtr hProvider = IntPtr.Zero;
        IntPtr hKey = IntPtr.Zero;
        try
        {
            Check(NCryptOpenStorageProvider(out hProvider, blob.Provider!, 0), "opening CNG provider " + blob.Provider);
            Check(NCryptOpenKey(hProvider, out hKey, blob.KeyName!, 0, 0), "opening CNG key " + blob.KeyName);
            Check(NCryptDeleteKey(hKey, 0), "deleting CNG key " + blob.KeyName);
            hKey = IntPtr.Zero; // NCryptDeleteKey frees the handle.
        }
        finally
        {
            if (hKey != IntPtr.Zero) NCryptFreeObject(hKey);
            if (hProvider != IntPtr.Zero) NCryptFreeObject(hProvider);
        }
    }

    private static CngKeyBlob ReadBlob(string blobPath)
    {
        if (!File.Exists(blobPath))
            throw new SigningKeyStoreException("CNG signing-key blob not found: " + blobPath);
        CngKeyBlob? blob;
        try
        {
            blob = JsonSerializer.Deserialize<CngKeyBlob>(File.ReadAllText(blobPath), BlobJson);
        }
        catch (Exception ex)
        {
            throw new SigningKeyStoreException("The signing-key blob is not valid JSON: " + ex.Message, ex);
        }
        if (blob == null || blob.Format != BlobFormat)
            throw new SigningKeyStoreException("Unsupported signing-key blob format (expected " + BlobFormat + ").");
        if (blob.Provider != TpmProvider && blob.Provider != SoftwareProvider)
            throw new SigningKeyStoreException("The signing-key blob names an unsupported CNG provider.");
        if (string.IsNullOrWhiteSpace(blob.KeyName))
            throw new SigningKeyStoreException("The signing-key blob is incomplete.");
        return blob;
    }

    private static string SealSeed(string provider, string keyName, byte[] seed, out byte[] sealedSeed)
    {
        IntPtr hProvider = IntPtr.Zero;
        IntPtr hKey = IntPtr.Zero;
        try
        {
            Check(NCryptOpenStorageProvider(out hProvider, provider, 0), "opening CNG provider " + provider);

            // Overwrite semantics: delete an existing persisted key with this name, then recreate it.
            int open = NCryptOpenKey(hProvider, out hKey, keyName, 0, 0);
            if (open == 0)
            {
                NCryptDeleteKey(hKey, 0);
                hKey = IntPtr.Zero;
            }
            else
            {
                hKey = IntPtr.Zero;
            }

            Check(NCryptCreatePersistedKey(hProvider, out hKey, "RSA", keyName, 0, 0), "creating CNG RSA key");
            SetUInt32Property(hKey, "Length", 2048, required: true);
            try { SetUnicodeProperty(hKey, "HashAlgorithm", "SHA256", required: false); } catch { }
            Check(NCryptFinalizeKey(hKey, NcryptSilentFlag), "finalizing CNG RSA key");

            if (TryEncrypt(hKey, seed, sha256: true, out sealedSeed)) return "oaep-sha256";
            if (TryEncrypt(hKey, seed, sha256: false, out sealedSeed)) return "oaep-sha1";
            throw new SigningKeyStoreException("CNG RSA-OAEP encryption of the Ed25519 seed failed with both SHA-256 and SHA-1.");
        }
        finally
        {
            if (hKey != IntPtr.Zero) NCryptFreeObject(hKey);
            if (hProvider != IntPtr.Zero) NCryptFreeObject(hProvider);
        }
    }

    private static bool TryEncrypt(IntPtr hKey, byte[] plain, bool sha256, out byte[] cipher)
    {
        cipher = Array.Empty<byte>();
        IntPtr algPtr = IntPtr.Zero;
        IntPtr infoPtr = IntPtr.Zero;
        try
        {
            IntPtr paddingInfo = IntPtr.Zero;
            if (sha256)
            {
                algPtr = Marshal.StringToHGlobalUni("SHA256");
                var info = new BcryptOaepPaddingInfo { pszAlgId = algPtr, pbLabel = IntPtr.Zero, cbLabel = 0 };
                infoPtr = Marshal.AllocHGlobal(Marshal.SizeOf<BcryptOaepPaddingInfo>());
                Marshal.StructureToPtr(info, infoPtr, false);
                paddingInfo = infoPtr;
            }
            uint flags = NcryptPadOaepFlag | NcryptSilentFlag;
            int status = NCryptEncrypt(hKey, plain, (uint)plain.Length, paddingInfo, null, 0, out uint needed, flags);
            if (status != 0) return false;
            var buffer = new byte[needed];
            status = NCryptEncrypt(hKey, plain, (uint)plain.Length, paddingInfo, buffer, needed, out uint written, flags);
            if (status != 0) return false;
            if (written != buffer.Length) Array.Resize(ref buffer, (int)written);
            cipher = buffer;
            return true;
        }
        finally
        {
            if (infoPtr != IntPtr.Zero) Marshal.FreeHGlobal(infoPtr);
            if (algPtr != IntPtr.Zero) Marshal.FreeHGlobal(algPtr);
        }
    }

    private static byte[] Decrypt(IntPtr hKey, byte[] cipher, bool sha256)
    {
        IntPtr algPtr = IntPtr.Zero;
        IntPtr infoPtr = IntPtr.Zero;
        try
        {
            IntPtr paddingInfo = IntPtr.Zero;
            if (sha256)
            {
                algPtr = Marshal.StringToHGlobalUni("SHA256");
                var info = new BcryptOaepPaddingInfo { pszAlgId = algPtr, pbLabel = IntPtr.Zero, cbLabel = 0 };
                infoPtr = Marshal.AllocHGlobal(Marshal.SizeOf<BcryptOaepPaddingInfo>());
                Marshal.StructureToPtr(info, infoPtr, false);
                paddingInfo = infoPtr;
            }
            uint flags = NcryptPadOaepFlag | NcryptSilentFlag;
            int status = NCryptDecrypt(hKey, cipher, (uint)cipher.Length, paddingInfo, null, 0, out uint needed, flags);
            if (status != 0)
                throw new SigningKeyStoreException("CNG decryption size query failed: " + Describe(status));
            var buffer = new byte[needed];
            status = NCryptDecrypt(hKey, cipher, (uint)cipher.Length, paddingInfo, buffer, needed, out uint written, flags);
            if (status != 0)
                throw new SigningKeyStoreException("CNG decryption failed: " + Describe(status));
            if (written != buffer.Length) Array.Resize(ref buffer, (int)written);
            return buffer;
        }
        finally
        {
            if (infoPtr != IntPtr.Zero) Marshal.FreeHGlobal(infoPtr);
            if (algPtr != IntPtr.Zero) Marshal.FreeHGlobal(algPtr);
        }
    }

    private static void SetUnicodeProperty(IntPtr hKey, string property, string value, bool required)
    {
        byte[] bytes = Encoding.Unicode.GetBytes(value + "\0");
        int status = NCryptSetProperty(hKey, property, bytes, (uint)bytes.Length, 0);
        if (status != 0 && required)
            throw new SigningKeyStoreException($"Could not set CNG property {property}: " + Describe(status));
    }

    private static void SetUInt32Property(IntPtr hKey, string property, uint value, bool required)
    {
        byte[] bytes = BitConverter.GetBytes(value);
        int status = NCryptSetProperty(hKey, property, bytes, (uint)bytes.Length, 0);
        if (status != 0 && required)
            throw new SigningKeyStoreException($"Could not set CNG property {property}: " + Describe(status));
    }

    private static void Check(int status, string action)
    {
        if (status != 0)
            throw new SigningKeyStoreException("CNG failure while " + action + ": " + Describe(status));
    }

    private static string Describe(int status)
    {
        string hex = "0x" + unchecked((uint)status).ToString("X8");
        try { return hex + " (" + new Win32Exception(status).Message + ")"; }
        catch { return hex; }
    }

    [DllImport("ncrypt.dll", CharSet = CharSet.Unicode)]
    private static extern int NCryptOpenStorageProvider(out IntPtr phProvider, string pszProviderName, uint dwFlags);

    [DllImport("ncrypt.dll", CharSet = CharSet.Unicode)]
    private static extern int NCryptCreatePersistedKey(IntPtr hProvider, out IntPtr phKey,
        string pszAlgId, string pszKeyName, uint dwLegacyKeySpec, uint dwFlags);

    [DllImport("ncrypt.dll", CharSet = CharSet.Unicode)]
    private static extern int NCryptOpenKey(IntPtr hProvider, out IntPtr phKey, string pszKeyName,
        uint dwLegacyKeySpec, uint dwFlags);

    [DllImport("ncrypt.dll")]
    private static extern int NCryptFinalizeKey(IntPtr hKey, uint dwFlags);

    [DllImport("ncrypt.dll")]
    private static extern int NCryptDeleteKey(IntPtr hKey, uint dwFlags);

    [DllImport("ncrypt.dll", CharSet = CharSet.Unicode)]
    private static extern int NCryptSetProperty(IntPtr hObject, string pszProperty, byte[] pbInput,
        uint cbInput, uint dwFlags);

    [DllImport("ncrypt.dll")]
    private static extern int NCryptEncrypt(IntPtr hKey, byte[] pbInput, uint cbInput, IntPtr pPaddingInfo,
        [Out] byte[]? pbOutput, uint cbOutput, out uint pcbResult, uint dwFlags);

    [DllImport("ncrypt.dll")]
    private static extern int NCryptDecrypt(IntPtr hKey, byte[] pbInput, uint cbInput, IntPtr pPaddingInfo,
        [Out] byte[]? pbOutput, uint cbOutput, out uint pcbResult, uint dwFlags);

    [DllImport("ncrypt.dll")]
    private static extern int NCryptFreeObject(IntPtr hObject);
}
