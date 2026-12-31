using System.Diagnostics;
using System.Reflection;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using Org.BouncyCastle.Crypto.Parameters;
using Org.BouncyCastle.Crypto.Signers;
using Org.BouncyCastle.Security;
using RobloxVpn.Core;

namespace RobloxVpn.SecurityTests;

internal static class Program
{
    private static int _pass, _fail, _skip;

    private static int Main()
    {
        Console.WriteLine("RobloxVPN security unit tests (non-mutating where possible)");
        Run("filesystem: normal file opens via handle identity", FilesystemNormalOpen);
        Run("filesystem: directory junction is rejected", FilesystemJunctionRejected);
        Run("filesystem: path through junction fails handle identity", FilesystemJunctionIdentityMismatch);
        Run("filesystem: atomic write rejects junction parent", FilesystemJunctionWriteRejected);
        Run("filesystem: atomic write leaves no temp files", FilesystemAtomicWriteClean);
        Run("filesystem: handle identity mismatch against another path rejected", FilesystemHandleMismatch);
        Run("ed25519: valid signature accepted", Ed25519Valid);
        Run("ed25519: tampered manifest rejected", Ed25519Tampered);
        Run("ed25519: expired manifest rejected", Ed25519Expired);
        Run("ed25519: future signedAt rejected", Ed25519Future);
        Run("ed25519: unknown key id rejected", Ed25519UnknownKey);
        Run("ed25519: revoked key rejected", Ed25519Revoked);
        Run("ed25519: rotation accepts old and new key while both trusted", Ed25519RotationOverlap);
        Run("ed25519: overlong lifetime rejected", Ed25519LongLifetime);
        Run("ed25519: key outside validity window rejected", Ed25519KeyOutsideWindow);
        Run("ed25519: not-yet-valid key rejected", Ed25519KeyNotYetValid);
        Run("ed25519: repository feeds verify with pinned production key", Ed25519RepositoryFeeds);
        Run("cng: software KSP seals Ed25519 seed and signs a manifest", CngSoftwareRoundTrip);
        Run("cng: TPM-backed key seals Ed25519 seed and signs a manifest (needs TPM)", CngTpmRoundTrip);
        Run("updateservice: legacy manifest reader accepts signed feed", LegacyReaderAcceptsSignedFeed);
        Run("update service: signed downgrade manifest rejected", UpdateServiceDowngradeRejected);
        Run("update service: unsigned manifest rejected", UpdateServiceUnsignedRejected);
        Run("update service: tampered signed manifest rejected", UpdateServiceTamperedRejected);
        Run("update service: signed stable feed accepted", UpdateServiceFeedAccepted);
        Run("update service: installer product name accepts ROshield and legacy Roblox VPN", UpdateServiceInstallerProductNames);
        Run("branding: protocol ids and feed URL stay compatible with 2.5.18", BrandingCompatibilityContract);
        Run("filesystem: pre-created directory ACL + junction (requires admin)", FilesystemPreCreatedAdminOnly);

        Console.WriteLine();
        Console.WriteLine($"RESULT pass={_pass} fail={_fail} skip={_skip}");
        return _fail == 0 ? 0 : 1;
    }

    private static void Run(string name, Action test)
    {
        try
        {
            test();
            _pass++;
            Console.WriteLine("PASS  " + name);
        }
        catch (SkipException ex)
        {
            _skip++;
            Console.WriteLine("SKIP  " + name + " — " + ex.Message);
        }
        catch (Exception ex)
        {
            _fail++;
            Console.WriteLine("FAIL  " + name + " — " + ex.GetType().Name + ": " + ex.Message);
            if (Environment.GetEnvironmentVariable("RVPN_TEST_TRACE") == "1")
                Console.WriteLine(ex.ToString());
        }
    }

    private static void Assert(bool condition, string message)
    {
        if (!condition) throw new Exception(message);
    }

    // ---------------------------------------------------------------- filesystem

