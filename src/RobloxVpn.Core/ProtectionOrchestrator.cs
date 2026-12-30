using System.Diagnostics;
using System.Text;

namespace RobloxVpn.Core;

public sealed record ActionOutcome(bool Ok, string Message, VpnSnapshot? Vpn = null)
{
    public static ActionOutcome Fail(string message, VpnSnapshot? vpn = null) => new(false, message, vpn);
    public static ActionOutcome Success(string message, VpnSnapshot? vpn = null) => new(true, message, vpn);
}

public sealed class ProtectionStatus
{
    public bool KillSwitchArmed { get; set; }
    public string KillSwitchMessage { get; set; } = "";
    public VpnSnapshot Vpn { get; set; } = new();
    public int EnvironmentProcessCount { get; set; }
    public bool EnvironmentAccountEnabled { get; set; }
    public bool AssociationsConfigured { get; set; }
    public bool RobloxInstalled { get; set; }
    public string? RobloxExe { get; set; }
    public bool BrowserInstalled { get; set; }
    public GuardStatus? Guard { get; set; }
}

/// <summary>
/// Front-end used by the launcher and the CLI. The actual protection is owned by the
/// RobloxVpnGuard Windows service. This class only starts a short-lived session for the
/// current process, launches programs in the environment account, and reports status.
/// </summary>
public sealed class ProtectionOrchestrator
{
    private readonly AppSettings _settings;
    private readonly string _password;

    public VpnManager Vpn { get; }

    public ProtectionOrchestrator(AppSettings settings, string password)
    {
        _settings = settings;
        _password = password;
        Vpn = new VpnManager(settings);
    }

    public AppSettings Settings => _settings;

    /// <summary>
    /// Asks the guard service to start the tunnel, verify the egress country policy, install
    /// the per-account WFP isolation, and then enable the environment account. The current
    /// process becomes the session owner: it must keep its heartbeat fresh and stay alive.
    /// </summary>
    public async Task<ActionOutcome> EnsureProtectedAsync(CancellationToken ct = default)
    {
        int pid = Environment.ProcessId;
        DateTime startUtc = OwnerProcess.GetCurrentStartUtc();
        OwnerHeartbeat.Write(pid, startUtc);
        var response = await GuardClient.ActivateAsync(pid, startUtc, ct).ConfigureAwait(false);
        return response.Ok
            ? ActionOutcome.Success(response.Message, response.Vpn)
            : ActionOutcome.Fail(response.Message, response.Vpn);
    }

    private async Task<string?> ApplyAudioSettingsAsync(CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(_settings.AudioPlaybackDeviceId) &&
            string.IsNullOrWhiteSpace(_settings.AudioRecordingDeviceId))
        {
            return null;
        }

