using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using RobloxVpn.Core;

namespace RobloxVpn.Cli;

internal static class Program
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true
    };

    private static async Task<int> Main(string[] args)
    {
        Console.OutputEncoding = new UTF8Encoding(false);
        string command = args.Length > 0 ? args[0].ToLowerInvariant() : "help";
        if (command is "help" or "-h" or "--help" or "/?")
        {
            PrintUsage();
            return 0;
        }

        try
        {
            if (command == "cleanup")
                return await EmergencyCleanupAsync().ConfigureAwait(false);

            if (command == "wfp-count")
            {
                using var wfp = new WfpIsolation();
                Console.WriteLine(wfp.CountInstalled());
                return 0;
            }

            if (command == "icmp-check")
            {
                var icmp = IcmpEchoBlocker.AreBlocked();
                Console.WriteLine(JsonSerializer.Serialize(new { ok = icmp.Ok, message = icmp.Message }, JsonOptions));
                return icmp.Ok ? 0 : 1;
            }

            if (command == "wfp-tamper")
            {
                // Diagnostic/verification helper only: mutate one of our own WFP filters so the
                // tamper-detection test can prove the guard notices and tears down fail-closed.
                if (args.Length < 2 || !int.TryParse(args[1], out int filterIndex) ||
                    filterIndex < 0 || filterIndex > 17)
                {
                    Console.Error.WriteLine("Usage: wfp-tamper <0..17> [delete|permit]");
                    return 2;
                }
                string mode = args.Length > 2 ? args[2].ToLowerInvariant() : "delete";
                using var wfp = new WfpIsolation();
                if (mode == "delete")
                {
                    wfp.TamperDeleteForTest(filterIndex);
                }
                else if (mode is "permit" or "replace-permit")
                {
                    var tamperSettings = AppSettings.Load();
                    ulong tamperLuid = WfpIsolation.TryGetInterfaceLuid(tamperSettings.TunnelInterface);
                    if (tamperLuid == 0)
                    {
                        Console.Error.WriteLine("The tunnel interface does not exist.");
                        return 1;
                    }
                    wfp.TamperReplaceBlockWithPermitForTest(tamperSettings, tamperLuid, filterIndex);
                }
                else
                {
                    Console.Error.WriteLine("Unknown wfp-tamper mode. Use delete or permit.");
                    return 2;
                }
                Console.WriteLine(JsonSerializer.Serialize(new
                {
                    ok = true, filterIndex, mode, installedAfter = wfp.CountInstalled(),
                    stillVerified = wfp.IsApplied(includeDns: true)
                }, JsonOptions));
                return 0;
            }

            if (command == "session")
                return await RunSessionAsync(args).ConfigureAwait(false);

            if (command == "setup-info")
            {
                Console.WriteLine(JsonSerializer.Serialize(SetupService.GetSnapshot(), JsonOptions));
                return 0;
            }
            if (command is "setup" or "setup-apply" or "setup-repair")
            {
                var outcome = await SetupService.ProvisionAsync(new ConsoleProgress()).ConfigureAwait(false);
                WriteOutcome(outcome);
                return outcome.Ok ? 0 : 1;
            }
            if (command == "import-vpn")
            {
                if (args.Length < 2)
                {
                    Console.Error.WriteLine("import-vpn requires the path to a WireGuard .conf file.");
                    return 2;
                }
                bool test = !args.Any(a => a.Equals("--no-test", StringComparison.OrdinalIgnoreCase));
                var import = await SetupService.ImportVpnConfigAsync(args[1], new ConsoleProgress()).ConfigureAwait(false);
                if (!import.Ok)
                {
                    WriteOutcome(import);
                    return 1;
                }
                if (!test)
                {
                    WriteOutcome(import);
                    return 0;
                }
                var verified = await SetupService.TestVpnAsync(new ConsoleProgress()).ConfigureAwait(false);
                WriteOutcome(verified);
                return verified.Ok ? 0 : 1;
            }
            if (command == "vpn-normalize")
            {
                if (args.Length < 2)
                {
                    Console.Error.WriteLine("vpn-normalize requires the path to a WireGuard .conf file.");
                    return 2;
                }
                string text = File.ReadAllText(args[1]);
                var normalized = VpnConfigHelper.Normalize(text);
                Console.WriteLine(JsonSerializer.Serialize(normalized, JsonOptions));
                return normalized.Ok ? 0 : 1;
            }
            if (command == "test-vpn")
            {
                var tested = await SetupService.TestVpnAsync(new ConsoleProgress()).ConfigureAwait(false);
                WriteOutcome(tested);
                return tested.Ok ? 0 : 1;
            }
            if (command == "install-roblox")
            {
                string? installer = null;
                int installerIndex = Array.FindIndex(args, a => a.Equals("--installer", StringComparison.OrdinalIgnoreCase));
                if (installerIndex >= 0 && installerIndex + 1 < args.Length) installer = args[installerIndex + 1];
                else if (args.Length > 1 && !args[1].StartsWith("--", StringComparison.Ordinal)) installer = args[1];
                bool force = args.Any(a => a.Equals("--force", StringComparison.OrdinalIgnoreCase));
                var installed = await SetupService.InstallRobloxAsync(installer, new ConsoleProgress(), force: force).ConfigureAwait(false);
                WriteOutcome(installed);
                return installed.Ok ? 0 : 1;
            }
            if (command == "download-roblox")
            {
                string path = await SetupService.DownloadRobloxInstallerAsync(new ConsoleProgress()).ConfigureAwait(false);
                Console.WriteLine(path);
                return 0;
            }
            if (command == "assoc-begin")
            {
                var begun = await SetupService.BeginBrowserAssociationAsync(new ConsoleProgress()).ConfigureAwait(false);
                Console.WriteLine(JsonSerializer.Serialize(begun, JsonOptions));
                return begun.Ok ? 0 : 1;
            }
            if (command == "verify-assoc")
            {
                var verified = await SetupService.VerifyAssociationAsync(new ConsoleProgress()).ConfigureAwait(false);
                WriteOutcome(verified);
                return verified.Ok ? 0 : 3;
            }
            if (command == "assoc-end")
            {
                var completed = await SetupService.CompleteBrowserAssociationAsync(new ConsoleProgress()).ConfigureAwait(false);
                WriteOutcome(completed);
                return completed.Ok ? 0 : 1;
            }
            if (command is "protect-signing-key" or "protect-key")
            {
                if (args.Length < 2)
                {
                    Console.Error.WriteLine("protect-signing-key requires the path to a PKCS#8 Ed25519 PEM file.");
                    return 2;
                }
                string pemPath = args[1];
                string blobPath = GetOption(args, "--out") ?? Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "RobloxVPN-Signing", "update-signing-key-2026.rvpn-cng.json");
                string keyName = GetOption(args, "--key-name") ?? SigningKeyStore.DefaultKeyName;
                string provider = GetOption(args, "--provider") ?? "auto";
                string keyId = GetOption(args, "--key-id") ?? UpdateManifestSigner.PinnedKeys[0].KeyId;
                try
                {
                    var info = SigningKeyStore.Protect(pemPath, blobPath, keyName, provider, keyId);
                    Console.WriteLine(JsonSerializer.Serialize(info, JsonOptions));
                    return 0;
                }
                catch (Exception ex)
                {
                    Console.Error.WriteLine("Could not protect the signing key: " + ex.Message);
                    return 1;
                }
            }
            if (command is "sign-manifest" or "sign-update-manifest")
            {
                if (args.Length < 2)
                {
                    Console.Error.WriteLine("sign-manifest requires a manifest path.");
                    return 2;
                }
                string manifestPath = args[1];
                string? keyFile = GetOption(args, "--key");
                string? cngBlob = GetOption(args, "--cng-blob");
                string keyId = GetOption(args, "--key-id") ?? UpdateManifestSigner.PinnedKeys[0].KeyId;
                int days = 180;
                string? daysText = GetOption(args, "--days");
                if (!string.IsNullOrWhiteSpace(daysText) && (!int.TryParse(daysText, out days) || days < 1 || days > 400))
                {
                    Console.Error.WriteLine("--days must be between 1 and 400.");
                    return 2;
                }
                if (string.IsNullOrWhiteSpace(keyFile) && string.IsNullOrWhiteSpace(cngBlob))
                {
                    Console.Error.WriteLine("--key <PKCS#8 Ed25519 PEM file> or --cng-blob <CNG-protected blob> (both outside the repository) is required.");
                    return 2;
                }
                if (!string.IsNullOrWhiteSpace(cngBlob) && !File.Exists(cngBlob))
                {
                    Console.Error.WriteLine("CNG signing-key blob not found: " + cngBlob);
                    return 2;
                }
                if (string.IsNullOrWhiteSpace(cngBlob) && !File.Exists(keyFile))
                {
                    Console.Error.WriteLine("Signing key file not found: " + keyFile);
                    return 2;
                }
                try
                {
                    var manifest = UpdateManifestSigner.LoadManifest(manifestPath)
                                   ?? throw new InvalidDataException("Manifest is empty or invalid.");
                    DateTimeOffset now = DateTimeOffset.UtcNow;
                    if (!string.IsNullOrWhiteSpace(cngBlob))
                    {
                        var cngKey = SigningKeyStore.Unprotect(cngBlob);
                        UpdateManifestSigner.Sign(manifest, cngKey, keyId, now, now.AddDays(days));
                    }
                    else
                    {
                        UpdateManifestSigner.Sign(manifest, keyFile!, keyId, now, now.AddDays(days));
                    }
                    UpdateManifestSigner.SaveManifest(manifestPath, manifest);
                    var check = UpdateManifestSigner.Verify(manifest, DateTimeOffset.UtcNow);
                    Console.WriteLine(JsonSerializer.Serialize(new
                    {
                        ok = check.Ok, message = check.Message, keyId = manifest.KeyId,
                        signedAtUtc = manifest.SignedAtUtc, expiresUtc = manifest.ExpiresUtc,
                        keyProtection = string.IsNullOrWhiteSpace(cngBlob) ? "pem-file" : "windows-cng"
                    }, JsonOptions));
                    return check.Ok ? 0 : 1;
                }
                catch (Exception ex)
                {
                    Console.Error.WriteLine("Could not sign manifest: " + ex.Message);
                    return 1;
                }
            }
            if (command is "verify-manifest" or "verify-update-manifest")
            {
                if (args.Length < 2)
                {
                    Console.Error.WriteLine("verify-manifest requires a manifest path.");
                    return 2;
                }
                try
                {
                    var manifest = UpdateManifestSigner.LoadManifest(args[1])
                                   ?? throw new InvalidDataException("Manifest is empty or invalid.");
                    var check = UpdateManifestSigner.Verify(manifest, DateTimeOffset.UtcNow);
                    Console.WriteLine(JsonSerializer.Serialize(new
                    {
                        ok = check.Ok, message = check.Message, keyId = manifest.KeyId,
                        version = manifest.Version, expiresUtc = manifest.ExpiresUtc
                    }, JsonOptions));
                    return check.Ok ? 0 : 1;
                }
                catch (Exception ex)
                {
                    Console.Error.WriteLine("Could not verify manifest: " + ex.Message);
                    return 1;
                }
            }
            if (command is "sign-file" or "sign-provenance")
            {
                if (args.Length < 2)
                {
                    Console.Error.WriteLine("sign-file requires a file path.");
                    return 2;
                }
                string filePath = args[1];
                string? keyFile = GetOption(args, "--key");
                string? cngBlob = GetOption(args, "--cng-blob");
                string keyId = GetOption(args, "--key-id") ?? UpdateManifestSigner.PinnedKeys[0].KeyId;
                string? signaturePath = GetOption(args, "--sig");
                if (string.IsNullOrWhiteSpace(keyFile) && string.IsNullOrWhiteSpace(cngBlob))
                {
                    Console.Error.WriteLine("--key <PEM> or --cng-blob <blob> is required.");
                    return 2;
                }
                if (!File.Exists(filePath))
                {
                    Console.Error.WriteLine("File not found: " + filePath);
                    return 2;
                }
                try
                {
                    string sha256;
                    using (var stream = File.OpenRead(filePath))
                        sha256 = Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();
                    var key = !string.IsNullOrWhiteSpace(cngBlob)
                        ? SigningKeyStore.Unprotect(cngBlob)
                        : UpdateManifestSigner.LoadPrivateKeyPem(keyFile!);
                    string signature = UpdateManifestSigner.SignFileHash(sha256, key, keyId);
                    if (string.IsNullOrWhiteSpace(signaturePath))
                        signaturePath = filePath + ".sig.json";
                    var document = new
                    {
                        format = "RobloxVPN-ProvenanceSignature-v1",
                        algorithm = "Ed25519",
                        keyId,
                        sha256,
                        signature
                    };
                    File.WriteAllText(signaturePath, JsonSerializer.Serialize(document, JsonOptions) + "\n",
                        new UTF8Encoding(false));
                    var check = UpdateManifestSigner.VerifyFileHash(sha256, signature, keyId, DateTimeOffset.UtcNow);
                    Console.WriteLine(JsonSerializer.Serialize(new
                    {
                        ok = check.Ok, message = check.Message, keyId, sha256,
                        signatureFile = signaturePath,
                        keyProtection = string.IsNullOrWhiteSpace(cngBlob) ? "pem-file" : "windows-cng"
                    }, JsonOptions));
                    return check.Ok ? 0 : 1;
                }
                catch (Exception ex)
                {
                    Console.Error.WriteLine("Could not sign file: " + ex.Message);
                    return 1;
                }
            }
            if (command is "verify-file" or "verify-provenance")
            {
                if (args.Length < 2)
                {
                    Console.Error.WriteLine("verify-file requires a file path.");
                    return 2;
                }
                string filePath = args[1];
                string signaturePath = GetOption(args, "--sig") ?? (filePath + ".sig.json");
                try
                {
                    if (!File.Exists(filePath)) throw new FileNotFoundException("File not found.", filePath);
                    if (!File.Exists(signaturePath)) throw new FileNotFoundException("Signature file not found.", signaturePath);
                    using var document = JsonDocument.Parse(File.ReadAllText(signaturePath));
                    var root = document.RootElement;
                    string format = root.TryGetProperty("format", out var f) ? f.GetString() ?? "" : "";
                    if (format != "RobloxVPN-ProvenanceSignature-v1")
                        throw new InvalidDataException("Unsupported signature file format: " + format);
                    string keyId = root.TryGetProperty("keyId", out var k) ? k.GetString() ?? "" : "";
                    string expectedSha = root.TryGetProperty("sha256", out var s) ? s.GetString() ?? "" : "";
                    string signature = root.TryGetProperty("signature", out var g) ? g.GetString() ?? "" : "";
                    string actualSha;
                    using (var stream = File.OpenRead(filePath))
                        actualSha = Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();
                    bool hashOk = string.Equals(actualSha, expectedSha, StringComparison.OrdinalIgnoreCase);
                    var check = UpdateManifestSigner.VerifyFileHash(actualSha, signature, keyId, DateTimeOffset.UtcNow);
                    bool ok = hashOk && check.Ok;
                    Console.WriteLine(JsonSerializer.Serialize(new
                    {
                        ok, message = hashOk ? check.Message : "File SHA-256 does not match the signed provenance.",
                        keyId, sha256 = actualSha
                    }, JsonOptions));
                    return ok ? 0 : 1;
                }
                catch (Exception ex)
                {
                    Console.Error.WriteLine("Could not verify file: " + ex.Message);
                    return 1;
                }
            }
            if (command == "version")
            {
                Console.WriteLine(JsonSerializer.Serialize(new
                {
                    version = AppInfo.Version,
                    channel = AppInfo.Channel,
                    development = AppInfo.IsDevelopment
                }, JsonOptions));
                return 0;
            }
            if (command == "update-check")
            {
                string? source;
                if (args.Length > 1)
                {
                    source = args[1];
                }
                else
                {
                    try { source = UpdateService.ResolveFeedSource(AppSettings.Load()); }
                    catch (Exception ex)
                    {
                        Console.Error.WriteLine("Could not read settings: " + ex.Message);
                        return 1;
                    }
                }
                var check = await UpdateService.CheckAsync(source).ConfigureAwait(false);
                Console.WriteLine(JsonSerializer.Serialize(check, JsonOptions));
                return check.Ok ? 0 : 1;
            }
            if (command == "update-scan")
            {
                var appSettings = AppSettings.Load();
                var best = await UpdateService.FindAvailableAsync(appSettings).ConfigureAwait(false);
                Console.WriteLine(JsonSerializer.Serialize(new
                {
                    currentVersion = AppInfo.Version,
                    channel = AppInfo.Channel,
                    available = best
                }, JsonOptions));
                return 0;
            }
            if (command == "update")
                return await RunUpdateAsync(args).ConfigureAwait(false);

            AppSettings settings = AppSettings.Load();

            switch (command)
            {
                case "status":
                {
                    string? password = TryReadPassword(out string? passwordError);
                    var orchestrator = new ProtectionOrchestrator(settings, password ?? "");
                    var status = await orchestrator.GetStatusAsync(probe: true, checkAssociations: password != null)
                        .ConfigureAwait(false);
                    if (password == null)
                        AppLogger.Warn("status: associations not checked (" + passwordError + ").");
                    Console.WriteLine(JsonSerializer.Serialize(status, JsonOptions));
                    return 0;
                }
                case "guard-status":
                {
                    var response = await GuardClient.StatusAsync().ConfigureAwait(false);
                    Console.WriteLine(JsonSerializer.Serialize(response, JsonOptions));
                    return response.Ok ? 0 : 1;
                }
                case "arm":
                    return SpawnSession("none", null);
                case "start-roblox":
                    return SpawnSession("roblox", null);
                case "open-browser":
                {
                    string? url = args.Length > 1 ? args[1] : null;
                    return SpawnSession("browser", url);
                }
                case "disarm":
                case "stop-env":
                {
                    var orchestrator = new ProtectionOrchestrator(settings, "");
                    var result = await orchestrator.StopEnvironmentAsync().ConfigureAwait(false);
                    WriteOutcome(result);
                    return result.Ok ? 0 : 1;
                }
                case "check-assoc":
                {
                    string password = ReadPasswordRequired();
                    var orchestrator = new ProtectionOrchestrator(settings, password);
                    var check = await orchestrator.CheckAssociationsAsync().ConfigureAwait(false);
                    Console.WriteLine(JsonSerializer.Serialize(check, JsonOptions));
                    return check.Configured ? 0 : 3;
                }
                case "find-roblox":
                {
                    var orchestrator = new ProtectionOrchestrator(settings, "");
                    Console.WriteLine(orchestrator.FindRobloxExe() ?? "");
                    return 0;
                }
                case "vpn":
                {
                    var orchestrator = new ProtectionOrchestrator(settings, "");
                    var snap = await orchestrator.Vpn.GetSnapshotAsync(probe: true).ConfigureAwait(false);
                    Console.WriteLine(JsonSerializer.Serialize(snap, JsonOptions));
                    return snap.Ready ? 0 : 1;
                }
                case "audio-list":
                {
                    var list = AudioDeviceService.List();
                    Console.WriteLine(JsonSerializer.Serialize(list, JsonOptions));
                    return list.Ok ? 0 : 1;
                }
                case "env-dump":
                {
                    string password = ReadPasswordRequired();
                    string dir = Path.Combine(settings.EnvironmentProfile, "AppData", "Local", "RobloxVPN");
                    Directory.CreateDirectory(dir);
                    string outFile = Path.Combine(dir, "env-dump.txt");
                    if (File.Exists(outFile)) File.Delete(outFile);
                    EnvProcessLauncher.Launch(settings, password,
                        Path.Combine(Environment.SystemDirectory, "cmd.exe"),
                        $"/d /c set > \"{outFile}\"", hidden: true, wait: true, timeoutMs: 15000);
                    await Task.Delay(200).ConfigureAwait(false);
                    foreach (var line in File.ReadAllLines(outFile)
                                 .Where(l => l.StartsWith("USER", StringComparison.OrdinalIgnoreCase) ||
                                             l.StartsWith("HOME", StringComparison.OrdinalIgnoreCase) ||
                                             l.StartsWith("APP", StringComparison.OrdinalIgnoreCase) ||
                                             l.StartsWith("LOCAL", StringComparison.OrdinalIgnoreCase) ||
                                             l.StartsWith("TEMP=", StringComparison.OrdinalIgnoreCase) ||
                                             l.StartsWith("TMP=", StringComparison.OrdinalIgnoreCase) ||
                                             l.StartsWith("PATH=", StringComparison.OrdinalIgnoreCase)))
                        Console.WriteLine(line);
                    return 0;
                }
                case "run-env":
                {
                    if (args.Length < 2)
                    {
                        Console.Error.WriteLine("run-env requires an executable path.");
                        return 2;
                    }
                    string password = ReadPasswordRequired();
                    string exe = args[1];
                    string arguments = string.Join(" ", args.Skip(2).Select(QuoteArgument));
                    var result = EnvProcessLauncher.Launch(settings, password, exe, arguments,
                        hidden: true, wait: true, timeoutMs: 120000);
                    Console.WriteLine(JsonSerializer.Serialize(result, JsonOptions));
                    return 0;
                }
                case "wfp-hold":
                {
                    int seconds = args.Length > 1 && int.TryParse(args[1], out int parsed) ? parsed : 30;
                    bool noDns = args.Any(a => a.Equals("--no-dns", StringComparison.OrdinalIgnoreCase));
                    return await RunWfpHoldAsync(settings, seconds, includeDns: !noDns).ConfigureAwait(false);
                }
                default:
                    Console.Error.WriteLine("Unknown command: " + command);
                    PrintUsage();
                    return 2;
            }
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine("ERROR: " + ex.Message);
            return 1;
        }
    }

    private static async Task<int> RunSessionAsync(string[] args)
    {
        string app = GetOption(args, "--app") ?? "none";
        string? url = GetOption(args, "--url");
        int maxSeconds = 0;
        if (int.TryParse(GetOption(args, "--max-seconds"), out int parsedSeconds))
            maxSeconds = parsedSeconds;
        bool quiet = args.Any(a => a.Equals("--quiet", StringComparison.OrdinalIgnoreCase));

        AppSettings settings = AppSettings.Load();
        string password = app == "none" ? "" : ReadPasswordRequired();
        var orchestrator = new ProtectionOrchestrator(settings, password);
        int pid = Environment.ProcessId;
        DateTime startUtc = OwnerProcess.GetCurrentStartUtc();

        using var cts = new CancellationTokenSource();
        var heartbeatTask = Task.Run(async () =>
        {
            while (!cts.IsCancellationRequested)
            {
                OwnerHeartbeat.Write(pid, startUtc);
                try { await Task.Delay(2000, cts.Token).ConfigureAwait(false); }
                catch (OperationCanceledException) { break; }
            }
        });

        try
        {
            OwnerHeartbeat.Write(pid, startUtc);
            ActionOutcome outcome;
            if (app == "roblox")
                outcome = await orchestrator.StartRobloxAsync().ConfigureAwait(false);
            else if (app == "browser")
                outcome = await orchestrator.OpenBrowserAsync(url).ConfigureAwait(false);
            else
                outcome = await orchestrator.EnsureProtectedAsync().ConfigureAwait(false);

            AppLogger.Info($"Session ({app}): start {(outcome.Ok ? "ok" : "failed")}: {outcome.Message}");
            if (!outcome.Ok)
            {
                if (!quiet) WriteError(outcome.Message);
                await orchestrator.StopEnvironmentAsync().ConfigureAwait(false);
                return 1;
            }

            DateTime launched = DateTime.UtcNow;
            DateTime lastSeen = DateTime.MinValue;
            bool sawApp = false;
            while (true)
            {
                await Task.Delay(1000).ConfigureAwait(false);
                if (maxSeconds > 0 && DateTime.UtcNow - launched > TimeSpan.FromSeconds(maxSeconds)) break;

                var guard = await GuardClient.StatusAsync().ConfigureAwait(false);
                if (!guard.Ok || guard.Status?.Phase != "Active") break;

                if (app != "none")
                {
                    int count = EnvironmentProcessManager.GetManagedProcesses(settings).Count;
                    if (count > 0)
                    {
                        sawApp = true;
                        lastSeen = DateTime.UtcNow;
                    }
                    else if (sawApp && DateTime.UtcNow - lastSeen > TimeSpan.FromSeconds(5))
                    {
                        break;
                    }
                    else if (!sawApp && DateTime.UtcNow - launched > TimeSpan.FromSeconds(45))
                    {
                        break;
                    }
                }
            }
            return 0;
        }
        catch (Exception ex)
        {
            AppLogger.Error("Session failed: " + ex.Message);
            if (!quiet) WriteError(ex.Message);
            return 1;
        }
        finally
        {
            cts.Cancel();
            try { await heartbeatTask.ConfigureAwait(false); } catch { }
            try { await orchestrator.StopEnvironmentAsync().ConfigureAwait(false); } catch { }
            OwnerHeartbeat.Delete(pid);
        }
    }

    private static async Task<int> RunUpdateAsync(string[] args)
    {
        bool yes = args.Any(a => a.Equals("--yes", StringComparison.OrdinalIgnoreCase));
        bool downloadOnly = args.Any(a => a.Equals("--download-only", StringComparison.OrdinalIgnoreCase));
        string? file = GetOption(args, "--file");
        string? expectedSha = GetOption(args, "--sha256");

        string? source = null;
        for (int i = 1; i < args.Length; i++)
        {
            if (args[i].Equals("--file", StringComparison.OrdinalIgnoreCase) ||
                args[i].Equals("--sha256", StringComparison.OrdinalIgnoreCase))
            {
                i++;
                continue;
            }
            if (args[i].StartsWith("--", StringComparison.Ordinal)) continue;
            source = args[i];
            break;
        }

        if (!string.IsNullOrWhiteSpace(file))
        {
            var package = UpdateService.InspectInstaller(file);
            if (!package.Ok)
            {
                Console.Error.WriteLine(package.Message);
                return 1;
            }
            if (string.IsNullOrWhiteSpace(expectedSha) || expectedSha.Trim().Length != 64 ||
                !expectedSha.Trim().All(Uri.IsHexDigit))
            {
                Console.Error.WriteLine(
                    "A SHA-256 checksum is required with --file. " +
                    "Pass --sha256 <64 hex characters> from the release page.");
                return 2;
            }
            return await ApplyInstallerAsync(file, package.Version, expectedSha, yes).ConfigureAwait(false);
        }

        if (string.IsNullOrWhiteSpace(source))
        {
            try { source = UpdateService.ResolveFeedSource(AppSettings.Load()); }
            catch (Exception ex)
            {
                Console.Error.WriteLine("Could not read settings: " + ex.Message);
                return 1;
            }
        }

        if (string.IsNullOrWhiteSpace(source))
        {
            Console.Error.WriteLine("No update source. Pass a manifest URL/file, set updateFeedUrl in settings.json, or use --file <installer.exe>.");
            return 2;
        }

        var check = await UpdateService.CheckAsync(source).ConfigureAwait(false);
        if (!check.Ok)
        {
            Console.WriteLine(JsonSerializer.Serialize(check, JsonOptions));
            return 1;
        }
        if (!check.UpdateAvailable)
        {
            Console.WriteLine(JsonSerializer.Serialize(new
            {
                ok = true,
                message = check.Message,
                currentVersion = AppInfo.Version,
                manifestVersion = check.Manifest?.Version
            }, JsonOptions));
            return 0;
        }

        var idle = await UpdateService.EnsureIdleForUpdateAsync().ConfigureAwait(false);
        if (!idle.Ok)
        {
            Console.Error.WriteLine(idle.Message);
            return 1;
        }

        var manifest = check.Manifest!;
        if (!yes && !downloadOnly &&
            !Confirm($"تثبيت الإصدار {manifest.Version}؟ سيُغلق التطبيق مؤقتاً ثم يُفتح من جديد."))
            return 3;

        var download = await UpdateService.DownloadAsync(check, new ConsoleDownloadProgress()).ConfigureAwait(false);
        if (!download.Ok || string.IsNullOrWhiteSpace(download.FilePath))
        {
            Console.Error.WriteLine(download.Message);
            return 1;
        }

        if (downloadOnly)
        {
            Console.WriteLine(JsonSerializer.Serialize(new
            {
                ok = true,
                message = download.Message,
                fromVersion = AppInfo.Version,
                toVersion = manifest.Version,
                installer = download.FilePath,
                sha256 = manifest.Sha256,
                downloadedOnly = true
            }, JsonOptions));
            return 0;
        }

        var helper = UpdateService.StartUpdateHelper(download.FilePath, Environment.ProcessId, manifest.Sha256);
        Console.WriteLine(JsonSerializer.Serialize(new
        {
            ok = helper.Ok,
            message = helper.Message,
            fromVersion = AppInfo.Version,
            toVersion = manifest.Version,
            installer = download.FilePath,
            helperPid = helper.HelperPid
        }, JsonOptions));
        return helper.Ok ? 0 : 1;
    }

    private static async Task<int> ApplyInstallerAsync(string file, string packageVersion, string? expectedSha, bool yes)
    {
        var idle = await UpdateService.EnsureIdleForUpdateAsync().ConfigureAwait(false);
        if (!idle.Ok)
        {
            Console.Error.WriteLine(idle.Message);
            return 1;
        }

        string label = string.IsNullOrWhiteSpace(packageVersion) ? file : packageVersion;
        if (!yes && !Confirm($"تثبيت ملف التحديث {label}؟ سيُغلق التطبيق مؤقتاً ثم يُفتح من جديد."))
            return 3;

        var helper = UpdateService.StartUpdateHelper(file, Environment.ProcessId, expectedSha);
        Console.WriteLine(JsonSerializer.Serialize(new
        {
            ok = helper.Ok,
            message = helper.Message,
            fromVersion = AppInfo.Version,
            packageVersion,
            installer = file,
            helperPid = helper.HelperPid
        }, JsonOptions));
        return helper.Ok ? 0 : 1;
    }

    private static bool Confirm(string message)
    {
        try
        {
            Console.Error.Write(message + " [y/N] ");
            if (Console.IsInputRedirected) return false;
            string? answer = Console.ReadLine();
            return answer != null &&
                   (answer.Equals("y", StringComparison.OrdinalIgnoreCase) ||
                    answer.Equals("yes", StringComparison.OrdinalIgnoreCase) ||
                    answer.Equals("نعم", StringComparison.OrdinalIgnoreCase));
        }
        catch
        {
            return false;
        }
    }

    private static int SpawnSession(string app, string? url)
    {
        string exe = Environment.ProcessPath ?? AppPaths.CliExe;
        var psi = new ProcessStartInfo
        {
            FileName = exe,
            UseShellExecute = false,
            CreateNoWindow = true,
            WorkingDirectory = Path.GetDirectoryName(exe) ?? Environment.CurrentDirectory
        };
        psi.ArgumentList.Add("session");
        psi.ArgumentList.Add("--app");
        psi.ArgumentList.Add(app);
        psi.ArgumentList.Add("--quiet");
        if (!string.IsNullOrWhiteSpace(url))
        {
            psi.ArgumentList.Add("--url");
            psi.ArgumentList.Add(url);
        }
        using var process = Process.Start(psi) ?? throw new InvalidOperationException("Could not start the session owner.");
        Console.WriteLine(JsonSerializer.Serialize(new
        {
            ok = true,
            message = "Session owner started. The guard will stop everything automatically when this process exits or the VPN fails.",
            ownerPid = process.Id,
            app
        }, JsonOptions));
        return 0;
    }

    private static async Task<int> RunWfpHoldAsync(AppSettings settings, int seconds, bool includeDns)
    {
        ulong luid = WfpIsolation.TryGetInterfaceLuid(settings.TunnelInterface);
        if (luid == 0)
        {
            Console.Error.WriteLine("The tunnel interface does not exist. Start the tunnel first.");
            return 1;
        }
        using var isolation = new WfpIsolation();
        isolation.Apply(settings, luid, includeDns);
        Console.WriteLine($"WFP isolation applied for {seconds}s (includeDns={includeDns}, LUID={luid}).");
        try
        {
            await Task.Delay(TimeSpan.FromSeconds(seconds)).ConfigureAwait(false);
        }
        finally
        {
            isolation.RemoveAll();
        }
        Console.WriteLine("WFP isolation removed.");
        return 0;
    }

    private static async Task<int> EmergencyCleanupAsync()
    {
        var messages = new List<string>();
        AppSettings? settings = null;
        try { settings = AppSettings.Load(); }
        catch (Exception ex) { messages.Add("Settings: " + ex.Message); }

        // First ask the guard to stop the session. It is idempotent.
        GuardResponse? guardResponse = null;
        try
        {
            var service = new System.ServiceProcess.ServiceController(GuardPaths.ServiceName);
            service.Refresh();
            if (service.Status == System.ServiceProcess.ServiceControllerStatus.Running)
                guardResponse = await GuardClient.DeactivateAsync("emergency-cleanup").ConfigureAwait(false);
            service.Dispose();
        }
        catch (Exception ex)
        {
            messages.Add("Guard: " + ex.Message);
        }

        bool envClear = false;
        if (settings != null)
        {
            try
            {
                var disabled = await EnvironmentAccount.SetEnabledAsync(settings, false).ConfigureAwait(false);
                if (!disabled.Ok) messages.Add(disabled.Message);
            }
            catch (Exception ex) { messages.Add("Account: " + ex.Message); }
            try
            {
                envClear = EnvironmentProcessManager.SweepAllEnvironmentProcesses(settings, TimeSpan.FromSeconds(10));
            }
            catch (Exception ex) { messages.Add("Environment sweep: " + ex.Message); }
        }
        else
        {
            // Without settings we cannot map RobloxEnv; only allow filter removal when none exist.
            try
            {
                using var probe = new WfpIsolation();
                envClear = probe.CountInstalled() == 0 && IcmpEchoBlocker.AreBlocked().Ok == false;
            }
            catch { envClear = false; }
        }

        string tunnelService = settings?.TunnelService ?? "WireGuardTunnel$RobloxVPN";
        if (envClear)
        {
            try { WfpIsolation.RemoveAllStandalone(); messages.Add("WFP per-account isolation removed."); }
            catch (Exception ex) { messages.Add("WFP cleanup: " + ex.Message); }
            var icmp = IcmpEchoBlocker.Remove();
            if (!icmp.Ok) messages.Add(icmp.Message);
            await WindowsServiceHelper.StopIfRunningAsync(tunnelService).ConfigureAwait(false);
            await WindowsServiceHelper.SetManualAsync(tunnelService).ConfigureAwait(false);
            await WindowsServiceHelper.EnsureNotAutoStartAsync("WireGuardManager").ConfigureAwait(false);
        }
        else
        {
            messages.Add("FAIL-CLOSED: RobloxEnv could not be confirmed empty; WFP/ICMP protections and the tunnel were kept.");
        }

        if (settings != null)
        {
            var legacy = await LegacyCleanup.RestoreIfNeededAsync(settings).ConfigureAwait(false);
            if (!legacy.Ok) messages.Add(legacy.Message);
        }

        try { if (File.Exists(GuardPaths.SessionFile)) File.Delete(GuardPaths.SessionFile); } catch { }
        OwnerHeartbeat.DeleteAll();

        Console.WriteLine(JsonSerializer.Serialize(new
        {
            ok = envClear,
            message = envClear
                ? "Emergency cleanup completed. Host internet and LAN are not filtered by RobloxVPN."
                : "Emergency cleanup could not stop every RobloxEnv process; protective filters were kept (fail-closed).",
            guard = guardResponse?.Message,
            details = messages
        }, JsonOptions));
        return envClear ? 0 : 1;
    }

    private static string? GetOption(string[] args, string name)
    {
        for (int i = 0; i < args.Length - 1; i++)
        {
            if (args[i].Equals(name, StringComparison.OrdinalIgnoreCase))
                return args[i + 1];
        }
        return null;
    }

    private static string QuoteArgument(string value)
    {
        if (value.Length == 0) return "\"\"";
        if (!value.Any(c => char.IsWhiteSpace(c) || c == '"')) return value;
        return "\"" + value.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"";
    }

    private static string? TryReadPassword(out string? error)
    {
        try
        {
            error = null;
            return SecretStore.ReadEnvironmentPassword();
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return null;
        }
    }

    private static string ReadPasswordRequired()
    {
        return SecretStore.ReadEnvironmentPassword();
    }

    private static void WriteError(string message)
    {
        try { Console.Error.WriteLine(message); } catch { }
    }

    private static void WriteOutcome(ActionOutcome outcome)
    {
        var payload = new
        {
            ok = outcome.Ok,
            message = outcome.Message,
            vpn = outcome.Vpn
        };
        Console.WriteLine(JsonSerializer.Serialize(payload, JsonOptions));
    }

    private sealed class ConsoleProgress : IProgress<SetupProgress>
    {
        public void Report(SetupProgress value)
        {
            try
            {
                if (!string.IsNullOrWhiteSpace(value.Message))
                    Console.Error.WriteLine("[setup] " + value.Message);
            }
            catch
            {
                // Progress output must never break setup.
            }
        }
    }

    private sealed class ConsoleDownloadProgress : IProgress<double>
    {
        private int _lastPercent = -10;

        public void Report(double value)
        {
            try
            {
                int percent = (int)Math.Round(Math.Clamp(value, 0, 1) * 100);
                if (percent >= 100 || percent - _lastPercent >= 10)
                {
                    _lastPercent = percent;
                    Console.Error.WriteLine($"[update] {percent}%");
                }
            }
            catch
            {
                // Progress output must never break the update.
            }
        }
    }

    private static void PrintUsage()
    {
        Console.WriteLine("RobloxVPN CLI (must run elevated)");
        Console.WriteLine("  version         Print the installed app version and update channel");
        Console.WriteLine("  update-check [manifest-url-or-file]  Check the configured update feed (or the supplied manifest)");
        Console.WriteLine("  update-scan     Query the configured feed / OneDrive release channel for an available update");
        Console.WriteLine("  update [manifest-url-or-file] [--yes] [--download-only]  Download/verify a newer installer and apply it in place");
        Console.WriteLine("  update --file <installer.exe> --sha256 <hex> [--yes]  Apply an installer sent to you (checksum required)");
        Console.WriteLine("  sign-manifest <manifest.json> --key <pem> --key-id <id> [--days N]  Sign an update manifest (Ed25519)");
        Console.WriteLine("  sign-manifest <manifest.json> --cng-blob <blob> --key-id <id> [--days N]  Sign with a Windows CNG-protected Ed25519 key");
        Console.WriteLine("  protect-signing-key <pem> [--out <blob>] [--key-name <name>] [--provider auto|tpm|software]  Seal an Ed25519 PEM with CNG (TPM when available)");
        Console.WriteLine("  verify-manifest <manifest.json>  Verify an update manifest signature and expiry");
        Console.WriteLine("  sign-file <file> --key <pem>|--cng-blob <blob> --key-id <id> [--sig <path>]  Create a detached Ed25519 provenance signature");
        Console.WriteLine("  verify-file <file> [--sig <path>]  Verify a detached provenance signature against the pinned key");
        Console.WriteLine("  setup-info      Show first-run setup status as JSON (account, guard, VPN, Roblox, browser)");
        Console.WriteLine("  setup-apply     Run automatic provisioning/repair (account, secret, settings, guard, tunnel)");
        Console.WriteLine("  import-vpn <file>  Import/normalize a WireGuard .conf, install the tunnel and test it (--no-test skips the test)");
        Console.WriteLine("  test-vpn        Start a short protected session to verify tunnel, handshake and egress country");
        Console.WriteLine("  vpn-normalize <file>  Show how an imported WireGuard config would be normalized (no changes written)");
        Console.WriteLine("  download-roblox Download the official Roblox installer into the cache folder");
        Console.WriteLine("  install-roblox  Download and install official Roblox for the environment account (--installer <path> for a local file, --force to reinstall)");
        Console.WriteLine("  assoc-begin     Guided browser-default helper: enable the environment account with a temporary password");
        Console.WriteLine("  assoc-end       Guided browser-default helper: rotate the password, disable the account and restore the guard");
        Console.WriteLine("  verify-assoc    Run a short protected session and verify RobloxEnv's HTTP/HTTPS default browser");
        Console.WriteLine("  status          Current protection, VPN, guard, environment and association status");
        Console.WriteLine("  guard-status    Guard service status");
        Console.WriteLine("  arm             Start a held protected session (no app)");
        Console.WriteLine("  start-roblox    Start a protected session and launch official Roblox");
        Console.WriteLine("  open-browser    Start a protected session and launch the internal browser (optional URL)");
        Console.WriteLine("  session         Run the session owner in the foreground (--app none|roblox|browser)");
        Console.WriteLine("  disarm          Stop environment apps, remove isolation and stop the VPN (host is never blocked)");
        Console.WriteLine("  stop-env        Same as disarm: full stop, host restored");
        Console.WriteLine("  cleanup         Emergency cleanup: guard, WFP, account, tunnel and legacy firewall state");
        Console.WriteLine("  check-assoc     Verify environment HTTP/HTTPS handlers (requires an active protected session)");
        Console.WriteLine("  find-roblox     Print the discovered official Roblox executable path");
        Console.WriteLine("  vpn             Probe and print VPN state");
        Console.WriteLine("  audio-list      List playback/recording audio devices and current defaults");
        Console.WriteLine("  run-env <exe>   Run a diagnostic command as the environment account");
        Console.WriteLine("  wfp-hold <n>    Diagnostic: hold direct WFP isolation for n seconds (--no-dns optional)");
        Console.WriteLine("  wfp-count       Diagnostic: print the number of installed RobloxVPN WFP filters");
        Console.WriteLine("  icmp-check      Diagnostic: inspect the two RobloxVPN ICMP echo firewall rules");
        Console.WriteLine("  wfp-tamper <0..17> [delete|permit]  Diagnostic: tamper one own WFP filter (tamper-detection tests only)");
    }
}
