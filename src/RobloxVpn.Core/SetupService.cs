using System.ComponentModel;
using System.Diagnostics;
using System.Net;
using System.Net.Http;
using System.ServiceProcess;
using System.Text;
using Microsoft.Win32;

namespace RobloxVpn.Core;

public sealed record SetupProgress(string Message, int? Percent = null);

public sealed class SetupSnapshot
{
    public bool SettingsPresent { get; set; }
    public bool AccountExists { get; set; }
    public bool SecretReadable { get; set; }
    public bool GuardInstalled { get; set; }
    public bool GuardRunning { get; set; }
    public bool WireGuardInstalled { get; set; }
    public bool TunnelServiceInstalled { get; set; }
    public bool VpnConfigPresent { get; set; }
    public bool VpnConfigValid { get; set; }
    public string? VpnConfigMessage { get; set; }
    public bool RobloxInstalled { get; set; }
    public string? RobloxExe { get; set; }
    public bool BrowserInstalled { get; set; }
    public bool WebView2Installed { get; set; }
    public bool AssociationsConfigured { get; set; }
    public bool CoreReady { get; set; }
    public bool ReadyToPlay { get; set; }
    public List<string> Issues { get; set; } = new();
    public string? SettingsError { get; set; }
}

/// <summary>
    /// First-run provisioning and repair for ROshield. This is what makes a fresh machine
/// usable without manual PowerShell: it creates the isolated Windows account, stores the
/// DPAPI secret, installs/starts the guard service, imports/normalizes a WireGuard config,
/// creates the tunnel service, downloads/installs Roblox into the environment account and
/// guides the one remaining interactive step (the environment account's default browser).
/// </summary>
public static class SetupService
{
    public const string DefaultVpnProvider = "WireGuard VPN";
    private const string GuardScriptRelative = @"scripts\Install-GuardService.ps1";
    private const string RegisterBrowserScriptRelative = @"scripts\Register-EnvironmentBrowser.ps1";
    private static readonly string[] DefaultForbiddenCountries =
    {
        "SA", "AE", "KW", "QA", "BH", "OM", "YE", "IQ", "IR"
    };

    // ---------------------------------------------------------------------
    // Status
    // ---------------------------------------------------------------------

    public static SetupSnapshot GetSnapshot()
    {
        var snapshot = new SetupSnapshot();
        AppSettings? settings = TryLoadSettings(out string? settingsError);
        snapshot.SettingsPresent = settings != null;
        snapshot.SettingsError = settingsError;
        string user = settings?.EnvironmentUser ?? "RobloxEnv";

        snapshot.AccountExists = EnvironmentAccount.Exists(user);
        try
        {
            SecretStore.ReadEnvironmentPassword();
            snapshot.SecretReadable = true;
        }
        catch
        {
            snapshot.SecretReadable = false;
        }

        snapshot.GuardInstalled = ServiceExists(GuardPaths.ServiceName, out bool guardRunning);
        snapshot.GuardRunning = guardRunning;
        snapshot.WireGuardInstalled = File.Exists(AppPaths.WireGuardExe);
        string tunnelService = settings?.TunnelService ?? "WireGuardTunnel$RobloxVPN";
        snapshot.TunnelServiceInstalled = ServiceExists(tunnelService, out _);

        snapshot.VpnConfigPresent = File.Exists(AppPaths.WireGuardConfigFile);
        if (snapshot.VpnConfigPresent)
        {
            var validation = TunnelConfigValidator.Validate(AppPaths.WireGuardConfigFile);
            snapshot.VpnConfigValid = validation.Ok;
            snapshot.VpnConfigMessage = validation.Message;
        }

        string? roblox = RobloxLocator.Find(settings, persist: false);
        snapshot.RobloxInstalled = roblox != null;
        snapshot.RobloxExe = roblox;
        snapshot.BrowserInstalled = File.Exists(AppPaths.BrowserExe);
        snapshot.WebView2Installed = WebView2Detector.IsInstalled();
        snapshot.AssociationsConfigured = settings?.AssociationsConfigured ?? false;

        snapshot.CoreReady = snapshot.SettingsPresent && snapshot.AccountExists && snapshot.SecretReadable &&
                             snapshot.GuardInstalled && snapshot.WireGuardInstalled &&
                             snapshot.VpnConfigPresent && snapshot.VpnConfigValid &&
                             snapshot.TunnelServiceInstalled;
        snapshot.ReadyToPlay = snapshot.CoreReady && snapshot.RobloxInstalled;

        if (!snapshot.SettingsPresent) snapshot.Issues.Add("Application settings are missing.");
        if (!snapshot.AccountExists) snapshot.Issues.Add("The isolated Windows account is missing.");
        if (snapshot.SettingsPresent && !snapshot.SecretReadable)
            snapshot.Issues.Add("The environment account secret is not readable for this Windows user.");
        if (!snapshot.GuardInstalled) snapshot.Issues.Add("The guard service is not installed.");
        if (!snapshot.WireGuardInstalled) snapshot.Issues.Add("WireGuard for Windows is not installed.");
        if (!snapshot.VpnConfigPresent) snapshot.Issues.Add("No WireGuard VPN configuration has been imported.");
        else if (!snapshot.VpnConfigValid) snapshot.Issues.Add("The WireGuard configuration is invalid: " + snapshot.VpnConfigMessage);
        else if (!snapshot.TunnelServiceInstalled) snapshot.Issues.Add("The WireGuard tunnel service is not installed.");
        if (!snapshot.RobloxInstalled) snapshot.Issues.Add("Official Roblox is not installed for the environment account.");
        return snapshot;
    }

    /// <summary>True when the launcher should open the setup assistant before its dashboard.</summary>
    public static bool IsSetupRequired()
    {
        try
        {
            var snapshot = GetSnapshot();
            return !snapshot.CoreReady || !snapshot.RobloxInstalled;
        }
        catch
        {
            return true;
        }
    }

    // ---------------------------------------------------------------------
    // Automatic provisioning
    // ---------------------------------------------------------------------