    private static string NewTempDir()
    {
        string dir = Path.Combine(Path.GetTempPath(), "rvpn-sectest-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }

    private static void FilesystemNormalOpen()
    {
        string root = NewTempDir();
        try
        {
            string file = Path.Combine(root, "normal.txt");
            File.WriteAllText(file, "hello");
            using var stream = SecureFileSystem.OpenReadExact(file);
            using var reader = new StreamReader(stream);
            Assert(reader.ReadToEnd() == "hello", "content mismatch");
        }
        finally { TryDeleteTree(root); }
    }

    private static void CreateJunction(string link, string target)
    {
        var psi = new ProcessStartInfo
        {
            FileName = Path.Combine(Environment.SystemDirectory, "cmd.exe"),
            Arguments = $"/c mklink /J \"{link}\" \"{target}\"",
            UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true
        };
        using var p = Process.Start(psi)!;
        string output = p.StandardOutput.ReadToEnd() + p.StandardError.ReadToEnd();
        p.WaitForExit(10000);
        if (!Directory.Exists(link))
            throw new SkipException("Could not create a junction in this environment: " + output.Trim());
    }

    private static void FilesystemJunctionRejected()
    {
        string root = NewTempDir();
        string target = Path.Combine(root, "target");
        string link = Path.Combine(root, "link");
        Directory.CreateDirectory(target);
        try
        {
            CreateJunction(link, target);
            bool rejected = false;
            try { SecureFileSystem.RejectReparsePoint(link); }
            catch (IOException) { rejected = true; }
            Assert(rejected, "RejectReparsePoint did not reject the junction");

            rejected = false;
            try { SecureFileSystem.RejectReparsePointsInTree(root); }
            catch (IOException) { rejected = true; }
            Assert(rejected, "RejectReparsePointsInTree did not detect the nested junction");
        }
        finally
        {
            try { Directory.Delete(link, false); } catch { }
            TryDeleteTree(root);
        }
    }

    private static void FilesystemJunctionIdentityMismatch()
    {
        string root = NewTempDir();
        string target = Path.Combine(root, "target");
        string link = Path.Combine(root, "link");
        Directory.CreateDirectory(target);
        File.WriteAllText(Path.Combine(target, "secret.txt"), "inside target");
        try
        {
            CreateJunction(link, target);
            // OpenReadExact should detect via the opened handle that link\secret.txt resolves to
            // target\secret.txt, not the requested textual path.
            bool rejected = false;
            try
            {
                using var s = SecureFileSystem.OpenReadExact(Path.Combine(link, "secret.txt"));
            }
            catch (IOException) { rejected = true; }
            Assert(rejected, "handle-identity validation accepted a path through a junction");
        }
        finally
        {
            try { Directory.Delete(link, false); } catch { }
            TryDeleteTree(root);
        }
    }

    private static void FilesystemJunctionWriteRejected()
    {
        string root = NewTempDir();
        string target = Path.Combine(root, "target");
        string link = Path.Combine(root, "link");
        Directory.CreateDirectory(target);
        try
        {
            CreateJunction(link, target);
            bool rejected = false;
            try
            {
                SecureFileSystem.WriteAllTextAtomic(Path.Combine(link, "new.txt"), "x", Encoding.UTF8, restrictAcl: false);
            }
            catch (IOException) { rejected = true; }
            Assert(rejected, "atomic write accepted a junction as the parent directory");
            Assert(!File.Exists(Path.Combine(target, "new.txt")), "file was written through the junction");
        }
        finally
        {
            try { Directory.Delete(link, false); } catch { }
            TryDeleteTree(root);
        }
    }

    private static void FilesystemAtomicWriteClean()
    {
        string root = NewTempDir();
        try
        {
            string file = Path.Combine(root, "settings.json");
            SecureFileSystem.WriteAllTextAtomic(file, "{\"a\":1}", Encoding.UTF8, restrictAcl: false);
            SecureFileSystem.WriteAllTextAtomic(file, "{\"a\":2}", Encoding.UTF8, restrictAcl: false);
            Assert(File.ReadAllText(file) == "{\"a\":2}", "content was not replaced");
            Assert(Directory.GetFiles(root, "*.tmp").Length == 0, "leftover temp file");
        }
        finally { TryDeleteTree(root); }
    }

    private static void FilesystemHandleMismatch()
    {
        string root = NewTempDir();
        try
        {
            string file = Path.Combine(root, "a.txt");
            File.WriteAllText(file, "a");
            using var stream = SecureFileSystem.OpenReadExact(file);
            bool rejected = false;
            try
            {
                SecureFileSystem.ValidateHandlePath(stream.SafeFileHandle, Path.Combine(root, "b.txt"));
            }
            catch (IOException) { rejected = true; }
            Assert(rejected, "ValidateHandlePath accepted a handle for a different expected path");
        }
        finally { TryDeleteTree(root); }
    }

    private static bool IsElevated()
    {
        using var identity = WindowsIdentity.GetCurrent();
        var principal = new WindowsPrincipal(identity);
        return principal.IsInRole(WindowsBuiltInRole.Administrator);
    }

    private static void FilesystemPreCreatedAdminOnly()
    {
        if (!IsElevated())
            throw new SkipException("requires an elevated administrator (run tests/Test-NoLeak.ps1 elevated)");
        // This path is also covered by the elevated PowerShell suite. It exercises:
        // - a pre-created root with a world-writable ACE and a junction inside must be rejected;
        // - after EnsureSecureDirectory, only SYSTEM/Administrators remain and owner is Administrators;
        // - newly written files inherit the restricted DACL.
        string root = NewTempDir();
        string victim = Path.Combine(root, "victim");
        Directory.CreateDirectory(victim);
        try
        {
            // Give a non-admin well-known SID write access explicitly (attack simulation).
            var dirInfo = new DirectoryInfo(root);
            var security = dirInfo.GetAccessControl();
            var everyone = new SecurityIdentifier(WellKnownSidType.WorldSid, null);
            security.AddAccessRule(new FileSystemAccessRule(everyone, FileSystemRights.Modify,
                InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None,
                AccessControlType.Allow));
            dirInfo.SetAccessControl(security);

            bool rejected = false;
            string link = Path.Combine(root, "junction");
            try { CreateJunction(link, victim); } catch (SkipException) { }
            if (Directory.Exists(link))
            {
                try { SecureFileSystem.EnsureSecureDirectory(root, recursive: true); }
                catch (IOException) { rejected = true; }
                Assert(rejected, "secure directory accepted a tree containing a junction");
                Directory.Delete(link, false);
            }

            SecureFileSystem.EnsureSecureDirectory(root, recursive: true);
            var acl = new DirectoryInfo(root).GetAccessControl();
            Assert(acl.GetOwner(typeof(SecurityIdentifier)).Equals(
                new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null)), "owner is not Administrators");
            var rules = acl.GetAccessRules(true, true, typeof(SecurityIdentifier)).Cast<FileSystemAccessRule>().ToList();
            var system = new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null);
            var admins = new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null);
            Assert(rules.All(r => r.IdentityReference.Equals(system) || r.IdentityReference.Equals(admins)),
                "unexpected principal remains in DACL");

            string file = Path.Combine(root, "new.txt");
            SecureFileSystem.WriteAllTextAtomic(file, "ok", Encoding.UTF8);
            var fileRules = new FileInfo(file).GetAccessControl()
                .GetAccessRules(true, true, typeof(SecurityIdentifier)).Cast<FileSystemAccessRule>().ToList();
            Assert(fileRules.All(r => r.IdentityReference.Equals(system) || r.IdentityReference.Equals(admins)),
                "new file DACL contains an unexpected principal");
        }
        finally { TryDeleteTree(root); }
    }

    private static void TryDeleteTree(string root)
    {
        try { if (Directory.Exists(root)) Directory.Delete(root, true); } catch { }
    }

    // ---------------------------------------------------------------- Ed25519

    private static UpdateManifest NewManifest() => new()
    {
        Schema = 1,
        Product = AppInfo.ManifestProduct,
        Channel = AppInfo.StableChannel,
        Version = "9.9.9",
        Url = "https://github.com/hep9/RobloxVPN/releases/download/v9.9.9/RobloxVPN-Setup-9.9.9.exe",
        Sha256 = new string('a', 64),
        Size = 123456,
        Notes = "test manifest نوت",
        PublishedUtc = "2026-12-29T12:00:00Z",
        MinVersion = "2.1.0"
    };

    private static readonly DateTimeOffset Now = new(2026, 12, 29, 12, 0, 0, TimeSpan.Zero);

    private static (Ed25519PrivateKeyParameters Priv, string PubHex) NewKey()
    {
        var priv = new Ed25519PrivateKeyParameters(new SecureRandom());
        return (priv, Convert.ToHexString(priv.GeneratePublicKey().GetEncoded()).ToLowerInvariant());
    }

    private static UpdateManifest SignWith(UpdateManifest m, Ed25519PrivateKeyParameters priv, string keyId,
        DateTimeOffset signedAt, DateTimeOffset expiresAt)
    {
        m.KeyId = keyId;
        m.SignedAtUtc = signedAt.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ssZ");
        m.ExpiresUtc = expiresAt.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ssZ");
        m.Signature = null;
        byte[] payload = UpdateManifestSigner.BuildPayload(m);
        var signer = new Ed25519Signer();
        signer.Init(true, priv);
        signer.BlockUpdate(payload, 0, payload.Length);
        m.Signature = Convert.ToBase64String(signer.GenerateSignature());
        return m;
    }

    private static UpdateSigningKey KeyFor(string id, string pubHex, bool revoked = false) =>
        new(id, pubHex, Now.AddDays(-10), Now.AddDays(800), revoked);

    private static void Ed25519Valid()
    {
        var (priv, pub) = NewKey();
        var m = SignWith(NewManifest(), priv, "test-a", Now, Now.AddDays(30));
        var r = UpdateManifestSigner.Verify(m, Now.AddHours(1), new[] { KeyFor("test-a", pub) });
        Assert(r.Ok, r.Message);
    }

    private static void Ed25519Tampered()
    {
        var (priv, pub) = NewKey();
        var m = SignWith(NewManifest(), priv, "test-a", Now, Now.AddDays(30));
        m.Version = "9.9.10";
        var r = UpdateManifestSigner.Verify(m, Now.AddHours(1), new[] { KeyFor("test-a", pub) });
        Assert(!r.Ok, "tampered manifest was accepted");
    }

    private static void Ed25519Expired()
    {
        var (priv, pub) = NewKey();
        var m = SignWith(NewManifest(), priv, "test-a", Now, Now.AddDays(1));
        var r = UpdateManifestSigner.Verify(m, Now.AddDays(2), new[] { KeyFor("test-a", pub) });
        Assert(!r.Ok && r.Message.Contains("expired", StringComparison.OrdinalIgnoreCase), "expired manifest was accepted");
    }

    private static void Ed25519Future()
    {
        var (priv, pub) = NewKey();
        var m = SignWith(NewManifest(), priv, "test-a", Now.AddHours(2), Now.AddDays(30));
        var r = UpdateManifestSigner.Verify(m, Now, new[] { KeyFor("test-a", pub) });
        Assert(!r.Ok, "future-signed manifest was accepted");
    }

    private static void Ed25519UnknownKey()
    {
        var (priv, _) = NewKey();
        var (_, otherPub) = NewKey();
        var m = SignWith(NewManifest(), priv, "test-a", Now, Now.AddDays(30));
        var r = UpdateManifestSigner.Verify(m, Now.AddHours(1), new[] { KeyFor("test-b", otherPub) });
        Assert(!r.Ok, "manifest signed by an unknown key was accepted");
    }

    private static void Ed25519Revoked()
    {
        var (priv, pub) = NewKey();
        var m = SignWith(NewManifest(), priv, "test-a", Now, Now.AddDays(30));
        var r = UpdateManifestSigner.Verify(m, Now.AddHours(1), new[] { KeyFor("test-a", pub, revoked: true) });
        Assert(!r.Ok && r.Message.Contains("revoked", StringComparison.OrdinalIgnoreCase), "revoked key was accepted");
    }

    private static void Ed25519RotationOverlap()
    {
        var (oldPriv, oldPub) = NewKey();
        var (newPriv, newPub) = NewKey();
        var keys = new[] { KeyFor("test-old", oldPub), KeyFor("test-new", newPub) };
        var oldSigned = SignWith(NewManifest(), oldPriv, "test-old", Now, Now.AddDays(30));
        Assert(UpdateManifestSigner.Verify(oldSigned, Now.AddHours(1), keys).Ok, "old key rejected during overlap");
        var newSigned = SignWith(NewManifest(), newPriv, "test-new", Now, Now.AddDays(30));
        Assert(UpdateManifestSigner.Verify(newSigned, Now.AddHours(1), keys).Ok, "new key rejected during overlap");
        var revokedKeys = new[] { KeyFor("test-old", oldPub, revoked: true), KeyFor("test-new", newPub) };
        Assert(!UpdateManifestSigner.Verify(oldSigned, Now.AddHours(1), revokedKeys).Ok, "revoked old key accepted");
        Assert(UpdateManifestSigner.Verify(newSigned, Now.AddHours(1), revokedKeys).Ok, "new key rejected after old revocation");
    }

    private static void Ed25519LongLifetime()
    {
        var (priv, pub) = NewKey();
        var m = SignWith(NewManifest(), priv, "test-a", Now, Now.AddDays(401));
        var r = UpdateManifestSigner.Verify(m, Now.AddHours(1), new[] { KeyFor("test-a", pub) });
        Assert(!r.Ok, "overlong manifest lifetime was accepted");
    }

    private static void Ed25519KeyOutsideWindow()
    {
        var (priv, pub) = NewKey();
        var m = SignWith(NewManifest(), priv, "test-a", Now, Now.AddDays(30));
        var expiredKey = new UpdateSigningKey("test-a", pub, Now.AddDays(-10), Now.AddDays(1));
        var r = UpdateManifestSigner.Verify(m, Now.AddDays(2), new[] { expiredKey });
        Assert(!r.Ok && r.Message.Contains("validity window", StringComparison.OrdinalIgnoreCase),
            "manifest signed with a key outside its validity window was accepted");
    }

    private static void Ed25519KeyNotYetValid()
    {
        var (priv, pub) = NewKey();
        var m = SignWith(NewManifest(), priv, "test-a", Now, Now.AddDays(30));
        var futureKey = new UpdateSigningKey("test-a", pub, Now.AddDays(5), Now.AddDays(800));
        var r = UpdateManifestSigner.Verify(m, Now.AddHours(1), new[] { futureKey });
        Assert(!r.Ok && r.Message.Contains("validity window", StringComparison.OrdinalIgnoreCase),
            "manifest signed with a not-yet-valid key was accepted");
    }

    private static string? FindRepoRoot()
    {
        string? dir = AppContext.BaseDirectory;
        for (int i = 0; i < 10 && dir != null; i++)
        {
            if (File.Exists(Path.Combine(dir, "feed", "update-stable.json")) &&
                Directory.Exists(Path.Combine(dir, "src")))
                return dir;
            dir = Path.GetDirectoryName(dir);
        }
        return null;
    }

    private static void Ed25519RepositoryFeeds()
    {
        string? root = FindRepoRoot();
        if (root == null) throw new SkipException("repository root not found from test output directory");
        foreach (string channel in new[] { "stable", "dev" })
        {
            var manifest = UpdateManifestSigner.LoadManifest(Path.Combine(root, "feed", "update-" + channel + ".json"))
                           ?? throw new Exception("could not load feed " + channel);
            var r = UpdateManifestSigner.Verify(manifest, DateTimeOffset.UtcNow);
            Assert(r.Ok, channel + " feed failed verification: " + r.Message);
        }
    }

    private static string MakeTestKeyPem(Ed25519PrivateKeyParameters privateKey)
    {
        byte[] seed = privateKey.GetEncoded();
        byte[] prefix = Convert.FromHexString("302e020100300506032b657004220420");
        byte[] der = prefix.Concat(seed).ToArray();
        string body = Convert.ToBase64String(der, Base64FormattingOptions.InsertLineBreaks);
        return "-----BEGIN PRIVATE KEY-----\n" + body + "\n-----END PRIVATE KEY-----\n";
    }

    private static void CngRoundTrip(string provider)
    {
        string root = NewTempDir();
        string keyName = "rvpn-sectest-" + Guid.NewGuid().ToString("N");
        string blob = Path.Combine(root, "key.rvpn-cng.json");
        bool created = false;
        try
        {
            var (priv, pub) = NewKey();
            string pem = Path.Combine(root, "key.pem");
            File.WriteAllText(pem, MakeTestKeyPem(priv));
            CngKeyProtectionInfo info;
            try
            {
                info = SigningKeyStore.Protect(pem, blob, keyName, provider, "test-cng");
                created = true;
            }
            catch (Exception ex) when (provider == "tpm")
            {
                throw new SkipException("TPM Platform Crypto Provider unavailable: " + ex.Message);
            }
            string expectedKind = provider == "tpm" ? "tpm" : "software";
            Assert(info.ProviderKind == expectedKind, "unexpected provider kind: " + info.ProviderKind);
            Assert(info.PublicKeyHex == pub, "protected blob public key differs from the generated key");

            var unsealed = SigningKeyStore.Unprotect(blob);
            Assert(UpdateManifestSigner.GetPublicKeyHex(unsealed) == pub, "unsealed public key differs");

            var manifest = UpdateManifestSigner.LoadManifest(RepoFile("tests", "fixtures", "update-unsigned.json"))
                           ?? throw new Exception("could not load unsigned fixture");
            UpdateManifestSigner.Sign(manifest, unsealed, "test-cng", Now, Now.AddDays(30));
            var ok = UpdateManifestSigner.Verify(manifest, Now.AddHours(1), new[] { KeyFor("test-cng", pub) });
            Assert(ok.Ok, "manifest signed with the unsealed CNG key was rejected: " + ok.Message);

            manifest.Version += "-tamper";
            var bad = UpdateManifestSigner.Verify(manifest, Now.AddHours(1), new[] { KeyFor("test-cng", pub) });
            Assert(!bad.Ok, "tampered manifest signed with the unsealed CNG key was accepted");
        }
        finally
        {
            if (created)
            {
                try { SigningKeyStore.DeletePersistedKey(blob); } catch { }
            }
            TryDeleteTree(root);
        }
    }

    private static void CngSoftwareRoundTrip() => CngRoundTrip("software");
    private static void CngTpmRoundTrip() => CngRoundTrip("tpm");

    /// <summary>Shape of the pre-signing manifest reader (only the old fields).</summary>
    private sealed class LegacyManifest
    {
        public int Schema { get; set; }
        public string Product { get; set; } = "";
        public string Channel { get; set; } = "";
        public string Version { get; set; } = "";
        public string Url { get; set; } = "";
        public string Sha256 { get; set; } = "";
        public long Size { get; set; }
        public string? Notes { get; set; }
        public string? PublishedUtc { get; set; }
        public string? MinVersion { get; set; }
    }

    private static void LegacyReaderAcceptsSignedFeed()
    {
        string path = RepoFile("feed", "update-stable.json");
        var options = new JsonSerializerOptions { PropertyNameCaseInsensitive = true };
        string json = File.ReadAllText(path);
        var legacy = JsonSerializer.Deserialize<LegacyManifest>(json, options);
        Assert(legacy != null, "legacy reader could not deserialize signed feed");
        using var document = JsonDocument.Parse(json);
        string currentVersion = document.RootElement.GetProperty("version").GetString() ?? "";
        Assert(legacy!.Schema == 1 && legacy.Product == "RobloxVPN" && legacy.Channel == "stable",
            "legacy fields missing after deserialization");
        Assert(legacy.Version == currentVersion && currentVersion.Length > 0 &&
               legacy.Sha256.Length == 64 && legacy.Size > 0,
            "legacy readable values changed");
    }

    private static string RepoFile(params string[] parts)
    {
        string root = FindRepoRoot() ?? throw new SkipException("repository root not found from test output directory");
        string path = root;
        foreach (string part in parts) path = Path.Combine(path, part);
        if (!File.Exists(path)) throw new SkipException("fixture not found: " + path);
        return path;
    }

    private static void UpdateServiceDowngradeRejected()
    {
        var r = UpdateService.CheckAsync(RepoFile("tests", "fixtures", "update-older-signed.json"))
            .GetAwaiter().GetResult();
        Assert(!r.Ok, "signed downgrade manifest was accepted");
        Assert(r.Message.Contains("downgrade", StringComparison.OrdinalIgnoreCase) ||
               r.Message.Contains("أقدم", StringComparison.Ordinal),
            "unexpected rejection message: " + r.Message);
    }

    private static void UpdateServiceUnsignedRejected()
    {
        var r = UpdateService.CheckAsync(RepoFile("tests", "fixtures", "update-unsigned.json"))
            .GetAwaiter().GetResult();
        Assert(!r.Ok && r.Message.Contains("unsigned", StringComparison.OrdinalIgnoreCase),
            "unsigned manifest was not rejected as unsigned: " + r.Message);
    }

    private static void UpdateServiceTamperedRejected()
    {
        var r = UpdateService.CheckAsync(RepoFile("tests", "fixtures", "update-tampered.json"))
            .GetAwaiter().GetResult();
        Assert(!r.Ok && r.Message.Contains("signature is invalid", StringComparison.OrdinalIgnoreCase),
            "tampered signed manifest was not rejected: " + r.Message);
    }

    private static void UpdateServiceFeedAccepted()
    {
        var r = UpdateService.CheckAsync(RepoFile("feed", "update-stable.json")).GetAwaiter().GetResult();
        Assert(r.Ok, "signed stable feed rejected: " + r.Message);
        Assert(r.Manifest != null && r.Manifest.KeyId == "rvpn-26b7af5c", "unexpected key id");
        using var document = JsonDocument.Parse(File.ReadAllText(RepoFile("feed", "update-stable.json")));
        string currentVersion = document.RootElement.GetProperty("version").GetString() ?? "";
        Assert(r.Manifest!.Version == currentVersion, "stable feed version mismatch: " + r.Manifest.Version);
        Assert(r.UpdateAvailable || currentVersion == AppInfo.Version,
            "signed stable feed should parse cleanly against test build " + AppInfo.Version);
    }

    private static void UpdateServiceInstallerProductNames()
    {
        Assert(UpdateService.IsInstallerProductName("ROshield"), "plain ROshield installer name was rejected");
        Assert(UpdateService.IsInstallerProductName("ROshield (Roblox VPN compatible)"),
            "compatibility installer product name was rejected");
        Assert(UpdateService.IsInstallerProductName("Roblox VPN 2.5.18"),
            "legacy Roblox VPN installer name was rejected");
        Assert(!UpdateService.IsInstallerProductName("Notepad"), "unrelated product name was accepted");
        Assert(!UpdateService.IsInstallerProductName(null), "null product name was accepted");
        Assert(!UpdateService.IsInstallerProductName("   "), "blank product name was accepted");
    }

    private static void BrandingCompatibilityContract()
    {
        // The display brand is free to change, but the update protocol of installed 2.5.18
        // copies and the location of the published feed must stay compatible.
        Assert(AppInfo.ProductName == "ROshield", "display name changed unexpectedly: " + AppInfo.ProductName);
        Assert(AppInfo.ManifestProduct == "RobloxVPN",
            "update protocol product id must stay RobloxVPN for 2.5.18 clients");
        Assert(AppInfo.DefaultUpdateFeedBaseUrl == "https://raw.githubusercontent.com/hep9/RobloxVPN/main/feed/",
            "built-in update feed URL changed; installed 2.5.18 copies rely on it");
        Assert(UpdateManifestSigner.PayloadDomain == "RobloxVPN-UpdateManifest-v1",
            "manifest signature domain changed");
        Assert(UpdateManifestSigner.ProvenanceDomain == "RobloxVPN-ReleaseProvenance-v1",
            "provenance signature domain changed");

        string iss = File.ReadAllText(RepoFile("packaging", "RobloxVPN.iss"));
        Assert(iss.Contains("#define MyCompatProductName \"ROshield (Roblox VPN compatible)\"", StringComparison.Ordinal) &&
               iss.Contains("VersionInfoProductName={#MyCompatProductName}", StringComparison.Ordinal),
            "installer VersionInfo compatibility marker is missing");
        Assert(iss.Contains("DefaultDirName={autopf}\\RobloxVPN", StringComparison.Ordinal),
            "installer directory must stay RobloxVPN for in-place upgrade");
        Assert(iss.Contains("OutputBaseFilename=ROshield-Setup-{#MyAppVersion}", StringComparison.Ordinal),
            "installer output name is not ROshield-Setup");

        string pkg = File.ReadAllText(RepoFile("build", "package.ps1"));
        int productIds = System.Text.RegularExpressions.Regex.Matches(
            pkg, "product\\s*=\\s*'RobloxVPN'").Count;
        Assert(productIds >= 2,
            "packaged update manifest/provenance no longer keeps the RobloxVPN protocol product id");

        string helper = File.ReadAllText(RepoFile("scripts", "Update-RobloxVpn.ps1"));
        Assert(helper.Contains("-notlike '*ROshield*'", StringComparison.Ordinal) &&
               helper.Contains("-notlike '*Roblox VPN*'", StringComparison.Ordinal),
            "update helper no longer accepts both installer product names");
        Assert(helper.Contains("Get-FileHash -LiteralPath $InstallerPath -Algorithm SHA256", StringComparison.Ordinal),
            "update helper SHA-256 verification is missing");
    }

    private sealed class SkipException : Exception
    {
        public SkipException(string message) : base(message) { }
    }
}
