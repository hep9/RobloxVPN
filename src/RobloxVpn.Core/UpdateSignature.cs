using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using Org.BouncyCastle.Crypto;
using Org.BouncyCastle.Crypto.Parameters;
using Org.BouncyCastle.Crypto.Signers;
using Org.BouncyCastle.OpenSsl;

namespace RobloxVpn.Core;

/// <summary>A pinned Ed25519 public key trusted to sign update manifests.</summary>
public sealed record UpdateSigningKey(
    string KeyId,
    string PublicKeyHex,
    DateTimeOffset NotBeforeUtc,
    DateTimeOffset NotAfterUtc,
    bool Revoked = false);

/// <summary>
/// Ed25519 authentication for update manifests. SHA-256 proves that a downloaded file matches
/// a manifest; the Ed25519 signature proves that the manifest was produced by a holder of a
/// pinned signing key. Private signing keys are kept outside the repository.
/// </summary>
public static class UpdateManifestSigner
{
    public const string PayloadDomain = "RobloxVPN-UpdateManifest-v1";
    private const int MaxManifestLifetimeDays = 400;
    private static readonly TimeSpan FutureClockSkew = TimeSpan.FromMinutes(5);

    /// <summary>
    /// Pinned update signing keys. Rotation: add the new public key with a unique key id and
    /// validity window, publish a client build that trusts both keys, start signing with the
    /// new key, and revoke the old key in a later build once all supported clients trust the new
    /// key. A manifest signed by a revoked/unknown/expired key is rejected.
    /// </summary>
    public static readonly IReadOnlyList<UpdateSigningKey> PinnedKeys = new[]
    {
        new UpdateSigningKey(
            "rvpn-26b7af5c",
            "efca4d988271c6e11e890b5eaf93ec287a88f51ddb029310adcf6e3c9b6360a7",
            new DateTimeOffset(2026, 12, 29, 0, 0, 0, TimeSpan.Zero),
            new DateTimeOffset(2028, 12, 29, 0, 0, 0, TimeSpan.Zero))
    };