    public static async Task<ActionOutcome> ProvisionAsync(IProgress<SetupProgress>? progress = null,
        CancellationToken ct = default)
    {
        // Every early failure is logged: the setup dialog shows it only once, and a silent
        // failure leaves nothing in app.log to diagnose (as happened with the profile bug).
        static ActionOutcome Fail(string message)
        {
            AppLogger.Error("Setup: " + message);
            return ActionOutcome.Fail(message);
        }

        try
        {
            var active = await GuardClient.StatusAsync(ct).ConfigureAwait(false);
            if (active.Ok && active.Status != null && active.Status.Phase != "Idle")
                return Fail(
                    "A protected session is running. Stop Roblox and the browser (Stop Environment) before running setup.");

            progress?.Report(new SetupProgress("Preparing data folders and restricting permissions...", 5));
            EnsureDataDirectoriesAndAcls();

            AppSettings settings = TryLoadSettings(out _) ?? new AppSettings();
            settings.Normalize();
            string user = settings.EnvironmentUser;

            progress?.Report(new SetupProgress("Preparing the isolated Windows account...", 15));
            bool secretOk = TryReadSecret(out string? existingPassword);
            bool accountExists = EnvironmentAccount.Exists(user);
            string password;
            bool secretChanged = false;
            if (!accountExists)
            {
                password = PasswordGenerator.Strong();
                var created = EnvironmentAccount.EnsureCreated(user, password);
                if (!created.Ok) return Fail(created.Message);
                secretChanged = true;
            }
            else if (!secretOk)
            {
                password = PasswordGenerator.Strong();
                var changed = EnvironmentAccount.SetPassword(user, password);
                if (!changed.Ok) return Fail(changed.Message);
                secretChanged = true;
            }
            else
            {
                password = existingPassword!;
            }

            if (accountExists)
            {
                var group = EnvironmentAccount.EnsureInUsersGroup(user);
                if (!group.Ok) return Fail(group.Message);
            }

            string? sid = EnvironmentAccount.TryGetSid(user);
            if (string.IsNullOrWhiteSpace(sid))
                return Fail($"Could not resolve the SID for the local account '{user}'.");

            settings.EnvironmentSid = sid;
            if (string.IsNullOrWhiteSpace(settings.EnvironmentProfile))
                settings.EnvironmentProfile = Path.Combine(@"C:\Users", user);

            var profile = EnvironmentAccount.EnsureProfile(user, sid, settings.EnvironmentProfile);
            if (!profile.Ok) return Fail(profile.Message);

            // Best effort: make the internal browser visible as an available browser for
            // RobloxEnv (persistent hive) even before the guided default-browser step.
            var browserRegistration = RegisterBrowserOffline(settings);
            if (!browserRegistration.Ok)
                AppLogger.Warn("Setup: internal browser registration skipped: " + browserRegistration.Message);

            if (secretChanged || !File.Exists(AppPaths.EnvPasswordFile))
                SecretStore.WriteEnvironmentPassword(password);

            if (settings.ForbiddenEgressCountries.Count == 0)
                settings.ForbiddenEgressCountries = DefaultForbiddenCountries.ToList();
            if (string.IsNullOrWhiteSpace(settings.VpnProvider))
                settings.VpnProvider = DefaultVpnProvider;
            if (string.IsNullOrWhiteSpace(settings.KillSwitchScript))
                settings.KillSwitchScript = AppPaths.KillSwitchScript;
            settings.Version = "2";
            settings.Save();
            AppLogger.Info("Setup: settings and environment account provisioned.");

            progress?.Report(new SetupProgress("Installing and starting the guard service...", 35));
            var guard = await EnsureGuardServiceAsync(ct).ConfigureAwait(false);
            if (!guard.Ok) return Fail(guard.Message);

            if (File.Exists(AppPaths.WireGuardConfigFile))
            {
                progress?.Report(new SetupProgress("Checking the WireGuard tunnel service...", 50));
                var tunnel = await EnsureTunnelServiceAsync(ct).ConfigureAwait(false);
                if (!tunnel.Ok) return Fail(tunnel.Message);
            }

            // Normal idle state: keep the account disabled whenever no session is active.
            if (await EnvironmentAccount.IsEnabledAsync(settings, ct).ConfigureAwait(false))
            {
                var disable = await EnvironmentAccount.SetEnabledAsync(settings, false, ct).ConfigureAwait(false);
                if (!disable.Ok) AppLogger.Warn("Setup: " + disable.Message);
            }

            var snapshot = GetSnapshot();
            string summary = snapshot.CoreReady
                ? "Automatic setup is complete. The guard is running and idle."
                : "Automatic setup finished, but more steps are still needed: " + string.Join(" ", snapshot.Issues);
            progress?.Report(new SetupProgress(summary, 100));
            return ActionOutcome.Success(summary);
        }
        catch (OperationCanceledException)
        {
            return ActionOutcome.Fail("Setup was cancelled.");
        }
        catch (Exception ex)
        {
            AppLogger.Error("Setup provisioning failed: " + ex);
            return ActionOutcome.Fail("Automatic setup failed: " + ex.Message);
        }
    }

    private static void EnsureDataDirectoriesAndAcls()
    {
        // Ownership + protected DACL (SYSTEM/Administrators only) are established before any
        // sensitive file is written; reparse points anywhere in the tree are rejected.
        SecureFileSystem.EnsureSecureDirectory(AppPaths.DataRoot, recursive: true);
        foreach (var dir in new[]
                 {
                     AppPaths.ConfigDir, AppPaths.SecretsDir, AppPaths.StateDir,
                     Path.Combine(AppPaths.StateDir, "ipc"), AppPaths.LogsDir
                 })
        {
            SecureFileSystem.EnsureSecureDirectory(dir, recursive: false);
        }
    }

    // ---------------------------------------------------------------------
    // Services
    // ---------------------------------------------------------------------

    public static async Task<(bool Ok, string Message)> EnsureGuardServiceAsync(CancellationToken ct = default)
    {
        if (!File.Exists(AppPaths.GuardExe))
            return (false, "The guard executable is missing: " + AppPaths.GuardExe);

        string script = Path.Combine(AppPaths.InstallRoot, GuardScriptRelative);
        bool exists = ServiceExists(GuardPaths.ServiceName, out bool running);
        string? image = GetServiceImagePath(GuardPaths.ServiceName);
        bool pathOk = image != null && image.IndexOf(AppPaths.GuardExe, StringComparison.OrdinalIgnoreCase) >= 0;

        if (!exists || !pathOk)
        {
            if (!File.Exists(script))
                return (false, "The guard installer script is missing: " + script);
            var result = await ScriptRunner.RunPowerShellAsync(script, "", 180000, ct).ConfigureAwait(false);
            if (!result.Ok)
                return (false, "Installing the guard service failed: " + result.Summary);
        }

        if (!await WaitForServiceAsync(GuardPaths.ServiceName, ServiceControllerStatus.Running,
                TimeSpan.FromSeconds(20), ct).ConfigureAwait(false))
        {
            try
            {
                using var sc = new ServiceController(GuardPaths.ServiceName);
                sc.Refresh();
                if (sc.Status == ServiceControllerStatus.Stopped) sc.Start();
            }
            catch (Exception ex)
            {
                // StartPending/PausePending can reject Start; the wait below decides.
                AppLogger.Warn("Setup: guard start attempt: " + ex.Message);
            }
            if (!await WaitForServiceAsync(GuardPaths.ServiceName, ServiceControllerStatus.Running,
                    TimeSpan.FromSeconds(30), ct).ConfigureAwait(false))
                return (false, "The guard service did not reach the Running state.");
        }

        return (true, "Guard service is running.");
    }

    public static async Task<(bool Ok, string Message)> EnsureTunnelServiceAsync(CancellationToken ct = default)
    {
        AppSettings settings = TryLoadSettings(out _) ?? new AppSettings();
        settings.Normalize();
        string configPath = AppPaths.WireGuardConfigFile;
        if (!File.Exists(configPath))
            return (false, "No WireGuard configuration has been imported yet.");
        if (!File.Exists(AppPaths.WireGuardExe))
            return (false, "WireGuard for Windows is not installed.");

        bool exists = ServiceExists(settings.TunnelService, out _);
        string? image = GetServiceImagePath(settings.TunnelService);
        bool pathOk = image != null && image.IndexOf(configPath, StringComparison.OrdinalIgnoreCase) >= 0;
        if (exists && pathOk)
        {
            await SetServiceManualAsync(settings.TunnelService, "demand", ct).ConfigureAwait(false);
            await StopServiceIfRunningAsync(settings.TunnelService, ct).ConfigureAwait(false);
            return (true, "WireGuard tunnel service is configured.");
        }

        try { await StopServiceIfRunningAsync(settings.TunnelService, ct).ConfigureAwait(false); } catch { }
        if (exists)
        {
            await RunProcessAsync(AppPaths.WireGuardExe,
                new[] { "/uninstalltunnelservice", settings.TunnelName }, 40000, ct).ConfigureAwait(false);
            await Task.Delay(700, ct).ConfigureAwait(false);
        }

        var install = await RunProcessAsync(AppPaths.WireGuardExe,
            new[] { "/installtunnelservice", configPath }, 90000, ct).ConfigureAwait(false);
        AppLogger.Info("Setup: tunnel service install exit " + install.ExitCode + (install.ExitCode == 0 ? "." : ": " + install.Output));
        if (install.ExitCode != 0)
            return (false, "Could not install the WireGuard tunnel service: " + install.Output);

        bool nowExists = false;
        for (int i = 0; i < 25 && !nowExists; i++)
        {
            await Task.Delay(400, ct).ConfigureAwait(false);
            nowExists = ServiceExists(settings.TunnelService, out _);
        }
        if (!nowExists)
            return (false, "WireGuard reported success but the tunnel service was not created.");

        await SetServiceManualAsync(settings.TunnelService, "demand", ct).ConfigureAwait(false);
        await StopServiceIfRunningAsync(settings.TunnelService, ct).ConfigureAwait(false);
        return (true, "WireGuard tunnel service installed and kept manual.");
    }