        try
        {
            var result = await Task.Run(() => AudioDeviceService.ApplyForEnvironment(
                    _settings, _password, _settings.AudioPlaybackDeviceId,
                    _settings.AudioRecordingDeviceId), ct).ConfigureAwait(false);
            if (result.Ok)
            {
                AppLogger.Info(
                    "Environment audio defaults applied: speaker=" +
                    (_settings.AudioPlaybackDeviceName ?? _settings.AudioPlaybackDeviceId ?? "(unchanged)") +
                    ", microphone=" +
                    (_settings.AudioRecordingDeviceName ?? _settings.AudioRecordingDeviceId ?? "(unchanged)") + ".");
                return null;
            }

            string error = "Environment audio defaults were not applied: " +
                           (result.Message ?? "unknown error");
            AppLogger.Warn(error);
            return error;
        }
        catch (Exception ex)
        {
            string error = "Environment audio defaults were not applied: " + ex.Message;
            AppLogger.Warn(error);
            return error;
        }
    }

    public async Task<ActionOutcome> StartRobloxAsync(CancellationToken ct = default,
        Action<ActionOutcome>? onProtectionActive = null, Action<string>? onProgress = null)
    {
        void Report(string message)
        {
            try { onProgress?.Invoke(message); }
            catch { }
        }

        var protection = await EnsureProtectedAsync(ct).ConfigureAwait(false);
        if (!protection.Ok) return protection;

        // Let the UI show the truth the moment protection is verified, before Roblox is
        // launched. Otherwise the dashboard still reads "protection off / VPN disconnected"
        // while the Roblox splash is already on screen, which looks like an unprotected launch.
        if (onProtectionActive != null)
        {
            try { onProtectionActive(protection); }
            catch (Exception ex) { AppLogger.Warn("Protection-active callback failed: " + ex.Message); }
        }

        // The default HTTP/HTTPS handler for the environment account is optional: the Roblox
        // login page opens in whatever browser that account uses (the internal browser when it
        // was set as default, otherwise the built-in browser such as Edge). Any browser started
        // in the environment account is still covered by the per-account WFP isolation.
        var assoc = await CheckAssociationsAsync(ct).ConfigureAwait(false);
        if (!assoc.Configured)
            AppLogger.Warn("Environment association note: " + assoc.Message +
                           " Roblox login will use the environment account's default browser instead.");

        string? exe = FindRobloxExe();
        if (exe == null)
        {
            await StopEnvironmentAsync(ct).ConfigureAwait(false);
            return ActionOutcome.Fail(
                "Official Roblox is not installed for the environment account. Open Setup in the launcher " +
                "to install it automatically.", protection.Vpn);
        }
        if (!AuthenticodeVerifier.IsValidlySignedBy(exe, "Roblox Corporation"))
        {
            AppLogger.Error("Start Roblox: refusing to launch an executable not validly signed by Roblox Corporation: " + exe);
            await StopEnvironmentAsync(ct).ConfigureAwait(false);
            return ActionOutcome.Fail(
                "The Roblox executable did not pass the Authenticode signer check (Roblox Corporation). Roblox was not started.",
                protection.Vpn);
        }

        // Re-check the live guard state immediately before launching. The activation check has
        // already happened; if the tunnel dropped (or the guard tore the session down) while
        // the association probe / executable lookup ran, Roblox must not be started.
        if (!await IsSessionLiveForCurrentOwnerAsync(ct).ConfigureAwait(false))
        {
            AppLogger.Warn("Start Roblox: protection is no longer live right before launch; Roblox was not started.");
            await StopEnvironmentAsync(ct).ConfigureAwait(false);
            return ActionOutcome.Fail(
                "Protection is no longer active (VPN/isolation not verified). Roblox was not started.",
                protection.Vpn);
        }

        try
        {
            // Roblox 0.751+ can leave a windowless tray client behind (RobloxPlayerBeta.exe
            // --launch-to-tray). A new launch then hands off to that client — or dies in
            // SingleInstanceGuard (error 1400/1460) — and the user sees nothing at all.
            // Close only those idle tray clients before starting a fresh windowed client.
            int idle = EnvironmentProcessManager.StopIdleTrayProcesses(_settings);
            if (idle > 0)
                AppLogger.Info($"Start Roblox: closed {idle} idle Roblox tray process(es) before launch.");

            LaunchResult? result = null;
            bool windowed = false;
            const int maxAttempts = 3;
            for (int attempt = 0; attempt < maxAttempts && !windowed; attempt++)
            {
                if (attempt > 0)
                {
                    // Roblox can self-update: the versioned executable that just exited may be
                    // gone and a new version-* folder may have appeared. Give the updater a
                    // moment, resolve the newest executable again and launch that one instead
                    // of asking the user to reinstall Roblox.
                    await Task.Delay(1500, ct).ConfigureAwait(false);
                    Report($"Roblox did not open its window yet — retrying ({attempt + 1} of {maxAttempts})...");
                    try
                    {
                        if (EnvironmentProcessManager.HasRobloxWindow(_settings))
                        {
                            windowed = true; // the earlier launch finally opened its window
                            break;
                        }
                        if (EnvironmentProcessManager.AnyInstallerRunning(_settings))
                        {
                            // Roblox's own updater/installer is still running (the blue "Roblox"
                            // installer window). A Roblox self-update can take minutes on a slow
                            // connection: wait for it to finish instead of relaunching the old
                            // client into the middle of the update (and instead of killing it).
                            AppLogger.Info("Start Roblox: Roblox updater/installer is still running; waiting for it to finish...");
                            Report("Roblox is updating itself (Roblox updater window is open) — waiting for it to finish. This can take a few minutes...");
                            windowed = await WaitForRobloxUpdaterAsync(TimeSpan.FromMinutes(8), ct).ConfigureAwait(false);
                            if (windowed) break;
                        }
                        // A windowless leftover (hung/crashed client or crash handler) blocks a
                        // clean relaunch. Close only windowless Roblox processes — never a real
                        // game window.
                        EnvironmentProcessManager.StopWindowlessRobloxProcesses(_settings);
                        int closed = EnvironmentProcessManager.StopIdleTrayProcesses(_settings);
                        if (closed > 0)
                            AppLogger.Info($"Start Roblox: closed {closed} idle Roblox tray process(es) before retry.");
                    }
                    catch (Exception ex) { AppLogger.Warn("Roblox cleanup probe failed: " + ex.Message); }
                }

                string? attemptExe = FindRobloxExe();
                if (string.IsNullOrWhiteSpace(attemptExe) || !File.Exists(attemptExe))
                    attemptExe = File.Exists(exe) ? exe : null;
                if (attemptExe == null)
                {
                    AppLogger.Warn("Start Roblox: no Roblox executable is available before launch attempt " + (attempt + 1) + ".");
                    break;
                }
                if (!AuthenticodeVerifier.IsValidlySignedBy(attemptExe, "Roblox Corporation"))
                {
                    AppLogger.Error("Start Roblox: refusing to launch an executable not validly signed by Roblox Corporation: " + attemptExe);
                    await StopEnvironmentAsync(ct).ConfigureAwait(false);
                    return ActionOutcome.Fail(
                        "The Roblox executable did not pass the Authenticode signer check (Roblox Corporation). Roblox was not started.",
                        protection.Vpn);
                }
                exe = attemptExe;
                result = EnvProcessLauncher.Launch(_settings, _password, exe, "", hidden: false, wait: false);
                AppLogger.Info(attempt == 0
                    ? $"Roblox launched as {_settings.EnvironmentUser}, pid {result.ProcessId}."
                    : $"Roblox relaunched as {_settings.EnvironmentUser}, pid {result.ProcessId}.");

                // A launch only counts as started when Roblox actually shows a window. Hold a
                // handle for the launched PID so its exit code can be reported if it dies.
                using var tracker = EnvironmentProcessManager.TryGetProcess(result.ProcessId);
                var waitResult = await WaitForRobloxWindowAsync(TimeSpan.FromSeconds(30), ct)
                    .ConfigureAwait(false);
                windowed = waitResult.Windowed;
                bool updaterRunning = waitResult.UpdaterRunning;
                if (!windowed && updaterRunning)
                {
                    // The launched client handed off to Roblox's own installer/updater (shown as
                    // the blue Roblox logo window with a Cancel button). On some machines and
                    // connections this update needs minutes. Previously the launcher treated
                    // that as "no window", stopped the environment and killed the updater
                    // mid-update — so the next launch started the same update again (a loop that
                    // survived every app update and even a Roblox reinstall). Wait for Roblox's
                    // updater to finish, then wait for the real game window.
                    AppLogger.Info("Start Roblox: Roblox updater/installer is running (the blue Roblox logo window); " +
                                   "waiting for it to finish (this can take several minutes)...");
                    Report("Roblox is updating itself (Roblox updater window is open) — waiting for it to finish. This can take a few minutes...");
                    windowed = await WaitForRobloxUpdaterAsync(TimeSpan.FromMinutes(8), ct).ConfigureAwait(false);
                }
                if (!windowed)
                {
                    AppLogger.Warn($"Start Roblox: launch pid {result.ProcessId} did not show a window " +
                                   $"({EnvironmentProcessManager.DescribeProcessExit(tracker)}); " +
                                   $"remaining Roblox processes: {EnvironmentProcessManager.CountRobloxProcesses(_settings)} " +
                                   $"(activity processes: {EnvironmentProcessManager.CountRobloxActivityProcesses(_settings)}).");
                }
            }

            if (!windowed || result == null)
            {
                bool live = await IsSessionLiveForCurrentOwnerAsync(ct).ConfigureAwait(false);
                if (!live)
                {
                    AppLogger.Warn("Start Roblox: protection was lost while waiting for the Roblox window; stopping the environment.");
                    await StopEnvironmentAsync(ct).ConfigureAwait(false);
                    return ActionOutcome.Fail(
                        "The VPN/protection was lost while Roblox was starting. Roblox was stopped.",
                        protection.Vpn);
                }
                AppLogger.Warn("Start Roblox: no Roblox window appeared; stopping the environment.");
                string diagnostic = WriteRobloxLaunchDiagnostics(exe, protection.Vpn);
                await StopEnvironmentAsync(ct).ConfigureAwait(false);
                return ActionOutcome.Fail(
                    "Roblox started but did not open a window. The environment was stopped. " +
                    "Start Roblox again; if this repeats, open Setup and press Reinstall Roblox. " +
                    "Diagnostics: " + diagnostic + " — logs: C:\\ProgramData\\RobloxVPN\\logs and " +
                    @"C:\Users\RobloxEnv\AppData\Local\Roblox\logs.",
                    protection.Vpn);
            }

            // Even after the window appeared, protection must still be live: fail closed if
            // the guard dropped the session between the last window poll and this point.
            if (!await IsSessionLiveForCurrentOwnerAsync(ct).ConfigureAwait(false))
            {
                AppLogger.Warn("Start Roblox: protection dropped right after the Roblox window appeared; stopping the environment.");
                await StopEnvironmentAsync(ct).ConfigureAwait(false);
                return ActionOutcome.Fail(
                    "The VPN/protection was lost right after Roblox started. Roblox was stopped.",
                    protection.Vpn);
            }

            return ActionOutcome.Success($"Roblox started (PID {result.ProcessId}).", protection.Vpn);
        }
        catch (Exception ex)
        {
            AppLogger.Error("Roblox launch failed: " + ex);
            await StopEnvironmentAsync(ct).ConfigureAwait(false);
            return ActionOutcome.Fail("Could not start Roblox: " + ex.Message, protection.Vpn);
        }
    }

    /// <summary>
    /// True only when the guard currently reports an active, isolation-applied, verified VPN
    /// session owned by this process. Used to fail closed right before and after a launch.
    /// </summary>
    private async Task<bool> IsSessionLiveForCurrentOwnerAsync(CancellationToken ct)
    {
        // The guard owns tunnel/handshake/egress health and tears the session down itself when
        // they fail. A single status request can transiently report VpnVerified=false or a
        // missing handshake while the guard is still Active (for example during a wg.exe or
        // egress-probe hiccup); retry before concluding protection was lost. The per-account
        // WFP isolation is still applied (tunnel interface only), so an active guard session
        // with isolation is a safe live state even while an egress probe is being retried.
        for (int attempt = 0; attempt < 5; attempt++)
        {
            try
            {
                var response = await GuardClient.StatusAsync(ct).ConfigureAwait(false);
                var s = response.Status;
                if (response.Ok && s != null &&
                    string.Equals(s.Phase, "Active", StringComparison.OrdinalIgnoreCase) &&
                    s.IsolationApplied &&
                    s.OwnerPid == Environment.ProcessId && s.OwnerAlive && s.HeartbeatFresh)
                    return true;
            }
            catch
            {
                // retry below
            }
            if (attempt < 4)
            {
                try { await Task.Delay(800, ct).ConfigureAwait(false); }
                catch (OperationCanceledException) { return false; }
            }
        }
        return false;
    }

    private async Task<(bool Windowed, bool UpdaterRunning)> WaitForRobloxWindowAsync(
        TimeSpan timeout, CancellationToken ct)
    {
        var started = DateTime.UtcNow;
        while (DateTime.UtcNow - started < timeout)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                if (EnvironmentProcessManager.HasRobloxWindow(_settings)) return (true, false);
                // The initial Roblox process can hand off to the real client, so only treat
                // "no Roblox process at all after a few seconds" as a failed launch.
                if (DateTime.UtcNow - started > TimeSpan.FromSeconds(6) &&
                    EnvironmentProcessManager.CountRobloxActivityProcesses(_settings) == 0)
                    return (false, false);
            }
            catch (Exception ex)
            {
                // Process enumeration can fail transiently while Roblox is starting (including
                // during a self-update). A probe error must not abort the launch and kill Roblox.
                AppLogger.Warn("Roblox window probe failed (will retry): " + ex.Message);
            }
            await Task.Delay(700, ct).ConfigureAwait(false);
        }
        bool windowed = false;
        bool updater = false;
        try { windowed = EnvironmentProcessManager.HasRobloxWindow(_settings); } catch { }
        try { updater = EnvironmentProcessManager.AnyInstallerRunning(_settings); } catch { }
        return (windowed, updater);
    }

    /// <summary>
    /// Waits while Roblox's own bootstrapper/installer or launcher is running (for example the
    /// blue "Roblox" update window with a Cancel button), up to <paramref name="timeout"/>.
    /// Returns true as soon as a real Roblox game window appears. When the updater exits, it
    /// gives the freshly updated client a short moment to open its window (the installer often
    /// starts Roblox itself). It never kills or relaunches anything while the updater runs.
    /// </summary>
    private async Task<bool> WaitForRobloxUpdaterAsync(TimeSpan timeout, CancellationToken ct)
    {
        var started = DateTime.UtcNow;
        while (DateTime.UtcNow - started < timeout)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                if (EnvironmentProcessManager.HasRobloxWindow(_settings)) return true;
                if (!EnvironmentProcessManager.AnyInstallerRunning(_settings))
                {
                    // Updater finished. Roblox usually starts the new client by itself; wait a
                    // little for its window, or for the new RobloxPlayerBeta process to appear.
                    var grace = DateTime.UtcNow.AddSeconds(20);
                    while (DateTime.UtcNow < grace)
                    {
                        ct.ThrowIfCancellationRequested();
                        if (EnvironmentProcessManager.HasRobloxWindow(_settings)) return true;
                        if (!EnvironmentProcessManager.AnyInstallerRunning(_settings) &&
                            EnvironmentProcessManager.CountRobloxActivityProcesses(_settings) == 0)
                            return false;
                        await Task.Delay(700, ct).ConfigureAwait(false);
                    }
                    try { return EnvironmentProcessManager.HasRobloxWindow(_settings); }
                    catch { return false; }
                }
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex)
            {
                // A transient process/version query failure must not abandon a running updater.
                AppLogger.Warn("Roblox updater wait probe failed (will retry): " + ex.Message);
            }
            await Task.Delay(1000, ct).ConfigureAwait(false);
        }
        AppLogger.Warn("Start Roblox: Roblox updater/installer is still running after " +
                       timeout.TotalMinutes.ToString("0") + " minute(s).");
        try { return EnvironmentProcessManager.HasRobloxWindow(_settings); }
        catch { return false; }
    }

    /// <summary>
    /// Writes a small, privacy-conscious diagnostic snapshot when Roblox refuses to open a
    /// window. It deliberately contains only local technical facts (no VPN endpoints, keys,
    /// passwords or network identifiers): resolved executable + version, version folder
    /// contents, Roblox process list and last known egress metadata. This makes the next
    /// occurrence on another machine diagnosable without guessing.
    /// </summary>
    private string WriteRobloxLaunchDiagnostics(string? exe, VpnSnapshot? vpn)
    {
        string fileName = "roblox-launch-" + DateTime.Now.ToString("yyyyMMdd-HHmmss") + ".txt";
        string path = Path.Combine(AppPaths.LogsDir, fileName);
        try
        {
            Directory.CreateDirectory(AppPaths.LogsDir);
            var sb = new StringBuilder();
            sb.AppendLine("Roblox launch failed at " + DateTime.Now.ToString("o"));
            sb.AppendLine("App version: " + AppInfo.Version + " (channel " + AppInfo.Channel + ")");
            sb.AppendLine("App OS: " + Environment.OSVersion.VersionString);
            sb.AppendLine("Environment user: " + _settings.EnvironmentUser);
            sb.AppendLine("Resolved exe: " + (exe ?? "(none)"));
            if (!string.IsNullOrWhiteSpace(exe) && File.Exists(exe))
            {
                try
                {
                    var vi = FileVersionInfo.GetVersionInfo(exe);
                    sb.AppendLine("Exe product version: " + vi.ProductVersion);
                    sb.AppendLine("Exe file version: " + vi.FileVersion);
                    sb.AppendLine("Exe size: " + new FileInfo(exe).Length);
                    sb.AppendLine("Exe signed by Roblox Corporation: " +
                                  AuthenticodeVerifier.IsValidlySignedBy(exe, "Roblox Corporation"));
                }
                catch (Exception ex2) { sb.AppendLine("Exe info error: " + ex2.Message); }
                try
                {
                    string? dir = Path.GetDirectoryName(exe);
                    if (!string.IsNullOrWhiteSpace(dir) && Directory.Exists(dir))
                        sb.AppendLine("Version folder files: " +
                                      string.Join(", ", Directory.GetFiles(dir).Select(Path.GetFileName)));
                }
                catch (Exception ex2) { sb.AppendLine("Version folder listing error: " + ex2.Message); }
            }
            try
            {
                var managed = EnvironmentProcessManager.GetManagedProcesses(_settings);
                sb.AppendLine("Managed processes (" + managed.Count + "): " +
                              string.Join("; ", managed.Select(p => p.Name + ":" + p.Id + ":" + p.SessionId)));
                sb.AppendLine("Managed activity processes: " + EnvironmentProcessManager.CountRobloxActivityProcesses(_settings));
            }
            catch (Exception ex2) { sb.AppendLine("Process query error: " + ex2.Message); }
            try
            {
                if (vpn != null)
                    sb.AppendLine("VPN at launch: ready=" + vpn.Ready + "; tunnelUp=" + vpn.TunnelUp +
                                  "; probeOk=" + vpn.ProbeOk +
                                  (string.IsNullOrWhiteSpace(vpn.Location) ? "" : "; location=" + vpn.Location) +
                                  (string.IsNullOrWhiteSpace(vpn.Colo) ? "" : "; colo=" + vpn.Colo) +
                                  (string.IsNullOrWhiteSpace(vpn.Message) ? "" : "; message=" + vpn.Message));
            }
            catch { }
            sb.AppendLine("Roblox client logs (environment account): C:\\Users\\" + _settings.EnvironmentUser +
                          "\\AppData\\Local\\Roblox\\logs — copy them from an elevated prompt if needed.");
            File.WriteAllText(path, sb.ToString(), Encoding.UTF8);
            AppLogger.Warn("Roblox launch diagnostics written to " + path);
        }
        catch (Exception ex)
        {
            AppLogger.Warn("Could not write Roblox launch diagnostics: " + ex.Message);
        }
        return path;
    }

    public async Task<ActionOutcome> OpenBrowserAsync(string? url = null, CancellationToken ct = default)
    {
        if (!string.IsNullOrWhiteSpace(url) &&
            !(Uri.TryCreate(url, UriKind.Absolute, out var uri) &&
              (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps)))
        {
            return ActionOutcome.Fail("The internal browser only accepts http:// and https:// URLs.");
        }

        var protection = await EnsureProtectedAsync(ct).ConfigureAwait(false);
        if (!protection.Ok) return protection;

        if (!File.Exists(_settings.BrowserExe))
        {
            await StopEnvironmentAsync(ct).ConfigureAwait(false);
            return ActionOutcome.Fail("Internal browser is not installed: " + _settings.BrowserExe, protection.Vpn);
        }

        try
        {
            string args = string.IsNullOrWhiteSpace(url) ? "" : Quote(url);
            var result = EnvProcessLauncher.Launch(_settings, _password, _settings.BrowserExe, args,
                hidden: false, wait: false);
            return ActionOutcome.Success($"Internal browser started (PID {result.ProcessId}).", protection.Vpn);
        }
        catch (Exception ex)
        {
            AppLogger.Error("Browser launch failed: " + ex.Message);
            await StopEnvironmentAsync(ct).ConfigureAwait(false);
            return ActionOutcome.Fail("Could not start the internal browser: " + ex.Message, protection.Vpn);
        }
    }

    /// <summary>
    /// Normal stop. Stops environment programs, disables the account, removes the
    /// per-account isolation and stops the tunnel. Host internet and LAN are never blocked.
    /// </summary>
    public async Task<ActionOutcome> StopEnvironmentAsync(CancellationToken ct = default)
    {
        int killed;
        try
        {
            killed = EnvironmentProcessManager.StopManagedProcesses(_settings);
        }
        catch
        {
            killed = 0;
        }

        var response = await GuardClient.DeactivateAsync("stop-environment", ct).ConfigureAwait(false);

        // The guard already sweeps while tearing down; sweep once more from here as well so a
        // Roblox updater/bootstrapper that was spawned during the teardown cannot survive the
        // stop with the environment account disabled and no VPN.
        try
        {
            killed += EnvironmentProcessManager.SweepManagedProcesses(_settings, TimeSpan.FromSeconds(4));
        }
        catch (Exception ex)
        {
            AppLogger.Warn("Post-deactivate environment sweep failed: " + ex.Message);
        }

        if (!response.Ok)
            return ActionOutcome.Fail(response.Message);

        string message = killed > 0
            ? $"Stopped {killed} environment program(s), removed isolation and stopped the VPN. Host internet/LAN were never blocked."
            : "Isolation removed and VPN stopped. Host internet/LAN were never blocked.";
        return ActionOutcome.Success(message, response.Vpn);
    }

    /// <summary>Administrative alias for a full stop; host networking is never blocked anymore.</summary>
    public Task<ActionOutcome> DisarmAsync(CancellationToken ct = default) => StopEnvironmentAsync(ct);

    public async Task<ProtectionStatus> GetStatusAsync(bool probe = true, bool checkAssociations = true,
        CancellationToken ct = default)
    {
        var status = new ProtectionStatus();

        GuardResponse guardResponse;
        try
        {
            guardResponse = await GuardClient.StatusAsync(ct).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            guardResponse = new GuardResponse { Ok = false, Message = ex.Message };
        }

        var guard = guardResponse.Status;
        status.Guard = guard;
        status.KillSwitchArmed = guard != null && guard.Phase == "Active" && guard.IsolationApplied;
        status.KillSwitchMessage = guard == null
            ? "Guard service is unavailable: " + guardResponse.Message
            : status.KillSwitchArmed
                ? "Per-account WFP isolation active for RobloxEnv only. Host firewall is untouched."
                : "Protection is not active. Host networking is untouched." +
                  (guard.LastError is { Length: > 0 } error ? " Last error: " + error : "");

        // Never probe egress directly from the host while no protected tunnel is active:
        // otherwise "status" would display the host's real IP/location as if it were VPN
        // state. Only probe when the guard reports an active, isolated tunnel.
        bool probeVpn = probe && guard != null && guard.Phase == "Active" &&
                        guard.IsolationApplied && guard.TunnelUp;
        status.Vpn = await Vpn.GetSnapshotAsync(probeVpn, ct).ConfigureAwait(false);
        var procs = EnvironmentProcessManager.GetManagedProcesses(_settings);
        status.EnvironmentProcessCount = procs.Count;
        status.RobloxInstalled = FindRobloxExe() != null;
        status.RobloxExe = _settings.RobloxExe;
        status.BrowserInstalled = File.Exists(_settings.BrowserExe);
        status.EnvironmentAccountEnabled = await EnvironmentAccount.IsEnabledAsync(_settings, ct).ConfigureAwait(false);
        status.AssociationsConfigured = _settings.AssociationsConfigured;

        // Read-only association check; only while a protected session is active (the
        // environment account is enabled by the guard and no session is started here).
        if (status.KillSwitchArmed && checkAssociations)
        {
            var assoc = await CheckAssociationsAsync(ct).ConfigureAwait(false);
            status.AssociationsConfigured = assoc.Configured;
        }
        return status;
    }

    public sealed record AssociationCheck(bool Configured, string Message);

    /// <summary>
    /// Reads the environment account's HKCU URL associations through a hidden helper process.
    /// This is a read-only probe; it cannot and does not modify UCPD-protected keys. The
    /// environment account must already be enabled by an active guard session.
    /// </summary>
    public async Task<AssociationCheck> CheckAssociationsAsync(CancellationToken ct = default)
    {
        try
        {
            if (!await EnvironmentAccount.IsEnabledAsync(_settings, ct).ConfigureAwait(false))
                return new AssociationCheck(false,
                    "Environment account is disabled. Start a protected session to verify associations.");

            string logDir = Path.Combine(_settings.EnvironmentProfile, "AppData", "Local", "RobloxVPN");
            Directory.CreateDirectory(logDir);
            string outFile = Path.Combine(logDir, "association-probe.txt");
            if (File.Exists(outFile)) File.Delete(outFile);

            string inner =
                "reg query \"HKCU\\Software\\Microsoft\\Windows\\Shell\\Associations\\UrlAssociations\\http\\UserChoiceLatest\\ProgId\" " +
                "/v ProgId > \"" + outFile + "\" 2>&1 & " +
                "reg query \"HKCU\\Software\\Microsoft\\Windows\\Shell\\Associations\\UrlAssociations\\https\\UserChoiceLatest\\ProgId\" " +
                "/v ProgId >> \"" + outFile + "\" 2>&1";
            string cmdArgs = "/d /c " + inner;
            EnvProcessLauncher.Launch(_settings, _password,
                Path.Combine(Environment.SystemDirectory, "cmd.exe"), cmdArgs,
                hidden: true, wait: true, timeoutMs: 15000);
            await Task.Delay(150, ct).ConfigureAwait(false);

            if (!File.Exists(outFile))
                return new AssociationCheck(false, "Could not read environment URL associations.");
            string text = File.ReadAllText(outFile);
            var lines = text.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)
                .Select(l => l.Trim()).ToList();
            int matches = lines.Count(l => l.Contains("REG_SZ", StringComparison.OrdinalIgnoreCase)
                                           && l.Contains(_settings.BrowserProgId, StringComparison.OrdinalIgnoreCase));
            bool ok = matches >= 2;
            if (ok)
            {
                _settings.AssociationsConfigured = true;
                _settings.Save();
                return new AssociationCheck(true, "HTTP and HTTPS are bound to " + _settings.BrowserProgId + ".");
            }
            return new AssociationCheck(false,
                "Expected both HTTP and HTTPS to be bound to " + _settings.BrowserProgId + ".");
        }
        catch (Exception ex)
        {
            return new AssociationCheck(false, "Association probe failed: " + ex.Message);
        }
    }

    public string? FindRobloxExe() => RobloxLocator.Find(_settings);

    private static string Quote(string value) => "\"" + value.Replace("\"", "\\\"") + "\"";
}