    private static readonly JsonSerializerOptions ManifestJson = new()
    {
        PropertyNameCaseInsensitive = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
        AllowTrailingCommas = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    public static UpdateManifest? LoadManifest(string path)
    {
        string json = File.ReadAllText(path);
        return JsonSerializer.Deserialize<UpdateManifest>(json, ManifestJson);
    }

    public static void SaveManifest(string path, UpdateManifest manifest)
    {
        string json = JsonSerializer.Serialize(manifest, ManifestJson) + "\n";
        File.WriteAllText(path, json, new UTF8Encoding(false));
    }

    /// <summary>Canonical, unambiguous byte representation of all signed manifest fields.</summary>
    public static byte[] BuildPayload(UpdateManifest manifest)
    {
        var sb = new StringBuilder();
        sb.Append(PayloadDomain).Append('\n');
        AppendField(sb, manifest.Schema.ToString(CultureInfo.InvariantCulture));
        AppendField(sb, manifest.Product);
        AppendField(sb, manifest.Channel);
        AppendField(sb, manifest.Version);
        AppendField(sb, manifest.Url);
        AppendField(sb, manifest.Sha256);
        AppendField(sb, manifest.Size.ToString(CultureInfo.InvariantCulture));
        AppendField(sb, manifest.PublishedUtc);
        AppendField(sb, manifest.MinVersion);
        AppendField(sb, manifest.Notes);
        AppendField(sb, manifest.KeyId);
        AppendField(sb, manifest.SignedAtUtc);
        AppendField(sb, manifest.ExpiresUtc);
        return Encoding.UTF8.GetBytes(sb.ToString());
    }

    private static void AppendField(StringBuilder sb, string? value)
    {
        value ??= "";
        sb.Append(Encoding.UTF8.GetByteCount(value).ToString(CultureInfo.InvariantCulture))
          .Append(':').Append(value).Append('\n');
    }

    /// <summary>Verifies signature, key pinning/rotation, validity window and expiry.</summary>
    public static (bool Ok, string Message) Verify(UpdateManifest manifest, DateTimeOffset nowUtc)
        => Verify(manifest, nowUtc, PinnedKeys);

    /// <summary>Verification overload used by tests to exercise key rotation/revocation.</summary>
    public static (bool Ok, string Message) Verify(UpdateManifest manifest, DateTimeOffset nowUtc,
        IEnumerable<UpdateSigningKey> keys)
    {
        if (string.IsNullOrWhiteSpace(manifest.KeyId) ||
            string.IsNullOrWhiteSpace(manifest.SignedAtUtc) ||
            string.IsNullOrWhiteSpace(manifest.ExpiresUtc) ||
            string.IsNullOrWhiteSpace(manifest.Signature))
            return (false, "The update manifest is unsigned (missing keyId/signedAtUtc/expiresUtc/signature).");

        if (!DateTimeOffset.TryParse(manifest.SignedAtUtc, CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var signedAt) ||
            !DateTimeOffset.TryParse(manifest.ExpiresUtc, CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var expiresAt))
            return (false, "The update manifest has an invalid signedAtUtc/expiresUtc timestamp.");

        if (signedAt > nowUtc + FutureClockSkew)
            return (false, "The update manifest signature timestamp is in the future.");
        if (expiresAt <= signedAt)
            return (false, "The update manifest expiry is not after its signing time.");
        if (expiresAt <= nowUtc)
            return (false, "The update manifest has expired.");
        if (expiresAt - signedAt > TimeSpan.FromDays(MaxManifestLifetimeDays))
            return (false, "The update manifest validity period is too long.");

        UpdateSigningKey? key = null;
        foreach (var candidate in keys)
        {
            if (string.Equals(candidate.KeyId, manifest.KeyId, StringComparison.OrdinalIgnoreCase))
            {
                key = candidate;
                break;
            }
        }
        if (key == null)
            return (false, "The update manifest is signed with an unknown key id: " + manifest.KeyId);
        if (key.Revoked)
            return (false, "The update manifest signing key has been revoked: " + manifest.KeyId);
        if (nowUtc < key.NotBeforeUtc || nowUtc > key.NotAfterUtc)
            return (false, "The update manifest signing key is outside its validity window: " + manifest.KeyId);

        byte[] signature;
        byte[] publicKey;
        try
        {
            signature = Convert.FromBase64String(manifest.Signature);
            publicKey = Convert.FromHexString(key.PublicKeyHex);
        }
        catch
        {
            return (false, "The update manifest signature or pinned public key is not valid base64/hex.");
        }
        if (signature.Length != 64 || publicKey.Length != 32)
            return (false, "The update manifest signature or pinned public key has an invalid length.");

        try
        {
            var verifier = new Ed25519Signer();
            verifier.Init(false, new Ed25519PublicKeyParameters(publicKey, 0));
            byte[] payload = BuildPayload(manifest);
            verifier.BlockUpdate(payload, 0, payload.Length);
            if (!verifier.VerifySignature(signature))
                return (false, "The update manifest Ed25519 signature is invalid.");
        }
        catch (Exception ex)
        {
            return (false, "The update manifest signature could not be verified: " + ex.Message);
        }

        return (true, "Update manifest signature verified (key " + key.KeyId + ").");
    }

    /// <summary>Signs manifest fields with an Ed25519 private key in PKCS#8 PEM format.</summary>
    public static void Sign(UpdateManifest manifest, string privateKeyPemPath, string keyId,
        DateTimeOffset signedAtUtc, DateTimeOffset expiresAtUtc)
    {
        Sign(manifest, LoadPrivateKeyPem(privateKeyPemPath), keyId, signedAtUtc, expiresAtUtc);
    }

    /// <summary>Signs manifest fields with an in-memory Ed25519 private key.</summary>
    public static void Sign(UpdateManifest manifest, Ed25519PrivateKeyParameters privateKey, string keyId,
        DateTimeOffset signedAtUtc, DateTimeOffset expiresAtUtc)
    {
        if (string.IsNullOrWhiteSpace(keyId)) throw new ArgumentException("keyId is required");
        if (expiresAtUtc <= signedAtUtc) throw new ArgumentException("expiry must be after signing time");
        if (privateKey == null) throw new ArgumentNullException(nameof(privateKey));

        manifest.KeyId = keyId;
        manifest.SignedAtUtc = signedAtUtc.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);
        manifest.ExpiresUtc = expiresAtUtc.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);
        manifest.Signature = null;