    private static async Task SetServiceManualAsync(string serviceName, string startMode, CancellationToken ct)
    {
        if (!ServiceExists(serviceName, out _)) return;
        await RunProcessAsync("sc.exe", new[] { "config", serviceName, "start=", startMode }, 20000, ct)
            .ConfigureAwait(false);
    }

    private static async Task StopServiceIfRunningAsync(string serviceName, CancellationToken ct)
    {
        if (!ServiceExists(serviceName, out bool running) || !running) return;
        try
        {
            using var sc = new ServiceController(serviceName);
            sc.Stop();
            var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(25);
            while (DateTime.UtcNow < deadline)
            {
                ct.ThrowIfCancellationRequested();
                sc.Refresh();
                if (sc.Status == ServiceControllerStatus.Stopped) return;
                await Task.Delay(300, ct).ConfigureAwait(false);
            }
        }
        catch
        {
            // Best effort: the guard's own stop/cleanup handles the tunnel.
        }
    }

    public static async Task StopGuardAsync(CancellationToken ct = default)
    {
        if (!ServiceExists(GuardPaths.ServiceName, out bool running) || !running) return;
        try
        {
            using var sc = new ServiceController(GuardPaths.ServiceName);
            sc.Stop();
            var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(45);
            while (DateTime.UtcNow < deadline)
            {
                ct.ThrowIfCancellationRequested();
                sc.Refresh();
                if (sc.Status == ServiceControllerStatus.Stopped) return;
                await Task.Delay(400, ct).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch
        {
            // The guard is stopped or already stopping; StartGuardAsync will report problems.
        }
    }

    public static async Task<(bool Ok, string Message)> StartGuardAsync(CancellationToken ct = default)
    {
        if (!ServiceExists(GuardPaths.ServiceName, out bool running)) return (false, "The guard service is not installed.");
        if (!running)
        {
            try
            {
                using var sc = new ServiceController(GuardPaths.ServiceName);
                sc.Start();
            }
            catch (Exception ex)
            {
                return (false, "Could not start the guard service: " + ex.Message);
            }
        }
        if (!await WaitForServiceAsync(GuardPaths.ServiceName, ServiceControllerStatus.Running,
                TimeSpan.FromSeconds(30), ct).ConfigureAwait(false))
            return (false, "The guard service did not reach the Running state.");
        return (true, "Guard service is running.");
    }

    private static async Task<bool> WaitForServiceAsync(string serviceName, ServiceControllerStatus wanted,
        TimeSpan timeout, CancellationToken ct)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            ct.ThrowIfCancellationRequested();
            if (!ServiceExists(serviceName, out bool running)) return false;
            if (wanted == ServiceControllerStatus.Running && running) return true;
            if (wanted == ServiceControllerStatus.Stopped && !running) return true;
            await Task.Delay(300, ct).ConfigureAwait(false);
        }
        return false;
    }

    private static bool ServiceExists(string serviceName, out bool running)
    {
        running = false;
        try
        {
            using var sc = new ServiceController(serviceName);
            sc.Refresh();
            running = sc.Status == ServiceControllerStatus.Running;
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static string? GetServiceImagePath(string serviceName)
    {
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\" + serviceName);
            return key?.GetValue("ImagePath") as string;
        }
        catch
        {
            return null;
        }
    }

    // ---------------------------------------------------------------------
    // VPN config import / test
    // ---------------------------------------------------------------------

    public static async Task<ActionOutcome> ImportVpnConfigAsync(string sourcePath,
        IProgress<SetupProgress>? progress = null, CancellationToken ct = default)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(sourcePath) || !File.Exists(sourcePath))
                return ActionOutcome.Fail("The WireGuard config file was not found: " + sourcePath);
            if (new FileInfo(sourcePath).Length > 64 * 1024)
                return ActionOutcome.Fail("The WireGuard config file is too large (more than 64 KB).");

            var active = await GuardClient.StatusAsync(ct).ConfigureAwait(false);
            if (active.Ok && active.Status != null && active.Status.Phase != "Idle")
                return ActionOutcome.Fail("A protected session is running. Stop it before importing a new VPN config.");

            string text = await File.ReadAllTextAsync(sourcePath, ct).ConfigureAwait(false);
            var normalized = VpnConfigHelper.Normalize(text);
            if (!normalized.Ok) return ActionOutcome.Fail(normalized.Message);

            progress?.Report(new SetupProgress("Saving the WireGuard config securely...", 20));
            EnsureDataDirectoriesAndAcls();
            WriteSecureVpnConfig(normalized.Normalized);

            AppSettings settings = TryLoadSettings(out _) ?? new AppSettings();
            settings.Normalize();
            if (string.IsNullOrWhiteSpace(settings.VpnProvider) ||
                settings.VpnProvider.Contains("WARP", StringComparison.OrdinalIgnoreCase))
                settings.VpnProvider = DefaultVpnProvider;
            settings.RequireWarpTrace = false;
            settings.Save();

            progress?.Report(new SetupProgress("Installing the WireGuard tunnel service...", 60));
            var tunnel = await EnsureTunnelServiceAsync(ct).ConfigureAwait(false);
            if (!tunnel.Ok) return ActionOutcome.Fail(tunnel.Message);