        byte[] payload = BuildPayload(manifest);
        var signer = new Ed25519Signer();
        signer.Init(true, privateKey);
        signer.BlockUpdate(payload, 0, payload.Length);
        manifest.Signature = Convert.ToBase64String(signer.GenerateSignature());
    }

    /// <summary>Loads an unencrypted PKCS#8 Ed25519 private key PEM (kept outside the repo).</summary>
    public static Ed25519PrivateKeyParameters LoadPrivateKeyPem(string privateKeyPemPath)
    {
        if (!File.Exists(privateKeyPemPath))
            throw new FileNotFoundException("Signing key file not found.", privateKeyPemPath);
        using var reader = new StreamReader(privateKeyPemPath, Encoding.UTF8);
        var pem = new PemReader(reader);
        object? obj = pem.ReadObject();
        return obj switch
        {
            Ed25519PrivateKeyParameters k => k,
            AsymmetricCipherKeyPair pair => pair.Private as Ed25519PrivateKeyParameters
                ?? throw new InvalidDataException("PEM key pair does not contain an Ed25519 private key."),
            _ => throw new InvalidDataException(
                "Unsupported signing key format. Provide an unencrypted PKCS#8 Ed25519 PEM private key.")
        };
    }

    public static string GetPublicKeyHex(Ed25519PrivateKeyParameters privateKey)
    {
        return Convert.ToHexString(privateKey.GeneratePublicKey().GetEncoded()).ToLowerInvariant();
    }

    public const string ProvenanceDomain = "RobloxVPN-ReleaseProvenance-v1";

    /// <summary>Canonical payload for a detached signature over a SHA-256 file hash.</summary>
    public static byte[] BuildFilePayload(string keyId, string sha256Hex)
    {
        if (string.IsNullOrWhiteSpace(keyId)) throw new ArgumentException("keyId is required");
        string sha = (sha256Hex ?? "").Trim().ToLowerInvariant();
        if (sha.Length != 64 || !sha.All(Uri.IsHexDigit))
            throw new ArgumentException("sha256Hex must be 64 hex characters");
        return Encoding.UTF8.GetBytes(ProvenanceDomain + "\n" + keyId + "\n" + sha + "\n");
    }

    /// <summary>Signs a file hash (used for signed release provenance assets).</summary>
    public static string SignFileHash(string sha256Hex, Ed25519PrivateKeyParameters privateKey, string keyId)
    {
        if (privateKey == null) throw new ArgumentNullException(nameof(privateKey));
        byte[] payload = BuildFilePayload(keyId, sha256Hex);
        var signer = new Ed25519Signer();
        signer.Init(true, privateKey);
        signer.BlockUpdate(payload, 0, payload.Length);
        return Convert.ToBase64String(signer.GenerateSignature());
    }

    /// <summary>Verifies a file-hash signature against the pinned (or supplied) keys.</summary>
    public static (bool Ok, string Message) VerifyFileHash(string sha256Hex, string signatureBase64,
        string keyId, DateTimeOffset nowUtc, IEnumerable<UpdateSigningKey>? keys = null)
    {
        if (string.IsNullOrWhiteSpace(signatureBase64) || string.IsNullOrWhiteSpace(keyId))
            return (false, "The file signature is missing keyId or signature.");
        UpdateSigningKey? key = null;
        foreach (var candidate in keys ?? PinnedKeys)
        {
            if (string.Equals(candidate.KeyId, keyId, StringComparison.OrdinalIgnoreCase))
            {
                key = candidate;
                break;
            }
        }
        if (key == null) return (false, "Unknown signing key id: " + keyId);
        if (key.Revoked) return (false, "The signing key has been revoked: " + keyId);
        if (nowUtc < key.NotBeforeUtc || nowUtc > key.NotAfterUtc)
            return (false, "The signing key is outside its validity window: " + keyId);
        byte[] signature;
        byte[] publicKey;
        try
        {
            signature = Convert.FromBase64String(signatureBase64);
            publicKey = Convert.FromHexString(key.PublicKeyHex);
        }
        catch { return (false, "Invalid base64 signature or pinned public key."); }
        if (signature.Length != 64 || publicKey.Length != 32)
            return (false, "Invalid signature or public key length.");
        try
        {
            byte[] payload = BuildFilePayload(keyId, sha256Hex);
            var verifier = new Ed25519Signer();
            verifier.Init(false, new Ed25519PublicKeyParameters(publicKey, 0));
            verifier.BlockUpdate(payload, 0, payload.Length);
            if (!verifier.VerifySignature(signature))
                return (false, "The file signature is invalid.");
        }
        catch (Exception ex) { return (false, "The file signature could not be verified: " + ex.Message); }
        return (true, "File signature verified (key " + key.KeyId + ").");
    }
}