            AppLogger.Info("Setup: WireGuard config imported (endpoint " + normalized.PrimaryEndpoint + ").");
            progress?.Report(new SetupProgress("VPN config imported.", 100));
            return ActionOutcome.Success("VPN config imported and normalized (split AllowedIPs, DNS and keepalive ensured).");
        }
        catch (OperationCanceledException)
        {
            return ActionOutcome.Fail("VPN config import was cancelled.");
        }
        catch (Exception ex)
        {
            AppLogger.Error("Setup: VPN config import failed: " + ex);
            return ActionOutcome.Fail("Could not import the WireGuard config: " + ex.Message);
        }
    }

    private static void WriteSecureVpnConfig(string content)
    {
        SecureFileSystem.EnsureSecureDirectory(AppPaths.ConfigDir, recursive: false);
        SecureFileSystem.WriteAllTextAtomic(AppPaths.WireGuardConfigFile, content, new UTF8Encoding(false));
    }

    /// <summary>
    /// Starts a short protected session as this process, verifies the tunnel/handshake/egress
    /// policy, then stops it. If the peer comments contain alternative IP:port endpoints, each
    /// is tried in order until one connects. Keeps the working endpoint in the config.
    /// </summary>
    public static async Task<ActionOutcome> TestVpnAsync(IProgress<SetupProgress>? progress = null,
        CancellationToken ct = default)
    {
        AppSettings settings;
        try { settings = AppSettings.Load(); }
        catch (Exception ex) { return ActionOutcome.Fail("Setup is not complete: " + ex.Message); }

        if (!File.Exists(AppPaths.WireGuardConfigFile))
            return ActionOutcome.Fail("No WireGuard config has been imported yet.");

        string original;
        try { original = await File.ReadAllTextAsync(AppPaths.WireGuardConfigFile, ct).ConfigureAwait(false); }
        catch (Exception ex) { return ActionOutcome.Fail("Could not read the WireGuard config: " + ex.Message); }

        var normalized = VpnConfigHelper.Normalize(original);
        if (!normalized.Ok) return ActionOutcome.Fail(normalized.Message);
        var candidates = normalized.Endpoints
            .Distinct(StringComparer.OrdinalIgnoreCase).Take(4).ToList();
        if (candidates.Count == 0)
            return ActionOutcome.Fail("The WireGuard config has no usable Endpoint.");

        if (!await WaitGuardReadyAsync(ct).ConfigureAwait(false))
            return ActionOutcome.Fail("The guard service is not available. Repair the installation in Setup and try again.");

        int pid = Environment.ProcessId;
        DateTime startUtc = OwnerProcess.GetCurrentStartUtc();
        OwnerHeartbeat.Write(pid, startUtc);
        using var heartbeatCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var heartbeatTask = Task.Run(async () =>
        {
            while (!heartbeatCts.IsCancellationRequested)
            {
                OwnerHeartbeat.Write(pid, startUtc);
                try { await Task.Delay(1200, heartbeatCts.Token).ConfigureAwait(false); }
                catch (OperationCanceledException) { break; }
            }
        });

        bool succeeded = false;
        string lastError = "No endpoint was tested.";
        try
        {
            for (int i = 0; i < candidates.Count; i++)
            {
                ct.ThrowIfCancellationRequested();
                string endpoint = candidates[i];
                progress?.Report(new SetupProgress(
                    $"Testing VPN endpoint {i + 1}/{candidates.Count}: {endpoint}", null));
                WriteSecureVpnConfig(VpnConfigHelper.WithEndpointKeepingAlternatives(
                    normalized.Normalized, endpoint, candidates));

                // A failed activation cleans up every heartbeat file; refresh ours right
                // before the next attempt so the guard accepts the new owner.
                OwnerHeartbeat.Write(pid, startUtc);
                GuardResponse response;
                try
                {
                    response = await GuardClient.ActivateAsync(pid, startUtc, ct).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    response = new GuardResponse { Ok = false, Message = ex.Message };
                }

                if (response.Ok)
                {
                    succeeded = true;
                    AppLogger.Info("Setup: VPN test succeeded via " + endpoint + ": " + response.Message);
                    string location = string.IsNullOrWhiteSpace(response.Vpn?.Location) ? "" : " (exit " + response.Vpn!.Location + ")";
                    progress?.Report(new SetupProgress("VPN connection verified" + location + ".", 100));
                    return ActionOutcome.Success("VPN verified" + location + ". " + response.Message, response.Vpn);
                }

                lastError = response.Message;
                AppLogger.Warn("Setup: VPN test via " + endpoint + " failed: " + response.Message);
                try { await GuardClient.DeactivateAsync("setup-vpn-test", ct).ConfigureAwait(false); } catch { }
            }

            return ActionOutcome.Fail("VPN test failed: " + lastError +
                                      " Check that the config is fresh, the server is reachable, and your network allows UDP. " +
                                      "You can try a different server/config from your VPN provider.");
        }
        catch (OperationCanceledException)
        {
            return ActionOutcome.Fail("VPN test was cancelled.");
        }
        finally
        {
            heartbeatCts.Cancel();
            try { await heartbeatTask.ConfigureAwait(false); } catch { }
            try { await GuardClient.DeactivateAsync("setup-vpn-test", CancellationToken.None).ConfigureAwait(false); } catch { }
            OwnerHeartbeat.Delete(pid);
            if (!succeeded)
            {
                try { WriteSecureVpnConfig(original); } catch { }
            }
        }
    }

    // ---------------------------------------------------------------------
    // Roblox install
    // ---------------------------------------------------------------------

    public static async Task<ActionOutcome> InstallRobloxAsync(string? localInstallerPath = null,
        IProgress<SetupProgress>? progress = null, CancellationToken ct = default, bool force = false)
    {
        AppSettings settings;
        try
        {
            settings = AppSettings.Load();
            if (!EnvironmentAccount.Exists(settings.EnvironmentUser))
                return ActionOutcome.Fail("The environment account is missing. Run automatic setup first.");
            SecretStore.ReadEnvironmentPassword();
        }
        catch (Exception ex)
        {
            return ActionOutcome.Fail("Run automatic setup first: " + ex.Message);
        }

        string? existing = RobloxLocator.Find(settings, persist: false);
        if (existing != null && !force)
        {
            if (!string.Equals(settings.RobloxExe, existing, StringComparison.OrdinalIgnoreCase))
            {
                settings.RobloxExe = existing;
                settings.Save();
            }
            return ActionOutcome.Success("Official Roblox is already installed for the environment account.");
        }

        string installer = string.Empty;
        if (!string.IsNullOrWhiteSpace(localInstallerPath))
        {
            if (!File.Exists(localInstallerPath))
                return ActionOutcome.Fail("The selected Roblox installer file was not found.");
            installer = localInstallerPath;
        }
        else
        {
            // Reuse a recently downloaded official Roblox installer when it is still valid.
            // This avoids downloading the bootstrapper again for every repair/reinstall; an
            // older or unsigned cached file is ignored and a fresh one is downloaded.
            string cached = Path.Combine(AppPaths.InstallRoot, "cache", "RobloxPlayerInstaller.exe");
            bool reused = false;
            try
            {
                if (File.Exists(cached) &&
                    File.GetLastWriteTimeUtc(cached) > DateTime.UtcNow.AddDays(-30) &&
                    LooksLikeInstaller(cached) &&
                    AuthenticodeVerifier.IsValidlySignedBy(cached, "Roblox Corporation"))
                {
                    installer = cached;
                    reused = true;
                    AppLogger.Info("Setup: reusing the cached official Roblox installer.");
                    progress?.Report(new SetupProgress("Using the cached official Roblox installer...", null));
                }
            }
            catch { }
            if (!reused)
            {
                try
                {
                    installer = await DownloadRobloxInstallerAsync(progress, ct).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    return ActionOutcome.Fail("Roblox download was cancelled.");
                }
                catch (Exception ex)
                {
                    return ActionOutcome.Fail(
                        "Could not download the Roblox installer: " + ex.Message +
                        ". Download RobloxPlayerInstaller.exe from https://www.roblox.com/download/client and use 'Install from file'.");
                }
            }
        }

        if (!LooksLikeInstaller(installer))
            return ActionOutcome.Fail("The selected file does not look like the official Roblox installer.");

        // Defense in depth: only run a Roblox installer whose Authenticode signature chains to
        // a trusted root and whose signer is Roblox Corporation. This applies to both the
        // downloaded installer and a file the user picked manually.
        if (!AuthenticodeVerifier.IsValidlySignedBy(installer, "Roblox Corporation"))
            return ActionOutcome.Fail(
                "The Roblox installer is not validly signed by Roblox Corporation. " +
                "Download the official installer from https://www.roblox.com/download/client and try again.");

        var active = await GuardClient.StatusAsync(ct).ConfigureAwait(false);
        if (active.Ok && active.Status != null && active.Status.Phase != "Idle")
            return ActionOutcome.Fail("A protected session is running. Stop it before installing Roblox.");

        progress?.Report(new SetupProgress("Stopping the guard while Roblox installs...", null));
        await StopGuardAsync(ct).ConfigureAwait(false);
        try
        {
            var enable = await EnvironmentAccount.SetEnabledAsync(settings, true, ct).ConfigureAwait(false);
            if (!enable.Ok) return ActionOutcome.Fail(enable.Message);
            string password = SecretStore.ReadEnvironmentPassword();

            progress?.Report(new SetupProgress(
                "Installing Roblox inside the environment account. If a Roblox installer window opens, click Install and wait...",
                null));
            var launch = EnvProcessLauncher.Launch(settings, password, installer, "", hidden: false, wait: false);
            AppLogger.Info("Setup: Roblox installer started as " + settings.EnvironmentUser + " (pid " + launch.ProcessId + ").");

            // RobloxPlayerBeta.exe can appear while the installer is still deploying/finalizing
            // the client. Restarting the guard as soon as the exe exists used to kill the
            // still-running installer via the guard's startup recovery (a user log showed
            // "Stopped 1 environment process(es)" one second after the exe appeared), which can
            // leave Roblox broken. Wait for the installer to finish (process exited and no
            // installer/launcher process left), then confirm the client is still there.
            var deadline = DateTime.UtcNow + TimeSpan.FromMinutes(10);
            var startedUtc = DateTime.UtcNow;
            DateTime? exeSeenAt = null;
            bool installerDoneLogged = false;
            string? lastProgress = null;
            while (DateTime.UtcNow < deadline)
            {
                ct.ThrowIfCancellationRequested();
                // No protected session is active during the setup install. If the installer
                // launches the Roblox client when it finishes, close it instead of letting it
                // run unfiltered; the user starts Roblox later through the protected launcher.
                EnvironmentProcessManager.StopRobloxPlayerProcesses(settings);

                string? exe = RobloxLocator.Find(settings, persist: false);
                if (exe != null && exeSeenAt == null)
                {
                    exeSeenAt = DateTime.UtcNow;
                    AppLogger.Info("Setup: Roblox files appeared at " + exe + "; waiting for the installer to finish...");
                    progress?.Report(new SetupProgress("Finishing the Roblox installation...", null));
                }

                bool installerRunning = EnvironmentProcessManager.IsProcessAlive(launch.ProcessId) ||
                                        EnvironmentProcessManager.AnyInstallerRunning(settings);

                if (!installerRunning && exeSeenAt != null)
                {
                    if (!installerDoneLogged)
                    {
                        installerDoneLogged = true;
                        AppLogger.Info("Setup: Roblox installer finished; confirming the installed client...");
                    }
                    await Task.Delay(1500, ct).ConfigureAwait(false);
                    string? finalExe = RobloxLocator.Find(settings, persist: false);
                    if (finalExe != null)
                    {
                        settings.RobloxExe = finalExe;
                        settings.Save();
                        AppLogger.Info("Setup: Roblox installed at " + finalExe + ".");
                        progress?.Report(new SetupProgress("Roblox installed.", 100));
                        return ActionOutcome.Success("Official Roblox is installed for the environment account.");
                    }
                    exeSeenAt = null; // the client disappeared while finalizing; keep waiting
                }
                else if (!installerRunning && exeSeenAt == null &&
                         DateTime.UtcNow - startedUtc > TimeSpan.FromSeconds(20))
                {
                    AppLogger.Warn("Setup: Roblox installer exited without creating the client.");
                    return ActionOutcome.Fail(
                        "The Roblox installer closed before Roblox was installed. Run the install step again.");
                }

                if (DateTime.UtcNow - startedUtc > TimeSpan.FromSeconds(20))
                {
                    string message = installerRunning
                        ? "Waiting for the Roblox installer to finish..."
                        : "Waiting for Roblox files...";
                    if (message != lastProgress)
                    {
                        lastProgress = message;
                        progress?.Report(new SetupProgress(message, null));
                    }
                }
                await Task.Delay(1500, ct).ConfigureAwait(false);
            }

            return ActionOutcome.Fail(
                "Roblox was not installed within 10 minutes. Open Setup again, press 'Install Roblox' or 'Install from file' and finish the installer.");
        }
        catch (OperationCanceledException)
        {
            return ActionOutcome.Fail("Roblox installation was cancelled.");
        }
        catch (Exception ex)
        {
            AppLogger.Error("Setup: Roblox installation failed: " + ex);
            return ActionOutcome.Fail("Roblox installation failed: " + ex.Message);
        }
        finally
        {
            try { await EnvironmentAccount.SetEnabledAsync(settings, false, CancellationToken.None).ConfigureAwait(false); } catch { }
            try { await StartGuardAsync(CancellationToken.None).ConfigureAwait(false); } catch { }
        }
    }

    public static async Task<string> DownloadRobloxInstallerAsync(IProgress<SetupProgress>? progress = null,
        CancellationToken ct = default)
    {
        string cacheDir = Path.Combine(AppPaths.InstallRoot, "cache");
        Directory.CreateDirectory(cacheDir);
        string target = Path.Combine(cacheDir, "RobloxPlayerInstaller.exe");
        string temp = target + "." + Guid.NewGuid().ToString("N") + ".download";
        try
        {
            using var handler = new SocketsHttpHandler
            {
                AllowAutoRedirect = true,
                AutomaticDecompression = DecompressionMethods.All,
                ConnectTimeout = TimeSpan.FromSeconds(20)
            };
            using var http = new HttpClient(handler) { Timeout = TimeSpan.FromMinutes(10) };
            using var request = new HttpRequestMessage(HttpMethod.Get, "https://www.roblox.com/download/client");
            request.Headers.UserAgent.ParseAdd("ROshield-Setup/1.0");
            using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
            response.EnsureSuccessStatusCode();
            long total = response.Content.Headers.ContentLength ?? -1;
            await using (var stream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false))
            await using (var file = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None, 81920, true))
            {
                var buffer = new byte[81920];
                long received = 0;
                DateTime lastReport = DateTime.MinValue;
                int read;
                while ((read = await stream.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
                {
                    await file.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
                    received += read;
                    if (DateTime.UtcNow - lastReport > TimeSpan.FromMilliseconds(300))
                    {
                        lastReport = DateTime.UtcNow;
                        progress?.Report(new SetupProgress(
                            "Downloading the Roblox installer... " + (received / 1048576.0).ToString("0.0") + " MB" +
                            (total > 0 ? " / " + (total / 1048576.0).ToString("0.0") + " MB" : ""), null));
                    }
                }
                await file.FlushAsync(ct).ConfigureAwait(false);
                if (received < 500_000)
                    throw new InvalidDataException("The downloaded Roblox installer is too small.");
            }
            if (!AuthenticodeVerifier.IsValidlySignedBy(temp, "Roblox Corporation"))
                throw new InvalidDataException(
                    "The downloaded Roblox installer is not validly signed by Roblox Corporation.");
            File.Move(temp, target, true);
            return target;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            if (LooksLikeInstaller(target))
            {
                progress?.Report(new SetupProgress("Download failed; using the cached Roblox installer.", null));
                return target;
            }
            throw new InvalidOperationException("Could not download the Roblox installer: " + ex.Message, ex);
        }
        finally
        {
            try { if (File.Exists(temp)) File.Delete(temp); } catch { }
        }
    }

    public static bool LooksLikeInstaller(string path)
    {
        try
        {
            if (!File.Exists(path) || new FileInfo(path).Length < 500_000) return false;
            using var stream = File.OpenRead(path);
            return stream.ReadByte() == 'M' && stream.ReadByte() == 'Z';
        }
        catch
        {
            return false;
        }
    }

    // ---------------------------------------------------------------------
    // Guided default-browser setup (the one UCPD-protected interactive step)
    // ---------------------------------------------------------------------

    private const string OfflineHiveKey = "RobloxVPNSetupHive";
    private const string IsolatedBrowserDisplayName = "Roblox Isolated Browser";

    /// <summary>
    /// Registers the internal browser ProgId in the environment account's persistent
    /// NTUSER.DAT by loading the hive offline. This is required because HKCU writes made by
    /// a process launched through CreateProcessWithLogonW live in that temporary logon
    /// session's hive view and are not reliably present in the profile hive after the logon
    /// ends. Returns false when the hive is in use (e.g., RobloxEnv is signed in), in which
    /// case the caller can fall back to registering live as that account.
    /// </summary>
    private static (bool Ok, string Message) RegisterBrowserOffline(AppSettings settings)
    {
        string hivePath = Path.Combine(settings.EnvironmentProfile, "NTUSER.DAT");
        if (!File.Exists(hivePath))
            return (false, "Environment profile hive not found: " + hivePath);

        string baseKey = "HKU\\" + OfflineHiveKey;
        string regExe = Path.Combine(Environment.SystemDirectory, "reg.exe");
        var load = RunProcess(regExe, new[] { "load", baseKey, hivePath });
        if (load.ExitCode != 0)
            return (false, "Could not load the environment registry hive (it may be in use): " + load.Output);

        try
        {
            using var root = Registry.Users.OpenSubKey(OfflineHiveKey, writable: true);
            if (root == null)
                return (false, "Could not open the loaded environment registry hive.");
            WriteBrowserRegistration(root, settings);
            return (true, "Internal browser registered in the persistent RobloxEnv profile.");
        }
        catch (Exception ex)
        {
            return (false, "Could not register the internal browser in the environment hive: " + ex.Message);
        }
        finally
        {
            var unload = RunProcess(regExe, new[] { "unload", baseKey });
            if (unload.ExitCode != 0)
                AppLogger.Warn("Setup: could not unload the environment registry hive: " + unload.Output);
        }
    }

    /// <summary>
    /// Removes Roblox's own logon auto-start entry (RobloxPlayerBeta.exe --launch-to-tray)
    /// from the environment account's persistent hive. Roblox adds it on every run; a tray
    /// client started at logon would run outside an active guard session (for example during
    /// the guided default-browser step, where the guard is stopped). The hive is edited
    /// offline; returns false when it is in use (the account is signed in).
    /// </summary>
    public static (bool Ok, string Message) RemoveRobloxAutoStart(AppSettings settings)
    {
        string hivePath = Path.Combine(settings.EnvironmentProfile, "NTUSER.DAT");
        if (!File.Exists(hivePath))
            return (true, "Environment profile hive not found; no Roblox auto-start to remove.");

        const string baseKey = "HKU\\RobloxVpnAutoStartHive";
        string regExe = Path.Combine(Environment.SystemDirectory, "reg.exe");
        var load = RunProcess(regExe, new[] { "load", baseKey, hivePath });
        if (load.ExitCode != 0)
            return (false, "Could not load the environment registry hive (it may be in use): " + load.Output);

        bool removed = false;
        try
        {
            using (var run = Registry.Users.OpenSubKey(
                       "RobloxVpnAutoStartHive\\Software\\Microsoft\\Windows\\CurrentVersion\\Run", writable: true))
            {
                if (run != null && run.GetValue("RobloxPlayerBeta") != null)
                {
                    run.DeleteValue("RobloxPlayerBeta", throwOnMissingValue: false);
                    removed = true;
                }
            }

            using (var approved = Registry.Users.OpenSubKey(
                       "RobloxVpnAutoStartHive\\Software\\Microsoft\\Windows\\CurrentVersion\\Explorer\\StartupApproved\\Run",
                       writable: true))
            {
                if (approved != null && approved.GetValue("RobloxPlayerBeta") != null)
                {
                    approved.DeleteValue("RobloxPlayerBeta", throwOnMissingValue: false);
                    removed = true;
                }
            }

            return (true, removed
                ? "Removed Roblox auto-start from the environment account."
                : "Roblox auto-start was not present.");
        }
        catch (Exception ex)
        {
            return (false, "Could not remove Roblox auto-start: " + ex.Message);
        }
        finally
        {
            var unload = RunProcess(regExe, new[] { "unload", baseKey });
            if (unload.ExitCode != 0)
                AppLogger.Warn("Setup: could not unload the environment registry hive after auto-start cleanup: " + unload.Output);
        }
    }

    private static void WriteBrowserRegistration(RegistryKey root, AppSettings settings)
    {
        string progId = settings.BrowserProgId;
        string exe = settings.BrowserExe;
        string command = "\"" + exe + "\" \"%1\"";

        using (var key = root.CreateSubKey(@"Software\Classes\" + progId))
        {
            key.SetValue("", IsolatedBrowserDisplayName, RegistryValueKind.String);
            key.SetValue("URL Protocol", "", RegistryValueKind.String);
        }
        using (var key = root.CreateSubKey(@"Software\Classes\" + progId + @"\DefaultIcon"))
            key.SetValue("", exe + ",0", RegistryValueKind.String);
        using (var key = root.CreateSubKey(@"Software\Classes\" + progId + @"\shell\open\command"))
            key.SetValue("", command, RegistryValueKind.String);

        string client = @"Software\Clients\StartMenuInternet\" + progId;
        using (var key = root.CreateSubKey(client))
            key.SetValue("", IsolatedBrowserDisplayName, RegistryValueKind.String);
        using (var key = root.CreateSubKey(client + @"\Capabilities"))
        {
            key.SetValue("ApplicationName", IsolatedBrowserDisplayName, RegistryValueKind.String);
            key.SetValue("ApplicationDescription", "Internal browser for the isolated Roblox environment", RegistryValueKind.String);
            key.SetValue("ApplicationIcon", exe + ",0", RegistryValueKind.String);
        }
        using (var key = root.CreateSubKey(client + @"\Capabilities\URLAssociations"))
        {
            key.SetValue("http", progId, RegistryValueKind.String);
            key.SetValue("https", progId, RegistryValueKind.String);
        }
        using (var key = root.CreateSubKey(client + @"\Capabilities\FileAssociations"))
        {
            key.SetValue(".htm", progId, RegistryValueKind.String);
            key.SetValue(".html", progId, RegistryValueKind.String);
        }
        using (var key = root.CreateSubKey(client + @"\shell\open\command"))
            key.SetValue("", command, RegistryValueKind.String);

        using (var key = root.CreateSubKey(@"Software\RegisteredApplications"))
            key.SetValue(IsolatedBrowserDisplayName, client + @"\Capabilities", RegistryValueKind.String);

        foreach (var proto in new[] { "http", "https" })
        {
            using var key = root.CreateSubKey(@"Software\Classes\" + proto + @"\OpenWithProgids");
            key.SetValue(progId, new byte[0], RegistryValueKind.None);
        }

        using (var key = root.CreateSubKey(@"Software\Microsoft\Windows\CurrentVersion\ApplicationAssociationToasts"))
        {
            key.SetValue(progId + "_http", 0, RegistryValueKind.DWord);
            key.SetValue(progId + "_https", 0, RegistryValueKind.DWord);
        }
    }

    public sealed record AssociationSessionResult(bool Ok, string Message, string? TemporaryPassword);

    public static async Task<AssociationSessionResult> BeginBrowserAssociationAsync(
        IProgress<SetupProgress>? progress = null, CancellationToken ct = default)
    {
        AppSettings settings;
        try
        {
            settings = AppSettings.Load();
            SecretStore.ReadEnvironmentPassword();
            if (!EnvironmentAccount.Exists(settings.EnvironmentUser))
                return new AssociationSessionResult(false, "The environment account is missing. Run automatic setup first.", null);
        }
        catch (Exception ex)
        {
            return new AssociationSessionResult(false, "Run automatic setup first: " + ex.Message, null);
        }

        var active = await GuardClient.StatusAsync(ct).ConfigureAwait(false);
        if (active.Ok && active.Status != null && active.Status.Phase != "Idle")
            return new AssociationSessionResult(false,
                "A protected session is running. Stop Roblox/browser first, then run this step.", null);

        progress?.Report(new SetupProgress("Stopping the guard temporarily...", null));
        await StopGuardAsync(ct).ConfigureAwait(false);
        bool ok = false;
        try
        {
            var enable = await EnvironmentAccount.SetEnabledAsync(settings, true, ct).ConfigureAwait(false);
            if (!enable.Ok) throw new InvalidOperationException(enable.Message);

            string temp = PasswordGenerator.Readable();
            var set = EnvironmentAccount.SetPassword(settings.EnvironmentUser, temp);
            if (!set.Ok) throw new InvalidOperationException(set.Message);
            // Keep the DPAPI secret in sync in case this process is closed unexpectedly.
            SecretStore.WriteEnvironmentPassword(temp);

            // Prefer the persistent offline hive write. If the hive is in use (the account is
            // currently signed in), fall back to registering live as the environment user.
            var registered = RegisterBrowserOffline(settings);
            if (!registered.Ok)
            {
                AppLogger.Warn("Setup: " + registered.Message + " Falling back to live registration as the environment user.");
                string script = Path.Combine(AppPaths.InstallRoot, "scripts", "Register-EnvironmentBrowser.ps1");
                if (!File.Exists(script))
                    throw new InvalidOperationException("The browser registration script is missing: " + script);
                string ps = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System),
                    @"WindowsPowerShell\v1.0\powershell.exe");
                if (!File.Exists(ps)) ps = "powershell.exe";
                string args = "-NoLogo -NoProfile -NonInteractive -ExecutionPolicy Bypass -File \"" + script +
                              "\" -EnvironmentUser \"" + settings.EnvironmentUser + "\"";
                var launch = EnvProcessLauncher.Launch(settings, temp, ps, args, hidden: true, wait: true, timeoutMs: 60000);
                if (!launch.Exited || launch.ExitCode != 0)
                    throw new InvalidOperationException(
                        "Could not register the internal browser for the environment account (exit " + launch.ExitCode +
                        "). " + registered.Message);
            }

            // Roblox adds itself to the account's logon auto-start (RobloxPlayerBeta.exe
            // --launch-to-tray). During this interactive step the guard is stopped, so a
            // tray auto-start would run outside the protected session. Remove it before
            // the user signs in to the environment account.
            var autoStart = RemoveRobloxAutoStart(settings);
            if (!autoStart.Ok)
                AppLogger.Warn("Setup: " + autoStart.Message);

            ok = true;
            return new AssociationSessionResult(true,
                "The environment account is enabled temporarily. Switch user, set the default browser, then come back.", temp);
        }
        catch (Exception ex)
        {
            AppLogger.Error("Setup: browser association setup could not start: " + ex.Message);
            return new AssociationSessionResult(false, ex.Message, null);
        }
        finally
        {
            if (!ok)
            {
                try { await CompleteBrowserAssociationAsync(progress, CancellationToken.None).ConfigureAwait(false); } catch { }
            }
        }
    }

    public static async Task<ActionOutcome> CompleteBrowserAssociationAsync(
        IProgress<SetupProgress>? progress = null, CancellationToken ct = default)
    {
        string detail = "";
        try
        {
            var settings = AppSettings.Load();
            string password = PasswordGenerator.Strong();
            var set = EnvironmentAccount.SetPassword(settings.EnvironmentUser, password);
            if (!set.Ok) detail += " " + set.Message;
            SecretStore.WriteEnvironmentPassword(password);
            var disable = await EnvironmentAccount.SetEnabledAsync(settings, false, ct).ConfigureAwait(false);
            if (!disable.Ok) detail += " " + disable.Message;
        }
        catch (Exception ex)
        {
            detail += " " + ex.Message;
        }
        finally
        {
            try { await StartGuardAsync(ct).ConfigureAwait(false); } catch { }
        }
        progress?.Report(new SetupProgress("Environment account password rotated and the guard restored.", null));
        if (string.IsNullOrWhiteSpace(detail))
            return ActionOutcome.Success("Environment account re-locked with a new random password and the guard is running.");
        return ActionOutcome.Fail("Setup restored with warnings:" + detail);
    }

    /// <summary>
    /// Starts a short protected session and asks the orchestrator to verify that the
    /// environment account's HTTP/HTTPS default points at the internal browser. This persists
    /// AssociationsConfigured so the setup checklist reflects the result.
    /// </summary>
    public static async Task<ActionOutcome> VerifyAssociationAsync(IProgress<SetupProgress>? progress = null,
        CancellationToken ct = default)
    {
        AppSettings settings;
        try
        {
            settings = AppSettings.Load();
            SecretStore.ReadEnvironmentPassword();
        }
        catch (Exception ex)
        {
            return ActionOutcome.Fail("Setup is not complete: " + ex.Message);
        }
        if (!File.Exists(AppPaths.WireGuardConfigFile))
            return ActionOutcome.Fail("Import and test a WireGuard config first; the association check needs a protected session.");

        if (!await WaitGuardReadyAsync(ct).ConfigureAwait(false))
            return ActionOutcome.Fail("The guard service is not available. Repair the installation in Setup and try again.");

        int pid = Environment.ProcessId;
        DateTime startUtc = OwnerProcess.GetCurrentStartUtc();
        OwnerHeartbeat.Write(pid, startUtc);
        using var heartbeatCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var heartbeatTask = Task.Run(async () =>
        {
            while (!heartbeatCts.IsCancellationRequested)
            {
                OwnerHeartbeat.Write(pid, startUtc);
                try { await Task.Delay(1200, heartbeatCts.Token).ConfigureAwait(false); }
                catch (OperationCanceledException) { break; }
            }
        });
        try
        {
            progress?.Report(new SetupProgress("Starting a short protected session to verify the default browser...", null));
            var response = await GuardClient.ActivateAsync(pid, startUtc, ct).ConfigureAwait(false);
            if (!response.Ok)
                return ActionOutcome.Fail("Could not start the verification session: " + response.Message);
            string password = SecretStore.ReadEnvironmentPassword();
            var orchestrator = new ProtectionOrchestrator(settings, password);
            var check = await orchestrator.CheckAssociationsAsync(ct).ConfigureAwait(false);
            progress?.Report(new SetupProgress(check.Message, 100));
            return check.Configured
                ? ActionOutcome.Success("Browser association verified: " + check.Message)
                : ActionOutcome.Fail(check.Message);
        }
        catch (OperationCanceledException)
        {
            return ActionOutcome.Fail("Browser association verification was cancelled.");
        }
        catch (Exception ex)
        {
            return ActionOutcome.Fail("Browser association verification failed: " + ex.Message);
        }
        finally
        {
            heartbeatCts.Cancel();
            try { await heartbeatTask.ConfigureAwait(false); } catch { }
            try { await GuardClient.DeactivateAsync("setup-assoc-check", CancellationToken.None).ConfigureAwait(false); } catch { }
            OwnerHeartbeat.Delete(pid);
        }
    }

    // ---------------------------------------------------------------------
    // Helpers
    // ---------------------------------------------------------------------

    /// <summary>
    /// Starts the guard if needed and waits until it answers a status request. The guard
    /// only processes requests after its startup recovery (which clears heartbeat files)
    /// has finished, so this avoids racing owner heartbeats during a fresh start.
    /// </summary>
    private static async Task<bool> WaitGuardReadyAsync(CancellationToken ct)
    {
        try
        {
            await GuardClient.EnsureServiceRunningAsync(ct).ConfigureAwait(false);
        }
        catch
        {
            // Status polling below reports whether the guard is available.
        }
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(30);
        while (DateTime.UtcNow < deadline)
        {
            ct.ThrowIfCancellationRequested();
            var status = await GuardClient.StatusAsync(ct).ConfigureAwait(false);
            if (status.Ok) return true;
            await Task.Delay(400, ct).ConfigureAwait(false);
        }
        return false;
    }

    private static AppSettings? TryLoadSettings(out string? error)
    {
        error = null;
        try
        {
            return File.Exists(AppPaths.SettingsFile) ? AppSettings.Load() : null;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return null;
        }
    }

    private static bool TryReadSecret(out string? password)
    {
        try
        {
            password = SecretStore.ReadEnvironmentPassword();
            return !string.IsNullOrEmpty(password);
        }
        catch
        {
            password = null;
            return false;
        }
    }

    private static (int ExitCode, string Output) RunProcess(string exe, IEnumerable<string> args, int timeoutMs = 60000)
    {
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = exe,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };
            foreach (var arg in args) psi.ArgumentList.Add(arg);
            using var process = Process.Start(psi) ?? throw new InvalidOperationException("Could not start " + exe);
            var stdoutTask = process.StandardOutput.ReadToEndAsync();
            var stderrTask = process.StandardError.ReadToEndAsync();
            if (!process.WaitForExit(timeoutMs))
            {
                try { process.Kill(entireProcessTree: true); } catch { }
                return (124, "Timed out: " + exe);
            }
            return (process.ExitCode, ((stdoutTask.GetAwaiter().GetResult() + stderrTask.GetAwaiter().GetResult()).Trim()));
        }
        catch (Exception ex)
        {
            return (1, ex.Message);
        }
    }

    private static async Task<(int ExitCode, string Output)> RunProcessAsync(string exe, IEnumerable<string> args,
        int timeoutMs, CancellationToken ct)
    {
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = exe,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };
            foreach (var arg in args) psi.ArgumentList.Add(arg);
            using var process = Process.Start(psi) ?? throw new InvalidOperationException("Could not start " + exe);
            var stdoutTask = process.StandardOutput.ReadToEndAsync(ct);
            var stderrTask = process.StandardError.ReadToEndAsync(ct);
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeoutCts.CancelAfter(timeoutMs);
            try
            {
                await process.WaitForExitAsync(timeoutCts.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                try { process.Kill(entireProcessTree: true); } catch { }
                if (ct.IsCancellationRequested) throw;
                return (124, "Timed out: " + exe);
            }
            string stdout = "";
            string stderr = "";
            try { stdout = await stdoutTask.ConfigureAwait(false); } catch { }
            try { stderr = await stderrTask.ConfigureAwait(false); } catch { }
            return (process.ExitCode, (stdout + stderr).Trim());
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            return (1, ex.Message);
        }
    }
}

/// <summary>Finds the official Roblox client inside the environment account's profile.</summary>
public static class RobloxLocator
{
    public static string? Find(AppSettings? settings, bool persist = true)
    {
        if (settings == null) return null;
        try
        {
            // Check the configured profile, the conventional C:\Users\<EnvironmentUser> path and
            // the profile path Windows actually records for the environment SID. A stale
            // settings.EnvironmentProfile used to make an existing Roblox installation look
            // missing and pushed users into a pointless reinstall.
            var roots = new List<string>();
            void AddRoot(string? root)
            {
                if (string.IsNullOrWhiteSpace(root)) return;
                string full;
                try { full = Path.GetFullPath(root); } catch { return; }
                if (!roots.Contains(full, StringComparer.OrdinalIgnoreCase)) roots.Add(full);
            }
            AddRoot(settings.EnvironmentProfile);
            AddRoot(Path.Combine(@"C:\Users", settings.EnvironmentUser));
            AddRoot(GetWindowsProfilePath(settings.EnvironmentSid));

            var candidates = new List<string>();
            foreach (string root in roots)
            {
                string versions = Path.Combine(root, "AppData", "Local", "Roblox", "Versions");
                if (!Directory.Exists(versions)) continue;
                try
                {
                    foreach (string dir in Directory.GetDirectories(versions, "version-*"))
                    {
                        string exe = Path.Combine(dir, "RobloxPlayerBeta.exe");
                        if (File.Exists(exe)) candidates.Add(exe);
                    }
                }
                catch (Exception ex) { AppLogger.Warn("Roblox discovery in " + versions + " failed: " + ex.Message); }
            }
            var ordered = candidates
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderByDescending(path =>
                {
                    try { return File.GetLastWriteTimeUtc(path); }
                    catch { return DateTime.MinValue; }
                })
                .ToList();
            if (ordered.Count > 0)
            {
                if (persist && !string.Equals(settings.RobloxExe, ordered[0], StringComparison.OrdinalIgnoreCase))
                {
                    settings.RobloxExe = ordered[0];
                    settings.Save();
                }
                return ordered[0];
            }
        }
        catch (Exception ex)
        {
            AppLogger.Warn("Roblox discovery failed: " + ex.Message);
        }

        if (!string.IsNullOrWhiteSpace(settings.RobloxExe) && File.Exists(settings.RobloxExe))
            return settings.RobloxExe;
        return null;
    }

    private static string? GetWindowsProfilePath(string? sid)
    {
        if (string.IsNullOrWhiteSpace(sid)) return null;
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(
                @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\ProfileList\" + sid);
            string? path = key?.GetValue("ProfileImagePath") as string;
            if (string.IsNullOrWhiteSpace(path)) return null;
            return Environment.ExpandEnvironmentVariables(path);
        }
        catch
        {
            return null;
        }
    }
}

/// <summary>Detects the Microsoft Edge WebView2 Evergreen runtime (needed by the internal browser).</summary>
public static class WebView2Detector
{
    private const string ClientGuid = "{F3017226-FE2A-4295-8BDF-00C3A9A7E4C5}";
    private const string ClientPath = @"SOFTWARE\Microsoft\EdgeUpdate\Clients\" + ClientGuid;
    private const string ClientPathWow = @"SOFTWARE\WOW6432Node\Microsoft\EdgeUpdate\Clients\" + ClientGuid;

    public static bool IsInstalled()
    {
        try
        {
            if (HasVersion(RegistryHive.LocalMachine, RegistryView.Registry64, ClientPath)) return true;
            if (HasVersion(RegistryHive.LocalMachine, RegistryView.Registry32, ClientPathWow)) return true;
            if (HasVersion(RegistryHive.CurrentUser, RegistryView.Default, ClientPath)) return true;
        }
        catch
        {
        }
        return false;
    }

    private static bool HasVersion(RegistryHive hive, RegistryView view, string subKey)
    {
        using var baseKey = RegistryKey.OpenBaseKey(hive, view);
        using var key = baseKey.OpenSubKey(subKey);
        string? version = key?.GetValue("pv") as string;
        return !string.IsNullOrWhiteSpace(version) && version != "0.0.0.0";
    }
}
