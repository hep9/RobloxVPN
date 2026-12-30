using System.ServiceProcess;
using RobloxVpn.Core;

namespace RobloxVpn.Guard;

/// <summary>
/// Owns the short-lived lifetime of the protected environment. It is the only component that
/// starts/stops the WireGuard tunnel and applies/removes the per-account WFP isolation.
/// It never changes Windows Firewall profile defaults. Host traffic is never blocked.
/// </summary>
public sealed class GuardService : ServiceBase
{
    private readonly SemaphoreSlim _gate = new(1, 1);

    private CancellationTokenSource? _cts;
    private Task? _loop;
    private string _phase = "Idle";
    private int _ownerPid;
    private DateTime? _ownerStartUtc;
    private DateTime? _activeSinceUtc;
    private long _tunnelLuid;
    private bool _isolationApplied;
    private AppSettings? _settings;
    private VpnManager? _vpn;
    private WfpIsolation? _wfp;
    private VpnSnapshot? _lastVpn;
    private string? _lastError;
    private string? _lastCleanupReason;
    private DateTime _lastTunnelCheckUtc = DateTime.MinValue;
    private DateTime _lastHandshakeCheckUtc = DateTime.MinValue;
    private DateTime _lastProbeUtc = DateTime.MinValue;
    private DateTime _lastIsolationCheckUtc = DateTime.MinValue;
    private DateTime _lastOwnerCheckUtc = DateTime.MinValue;
    private DateTime _lastIdleSweepUtc = DateTime.MinValue;
    private int _probeFailures;
    private int _handshakeFailures;
    // Roblox re-adds its own logon auto-start entry (--launch-to-tray) on every run. It must
    // not survive into an interactive logon of RobloxEnv (the default-browser step runs with
    // the guard stopped), so it is removed from the profile hive while idle.
    private bool _autoStartCleanNeeded = true;
    private DateTime _lastAutoStartCleanUtc = DateTime.MinValue;

    public GuardService()
    {
        ServiceName = GuardPaths.ServiceName;
        CanStop = true;
        CanShutdown = true;
        AutoLog = true;
    }

    protected override void OnStart(string[] args)
    {
        _cts = new CancellationTokenSource();
        _loop = Task.Run(() => RunLoopAsync(_cts.Token));
    }

    protected override void OnStop() => StopService();

    protected override void OnShutdown() => StopService();

    private void StopService()
    {
        try { _cts?.Cancel(); } catch { }
        try { _loop?.Wait(TimeSpan.FromSeconds(25)); } catch { }
    }

    public async Task RunConsoleAsync()
    {
        using var cts = new CancellationTokenSource();
        Console.CancelKeyPress += (_, e) =>
        {
            e.Cancel = true;
            cts.Cancel();
        };
        await RunLoopAsync(cts.Token).ConfigureAwait(false);
    }

    private async Task RunLoopAsync(CancellationToken token)
    {
        AppLogger.Info("Guard: loop starting.");
        try
        {
            await RecoverOnStartAsync(token).ConfigureAwait(false);
            while (!token.IsCancellationRequested)
            {
                await ProcessRequestsAsync(token).ConfigureAwait(false);
                await MonitorAsync(token).ConfigureAwait(false);
                await Task.Delay(200, token).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
            // normal service stop
        }
        catch (Exception ex)
        {
            _lastError = ex.Message;
            AppLogger.Error("Guard: loop failed: " + ex);
        }
        finally
        {
            try
            {
                await DeactivateCoreAsync("service-stop", CancellationToken.None).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                AppLogger.Error("Guard: final cleanup failed: " + ex.Message);
            }
            AppLogger.Info("Guard: loop stopped.");
        }
    }

    /// <summary>
    /// Adds the public fallback DNS resolvers to the saved WireGuard config if they are
    /// missing. The tunnel routes them through the VPN, so a provider DNS that is dead or
    /// slow can no longer break name resolution for the whole protected session. Existing
    /// installs get this automatically; the provider's own DNS stays first.
    /// </summary>
    private void EnsureFallbackDnsInConfig()
    {
        try
        {
            string path = AppPaths.WireGuardConfigFile;
            if (!File.Exists(path)) return;
            string original;
            using (var stream = SecureFileSystem.OpenReadExact(path))
            using (var reader = new StreamReader(stream, System.Text.Encoding.UTF8))
                original = reader.ReadToEnd();
            string updated = VpnConfigHelper.WithFallbackDns(original);
            if (!string.Equals(original, updated, StringComparison.Ordinal))
            {
                SecureFileSystem.WriteAllTextAtomic(path, updated, new System.Text.UTF8Encoding(false));
                AppLogger.Info("Guard: added public fallback DNS servers to the VPN config (provider DNS stays first).");
            }
        }
        catch (Exception ex)
        {
            AppLogger.Warn("Guard: could not add fallback DNS servers to the VPN config: " + ex.Message);
        }
    }

    private async Task RecoverOnStartAsync(CancellationToken token)
    {
        bool hadStaleState = File.Exists(GuardPaths.SessionFile);
        int staleFilters = 0;
        int envProcesses = 0;
        bool envClear = false;

        try
        {
            _settings = AppSettings.Load();
        }
        catch (Exception ex)
        {
            AppLogger.Warn("Guard: settings unavailable during recovery: " + ex.Message);
        }

        if (_settings != null)
            EnsureFallbackDnsInConfig();

        if (_settings != null)
        {
            try { envProcesses = EnvironmentProcessManager.GetAllEnvironmentProcesses(_settings).Count; } catch { }
            // Fail-closed startup: disable the environment account and stop any environment
            // programs before touching stale isolation/tunnel state. A process that survived a
            // crash must not keep running with direct internet once the stale filters are gone.
            try
            {
                var disable = await EnvironmentAccount.SetEnabledAsync(_settings, false, token).ConfigureAwait(false);
                if (!disable.Ok) AppLogger.Warn("Guard: " + disable.Message);
            }
            catch (Exception ex)
            {
                AppLogger.Warn("Guard: environment account disable failed: " + ex.Message);
            }
            try { envClear = EnvironmentProcessManager.SweepAllEnvironmentProcesses(_settings, TimeSpan.FromSeconds(8)); }
            catch (Exception ex)
            {
                envClear = false;
                AppLogger.Warn("Guard: environment sweep during recovery failed: " + ex.Message);
            }
            try
            {
                var legacy = await LegacyCleanup.RestoreIfNeededAsync(_settings, token).ConfigureAwait(false);
                if (!legacy.Ok) AppLogger.Warn("Guard: " + legacy.Message);
            }
            catch (Exception ex)
            {
                AppLogger.Warn("Guard: legacy firewall restore failed: " + ex.Message);
            }
        }
        else
        {
            // Without settings the account SID is unknown; do not remove any protective filter.
            envClear = false;
            AppLogger.Warn("Guard: settings unavailable; keeping protective filters/rules (fail-closed).");
        }

        // Never let the autostart services keep the tunnel alive without an explicit session.
        try
        {
            await WindowsServiceHelper.EnsureNotAutoStartAsync("WireGuardManager", token).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            AppLogger.Warn("Guard: WireGuardManager not-manual: " + ex.Message);
        }

        try
        {
            _wfp = TryOpenWfp();
            if (_wfp != null)
            {
                staleFilters = _wfp.CountInstalled();
                if (envClear)
                {
                    _wfp.RemoveAll();
                }
                else
                {
                    AppLogger.Warn("Guard: FAIL-CLOSED: keeping existing WFP filters because RobloxEnv is not confirmed empty.");
                }
                _wfp.Dispose();
                _wfp = null;
            }
            if (envClear)
            {
                var icmp = IcmpEchoBlocker.Remove();
                if (!icmp.Ok) AppLogger.Warn("Guard: " + icmp.Message);
            }
        }
        catch (Exception ex)
        {
            AppLogger.Warn("Guard: stale WFP cleanup failed: " + ex.Message);
        }

        string tunnelService = _settings?.TunnelService ?? "WireGuardTunnel$RobloxVPN";
        if (envClear)
        {
            try
            {
                await WindowsServiceHelper.StopIfRunningAsync(tunnelService, token).ConfigureAwait(false);
                await WindowsServiceHelper.SetManualAsync(tunnelService, token).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                AppLogger.Warn("Guard: tunnel cleanup failed: " + ex.Message);
            }
        }
        else
        {
            // Keep the tunnel up while fail-closed filters stay in place: the host keeps DNS via
            // the tunnel and RobloxEnv stays isolated; the idle sweep finishes cleanup once the
            // remaining processes are gone.
            AppLogger.Warn("Guard: FAIL-CLOSED: tunnel left running until RobloxEnv processes are gone.");
        }

        CleanupFiles();
        _phase = "Idle";
        _ownerPid = 0;
        _ownerStartUtc = null;
        _activeSinceUtc = null;
        _tunnelLuid = 0;
        _isolationApplied = false;
        _lastVpn = null;
        _lastCleanupReason = hadStaleState || staleFilters > 0 || envProcesses > 0
            ? "startup-recovery"
            : null;
        AppLogger.Info(hadStaleState || staleFilters > 0 || envProcesses > 0
            ? $"Guard: startup recovery completed (stale session={hadStaleState}, stale filters={staleFilters}, env processes={envProcesses}, filtersRemoved={envClear})."
            : "Guard: started idle. Tunnel and isolation are off; host networking untouched.");
    }

    private void CleanupFiles()
    {
        try { if (File.Exists(GuardPaths.SessionFile)) File.Delete(GuardPaths.SessionFile); } catch { }
        OwnerHeartbeat.DeleteAll();
        try
        {
            if (!Directory.Exists(GuardPaths.IpcDir)) return;
            foreach (var file in Directory.GetFiles(GuardPaths.IpcDir))
            {
                if (File.GetLastWriteTimeUtc(file) < DateTime.UtcNow.AddMinutes(-2))
                {
                    try { File.Delete(file); } catch { }
                }
            }
        }
        catch { }
    }

    private static WfpIsolation? TryOpenWfp()
    {
        try { return new WfpIsolation(); }
        catch (Exception ex)
        {
            AppLogger.Warn("Guard: WFP engine unavailable: " + ex.Message);
            return null;
        }
    }

    private async Task ProcessRequestsAsync(CancellationToken token)
    {
        var requests = new List<FileInfo>();
        try
        {
            Directory.CreateDirectory(GuardPaths.IpcDir);
            requests = new DirectoryInfo(GuardPaths.IpcDir)
                .GetFiles("*.req.json")
                .OrderBy(f => f.LastWriteTimeUtc)
                .Take(8)
                .ToList();
        }
        catch
        {
            return;
        }

        foreach (var file in requests)
        {
            if (token.IsCancellationRequested) break;
            GuardResponse response;
            GuardRequest? request = GuardJson.TryRead<GuardRequest>(file.FullName);
            // The request id becomes a response file name. Only accept a canonical 32-hex id
            // that also matches the request file name (no path separators or traversal).
            bool validId = request != null && !string.IsNullOrWhiteSpace(request.Id) &&
                           request.Id.Length == 32 && request.Id.All(Uri.IsHexDigit);
            if (!validId ||
                !string.Equals(file.Name, request!.Id + ".req.json", StringComparison.OrdinalIgnoreCase))
            {
                TryDelete(file.FullName);
                continue;
            }

            try
            {
                bool expired = (request.CreatedUtc != default &&
                                request.CreatedUtc.ToUniversalTime() < DateTime.UtcNow.AddMinutes(-2)) ||
                               (request.ExpiresUtc != default &&
                                request.ExpiresUtc.ToUniversalTime() < DateTime.UtcNow);
                response = expired
                    ? new GuardResponse { Id = request.Id, Ok = false, Message = "Expired guard request." }
                    : await HandleRequestAsync(request, token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                AppLogger.Error("Guard: request failed: " + ex);
                response = new GuardResponse { Id = request.Id, Ok = false, Message = ex.Message };
            }

            try
            {
                response.Id = request.Id;
                GuardJson.WriteAtomic(GuardPaths.ResponseFile(request.Id), response);
            }
            catch (Exception ex)
            {
                AppLogger.Warn("Guard: could not write response: " + ex.Message);
            }
            TryDelete(file.FullName);
        }
    }

    private async Task<GuardResponse> HandleRequestAsync(GuardRequest request, CancellationToken token)
    {
        switch (request.Command.ToLowerInvariant())
        {
            case "status":
                return await HandleStatusAsync(request, token).ConfigureAwait(false);
            case "activate":
                return await HandleActivateAsync(request, token).ConfigureAwait(false);
            case "deactivate":
                return await HandleDeactivateAsync(request, token).ConfigureAwait(false);
            default:
                return new GuardResponse
                {
                    Id = request.Id, Ok = false, Message = "Unknown guard command: " + request.Command
                };
        }
    }

    private async Task<GuardResponse> HandleStatusAsync(GuardRequest request, CancellationToken token)
    {
        await _gate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            return new GuardResponse
            {
                Id = request.Id,
                Ok = true,
                Message = "Guard status",
                Status = await BuildStatusAsync(token).ConfigureAwait(false),
                Vpn = _lastVpn
            };
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task<GuardResponse> HandleActivateAsync(GuardRequest request, CancellationToken token)
    {
        await _gate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            if (_phase == "Active" && _ownerPid == request.OwnerPid &&
                _ownerStartUtc != null && request.OwnerStartUtc != null &&
                Math.Abs((_ownerStartUtc.Value - request.OwnerStartUtc.Value.ToUniversalTime()).TotalSeconds) <= 3)
            {
                return new GuardResponse
                {
                    Id = request.Id, Ok = true, Message = "Session already active for this owner.",
                    Status = await BuildStatusAsync(token).ConfigureAwait(false), Vpn = _lastVpn
                };
            }

            if (_phase != "Idle")
            {
                string owner = _ownerPid > 0 ? " (owner PID " + _ownerPid + ")" : "";
                return new GuardResponse
                {
                    Id = request.Id,
                    Ok = false,
                    Message = _phase == "Active"
                        ? "A protected session is already active" + owner + ". Stop it before starting another."
                        : "The guard is busy transitioning state (" + _phase + "). Retry shortly.",
                    Status = await BuildStatusAsync(token).ConfigureAwait(false)
                };
            }

            if (request.OwnerPid <= 0 || request.OwnerStartUtc == null)
                return new GuardResponse
                {
                    Id = request.Id, Ok = false,
                    Message = "activate requires a live owner process (pid + start time)."
                };
            DateTime ownerStart = request.OwnerStartUtc.Value.ToUniversalTime();
            if (!OwnerProcess.IsAlive(request.OwnerPid, ownerStart))
                return new GuardResponse
                {
                    Id = request.Id, Ok = false, Message = "The session owner process is not running."
                };
            if (!OwnerHeartbeat.IsFreshFor(request.OwnerPid, ownerStart, TimeSpan.FromSeconds(15)))
                return new GuardResponse
                {
                    Id = request.Id, Ok = false,
                    Message = "The session owner heartbeat is missing or stale."
                };

            try
            {
                var settings = AppSettings.Load();
                var vpn = new VpnManager(settings);
                _settings = settings;
                _vpn = vpn;
                _lastVpn = null;
                _lastError = null;
                _probeFailures = 0;
                _handshakeFailures = 0;
                _ownerPid = request.OwnerPid;
                _ownerStartUtc = ownerStart;
                _activeSinceUtc = DateTime.UtcNow;
                _tunnelLuid = 0;
                _isolationApplied = false;
                _phase = "Starting";
                WriteSessionState();

                AppLogger.Info($"Guard: activation requested by process {request.OwnerPid}.");

                // The environment account is disabled first (so nothing new can log on), then
                // any environment programs are swept until none remain — before any VPN or
                // isolation work. A stale Roblox process must never outlive the start of the
                // session, otherwise it would be running before the tunnel is verified.
                var disable = await EnvironmentAccount.SetEnabledAsync(settings, false, token).ConfigureAwait(false);
                if (!disable.Ok) throw new InvalidOperationException(disable.Message);
                if (!EnvironmentProcessManager.SweepAllEnvironmentProcesses(settings, TimeSpan.FromSeconds(6)))
                    throw new InvalidOperationException(
                        "FAIL-CLOSED: processes owned by the RobloxEnv account are still running; cannot start protection.");

                // Refuse to start a tunnel whose config would activate WireGuard's implicit
                // Windows kill switch and block the host's LAN/internet.
                var configCheck = TunnelConfigValidator.Validate(AppPaths.WireGuardConfigFile);
                if (!configCheck.Ok)
                    throw new InvalidOperationException(configCheck.Message);

                // Make sure the config has public fallback DNS servers after the provider's
                // own DNS (also migrates configs saved by older versions).
                EnsureFallbackDnsInConfig();

                // No autostart: the tunnel is started only here and its start type stays Manual.
                await WindowsServiceHelper.EnsureNotAutoStartAsync("WireGuardManager", token).ConfigureAwait(false);
                await vpn.SetStartupTypeAsync(false).ConfigureAwait(false);

                var ready = await vpn.EnsureReadyAsync(token).ConfigureAwait(false);
                if (!ready.Ok)
                    throw new InvalidOperationException("VPN is not ready: " + ready.Message);
                _lastVpn = ready.Snapshot;

                ulong luid = WfpIsolation.TryGetInterfaceLuid(settings.TunnelInterface);
                if (luid == 0)
                    throw new InvalidOperationException("Tunnel interface not found: " + settings.TunnelInterface);

                _wfp?.Dispose();
                _wfp = new WfpIsolation();
                _wfp.Apply(settings, luid, includeDns: true);
                _tunnelLuid = (long)luid;
                _isolationApplied = true;

                // WFP cannot attribute ICMP echo to RobloxEnv (Windows attributes it to SYSTEM),
                // so block ICMPv4/ICMPv6 echo machine-wide while the protected session is active.
                var icmpBlock = IcmpEchoBlocker.EnsureBlocked();
                if (!icmpBlock.Ok)
                    throw new InvalidOperationException("ICMP echo blocking could not be enforced: " + icmpBlock.Message);

                // Diagnostic: name resolution must work through the tunnel while the DNS
                // filters are installed. With the fallback DNS servers this survives a dead
                // provider DNS; if it still fails, leave a clear reason in the log instead of
                // letting programs silently fail to resolve names.
                try
                {
                    using var dnsCts = CancellationTokenSource.CreateLinkedTokenSource(token);
                    dnsCts.CancelAfter(TimeSpan.FromSeconds(6));
                    var addresses = await System.Net.Dns.GetHostAddressesAsync("apis.roblox.com", dnsCts.Token)
                        .ConfigureAwait(false);
                    if (addresses.Length == 0)
                        AppLogger.Warn("Guard: DNS check after isolation returned no addresses for apis.roblox.com.");
                }
                catch (Exception ex)
                {
                    AppLogger.Warn("Guard: DNS check after isolation failed for apis.roblox.com: " + ex.Message);
                }

                if (!OwnerProcess.IsAlive(request.OwnerPid, ownerStart) ||
                    !OwnerHeartbeat.IsFreshFor(request.OwnerPid, ownerStart, TimeSpan.FromSeconds(15)))
                    throw new InvalidOperationException("Session owner disappeared during activation.");

                // Protection is now verified; make sure no stale environment process exists
                // when the account is re-enabled and the launcher is told to start Roblox.
                if (!EnvironmentProcessManager.SweepAllEnvironmentProcesses(settings, TimeSpan.FromSeconds(3)))
                    throw new InvalidOperationException(
                        "FAIL-CLOSED: RobloxEnv processes reappeared during activation; session aborted.");
                var enable = await EnvironmentAccount.SetEnabledAsync(settings, true, token).ConfigureAwait(false);
                if (!enable.Ok) throw new InvalidOperationException(enable.Message);

                _phase = "Active";
                _lastCleanupReason = null;
                WriteSessionState();
                AppLogger.Info(
                    $"Guard: isolation active (RobloxEnv only); tunnel LUID {luid}; egress {ready.Snapshot?.EgressIp} ({ready.Snapshot?.Location}).");

                return new GuardResponse
                {
                    Id = request.Id,
                    Ok = true,
                    Message = $"Protected. Egress {ready.Snapshot?.EgressIp} ({ready.Snapshot?.Location}).",
                    Status = await BuildStatusAsync(token).ConfigureAwait(false),
                    Vpn = ready.Snapshot
                };
            }
            catch (Exception ex)
            {
                _lastError = ex.Message;
                AppLogger.Error("Guard: activation failed: " + ex.Message);
                await DeactivateCoreAsync("activation-failed", CancellationToken.None).ConfigureAwait(false);
                return new GuardResponse
                {
                    Id = request.Id, Ok = false, Message = ex.Message,
                    Status = await BuildStatusAsync(CancellationToken.None).ConfigureAwait(false)
                };
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task<GuardResponse> HandleDeactivateAsync(GuardRequest request, CancellationToken token)
    {
        await _gate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            string reason = string.IsNullOrWhiteSpace(request.Reason) ? "client-request" : request.Reason!;
            await DeactivateCoreAsync(reason, CancellationToken.None).ConfigureAwait(false);
            return new GuardResponse
            {
                Id = request.Id,
                Ok = true,
                Message = "Environment stopped. Host internet and LAN are unaffected. Tunnel stopped and isolation removed.",
                Status = await BuildStatusAsync(CancellationToken.None).ConfigureAwait(false)
            };
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task MonitorAsync(CancellationToken token)
    {
        await _gate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            if (_phase == "Active")
            {
                DateTime now = DateTime.UtcNow;

                if (now - _lastOwnerCheckUtc >= TimeSpan.FromSeconds(1))
                {
                    _lastOwnerCheckUtc = now;
                    bool alive = _ownerStartUtc != null &&
                                 OwnerProcess.IsAlive(_ownerPid, _ownerStartUtc) &&
                                 OwnerHeartbeat.IsFreshFor(_ownerPid, _ownerStartUtc.Value, TimeSpan.FromSeconds(20));
                    if (!alive)
                    {
                        await DeactivateCoreAsync("owner-lost", CancellationToken.None).ConfigureAwait(false);
                        return;
                    }
                }

                if (_settings == null || _vpn == null)
                {
                    await DeactivateCoreAsync("state-missing", CancellationToken.None).ConfigureAwait(false);
                    return;
                }

                if (now - _lastTunnelCheckUtc >= TimeSpan.FromMilliseconds(500))
                {
                    _lastTunnelCheckUtc = now;
                    string serviceStatus = await _vpn.GetServiceStatusAsync().ConfigureAwait(false);
                    bool adapter = _vpn.IsAdapterUp();
                    ulong luid = (serviceStatus == "Running" && adapter)
                        ? WfpIsolation.TryGetInterfaceLuid(_settings.TunnelInterface) : 0UL;
                    if (serviceStatus != "Running" || !adapter || luid == 0 || luid != (ulong)_tunnelLuid)
                    {
                        // One service/adapter/LUID query can fail transiently (SCM busy, WFP/COM
                        // hiccup, interface re-enumeration). Re-check shortly before tearing a
                        // healthy session down and killing Roblox.
                        AppLogger.Warn("Guard: tunnel check failed (service=" + serviceStatus +
                                       ", adapter=" + adapter + ", luid=" + luid +
                                       "); rechecking before teardown.");
                        await Task.Delay(700).ConfigureAwait(false);
                        serviceStatus = await _vpn.GetServiceStatusAsync().ConfigureAwait(false);
                        adapter = _vpn.IsAdapterUp();
                        if (serviceStatus != "Running" || !adapter)
                        {
                            await DeactivateCoreAsync("tunnel-down", CancellationToken.None).ConfigureAwait(false);
                            return;
                        }
                        luid = WfpIsolation.TryGetInterfaceLuid(_settings.TunnelInterface);
                        if (luid == 0 || luid != (ulong)_tunnelLuid)
                        {
                            await DeactivateCoreAsync("tunnel-interface-changed", CancellationToken.None).ConfigureAwait(false);
                            return;
                        }
                        AppLogger.Info("Guard: tunnel check recovered on recheck.");
                    }
                }

                if (now - _lastHandshakeCheckUtc >= TimeSpan.FromSeconds(3))
                {
                    _lastHandshakeCheckUtc = now;
                    long handshake = await _vpn.GetHandshakeUnixAsync().ConfigureAwait(false);
                    long age = handshake > 0 ? DateTimeOffset.UtcNow.ToUnixTimeSeconds() - handshake : long.MaxValue;
                    if (age < 0 || age > 180)
                    {
                        // wg.exe queries can return nothing transiently. Require a few consecutive
                        // stale samples (~9 seconds) before declaring the tunnel dead.
                        _handshakeFailures++;
                        AppLogger.Warn("Guard: handshake check failed (age=" +
                                       (handshake > 0 ? age.ToString() : "none") +
                                       ", consecutive=" + _handshakeFailures + ").");
                        if (_handshakeFailures >= 3)
                        {
                            await DeactivateCoreAsync("handshake-stale", CancellationToken.None).ConfigureAwait(false);
                            return;
                        }
                    }
                    else
                    {
                        _handshakeFailures = 0;
                    }
                }

                if (now - _lastIsolationCheckUtc >= TimeSpan.FromSeconds(5))
                {
                    _lastIsolationCheckUtc = now;
                    bool applied = false;
                    try { applied = _wfp != null && _wfp.IsApplied(includeDns: true); } catch { }
                    if (!applied)
                    {
                        AppLogger.Warn("Guard: isolation check failed; rechecking before teardown.");
                        await Task.Delay(800).ConfigureAwait(false);
                        try { applied = _wfp != null && _wfp.IsApplied(includeDns: true); } catch { }
                        if (!applied)
                        {
                            await DeactivateCoreAsync("isolation-missing", CancellationToken.None).ConfigureAwait(false);
                            return;
                        }
                        AppLogger.Info("Guard: isolation check recovered on recheck.");
                    }
                    var icmpCheck = IcmpEchoBlocker.AreBlocked();
                    if (!icmpCheck.Ok)
                    {
                        // A single COM/firewall lookup can fail transiently (e.g. the firewall
                        // service is busy). Never tear down a healthy protected session and kill
                        // Roblox because of one negative sample: log the exact reason, recheck
                        // after a short delay, and deactivate only when the rule is still wrong.
                        AppLogger.Warn("Guard: ICMP echo rule check failed (" + icmpCheck.Message + "); rechecking before teardown.");
                        await Task.Delay(1500).ConfigureAwait(false);
                        icmpCheck = IcmpEchoBlocker.AreBlocked();
                        if (!icmpCheck.Ok)
                        {
                            AppLogger.Warn("Guard: ICMP echo rule verification failed after recheck: " + icmpCheck.Message);
                            await DeactivateCoreAsync("icmp-echo-unblocked", CancellationToken.None).ConfigureAwait(false);
                            return;
                        }
                        AppLogger.Info("Guard: ICMP echo rule check recovered on recheck.");
                    }
                    _isolationApplied = true;
                }

                if (now - _lastProbeUtc >= TimeSpan.FromSeconds(2))
                {
                    _lastProbeUtc = now;
                    using var probeCts = CancellationTokenSource.CreateLinkedTokenSource(token);
                    probeCts.CancelAfter(TimeSpan.FromSeconds(2));
                    VpnProbe probe;
                    try
                    {
                        probe = await _vpn.ProbeAsync(probeCts.Token).ConfigureAwait(false);
                    }
                    catch (Exception ex)
                    {
                        probe = new VpnProbe(false, null, null, null, null, ex.Message);
                    }

                    if (probe.Ok)
                    {
                        _probeFailures = 0;
                        _lastVpn = new VpnSnapshot
                        {
                            ServiceStatus = "Running",
                            AdapterUp = true,
                            HandshakeFresh = true,
                            ProbeOk = true,
                            EgressIp = probe.Ip,
                            Warp = probe.Warp,
                            Colo = probe.Colo,
                            Location = probe.Location,
                            Message = probe.Message
                        };
                    }
                    else
                    {
                        _probeFailures++;
                        _lastVpn = new VpnSnapshot
                        {
                            ServiceStatus = "Running",
                            AdapterUp = true,
                            ProbeOk = false,
                            Message = probe.Message
                        };
                        // Egress-probe failures are only one signal. While Roblox downloads its
                        // own update through the tunnel (the blue Roblox updater window) a 2s
                        // HTTP probe to Cloudflare can time out many times in a row even though
                        // WireGuard is healthy. The per-account WFP isolation stays fail-closed
                        // (tunnel interface only), so probe failures alone must never kill the
                        // session and the running Roblox updater. Only deactivate when the
                        // tunnel itself is unhealthy; tunnel/handshake checks also run
                        // independently every 0.5s / 3s and tear down on their own.
                        if (_probeFailures >= 6)
                        {
                            bool tunnelHealthy = false;
                            try
                            {
                                string svc = await _vpn.GetServiceStatusAsync().ConfigureAwait(false);
                                bool up = _vpn.IsAdapterUp();
                                long hs = await _vpn.GetHandshakeUnixAsync().ConfigureAwait(false);
                                long hsAge = hs > 0
                                    ? DateTimeOffset.UtcNow.ToUnixTimeSeconds() - hs
                                    : long.MaxValue;
                                tunnelHealthy = svc == "Running" && up && hsAge >= 0 && hsAge <= 180;
                            }
                            catch { }

                            if (!tunnelHealthy)
                            {
                                await DeactivateCoreAsync("vpn-unhealthy", CancellationToken.None).ConfigureAwait(false);
                                return;
                            }

                            if (_probeFailures % 6 == 0)
                                AppLogger.Warn("Guard: egress probe failing (" + _probeFailures +
                                               " consecutive) but the WireGuard tunnel is healthy; keeping the session and retrying.");
                        }
                    }
                }
            }
            else if (_phase == "Idle")
            {
                if (DateTime.UtcNow - _lastIdleSweepUtc >= TimeSpan.FromSeconds(10))
                {
                    _lastIdleSweepUtc = DateTime.UtcNow;
                    await IdleSweepAsync(token).ConfigureAwait(false);
                }
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task IdleSweepAsync(CancellationToken token)
    {
        try
        {
            if (_settings == null)
            {
                try { _settings = AppSettings.Load(); } catch { }
            }

            bool envClear = false;
            if (_settings != null)
            {
                // While idle, nothing owned by the environment account may keep running:
                // repeated sweeps also catch a process spawned just after a kill pass. Any
                // image owned by RobloxEnv is swept, not just the known Roblox names.
                if (await EnvironmentAccount.IsEnabledAsync(_settings, token).ConfigureAwait(false))
                    await EnvironmentAccount.SetEnabledAsync(_settings, false, token).ConfigureAwait(false);
                envClear = EnvironmentProcessManager.SweepAllEnvironmentProcesses(_settings, TimeSpan.FromSeconds(2));

                if (_autoStartCleanNeeded &&
                    DateTime.UtcNow - _lastAutoStartCleanUtc > TimeSpan.FromSeconds(30))
                {
                    _lastAutoStartCleanUtc = DateTime.UtcNow;
                    var cleaned = SetupService.RemoveRobloxAutoStart(_settings);
                    if (cleaned.Ok)
                    {
                        _autoStartCleanNeeded = false;
                        if (cleaned.Message.StartsWith("Removed", StringComparison.Ordinal))
                            AppLogger.Info("Guard: " + cleaned.Message);
                    }
                    else
                    {
                        AppLogger.Warn("Guard: " + cleaned.Message);
                    }
                }

                if (File.Exists(AppPaths.LegacyFirewallStateFile))
                    await LegacyCleanup.RestoreIfNeededAsync(_settings, token).ConfigureAwait(false);
            }
            else
            {
                AppLogger.Warn("Guard: idle sweep cannot verify RobloxEnv (settings unavailable); keeping protective filters.");
            }

            if (!envClear)
            {
                // Fail-closed: never remove protective filters while a RobloxEnv process may
                // still be alive (disabling the account does not terminate existing processes).
                AppLogger.Warn("Guard: FAIL-CLOSED: idle sweep kept WFP/ICMP protections because RobloxEnv is not confirmed empty.");
                return;
            }

            try
            {
                using var wfp = new WfpIsolation();
                if (wfp.CountInstalled() > 0)
                {
                    wfp.RemoveAll();
                    AppLogger.Warn("Guard: removed stale WFP filters while idle.");
                }
            }
            catch (Exception ex)
            {
                AppLogger.Warn("Guard: idle WFP sweep failed: " + ex.Message);
            }

            var icmp = IcmpEchoBlocker.Remove();
            if (!icmp.Ok) AppLogger.Warn("Guard: " + icmp.Message);

            string tunnelService = _settings?.TunnelService ?? "WireGuardTunnel$RobloxVPN";
            if (ServiceRunning(tunnelService))
            {
                await WindowsServiceHelper.StopIfRunningAsync(tunnelService, token).ConfigureAwait(false);
                AppLogger.Warn("Guard: stopped stale tunnel while idle.");
            }
            await WindowsServiceHelper.SetManualAsync(tunnelService, token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            AppLogger.Warn("Guard: idle sweep failed: " + ex.Message);
        }
    }

    private async Task DeactivateCoreAsync(string reason, CancellationToken ct)
    {
        _phase = "Stopping";
        WriteSessionState();
        AppLogger.Info("Guard: stopping session (" + reason + ").");

        // Order matters: disable the environment account first so nothing can log on into it,
        // then sweep its processes until none remain, and only then remove isolation/tunnel.
        // The host was never blocked, so it stays online throughout.
        try
        {
            if (_settings != null)
            {
                var disabled = await EnvironmentAccount.SetEnabledAsync(_settings, false, CancellationToken.None)
                    .ConfigureAwait(false);
                if (!disabled.Ok) AppLogger.Warn("Guard: " + disabled.Message);
            }
        }
        catch (Exception ex)
        {
            AppLogger.Warn("Guard: disabling environment account failed: " + ex.Message);
        }

        bool envClear = false;
        try
        {
            if (_settings != null)
                envClear = EnvironmentProcessManager.SweepAllEnvironmentProcesses(_settings, TimeSpan.FromSeconds(10));
            else
                AppLogger.Warn("Guard: teardown cannot verify RobloxEnv (settings unavailable); keeping protections.");
        }
        catch (Exception ex)
        {
            AppLogger.Warn("Guard: stopping environment processes failed: " + ex.Message);
            envClear = false;
        }

        ulong previousLuid = (ulong)_tunnelLuid;
        if (envClear)
        {
            try
            {
                _wfp?.RemoveAll();
            }
            catch (Exception ex)
            {
                AppLogger.Warn("Guard: WFP removal failed: " + ex.Message);
            }
            finally
            {
                try { _wfp?.Dispose(); } catch { }
                _wfp = null;
            }
            var icmpRemoved = IcmpEchoBlocker.Remove();
            if (!icmpRemoved.Ok) AppLogger.Warn("Guard: " + icmpRemoved.Message);
        }
        else
        {
            // FAIL-CLOSED: at least one RobloxEnv process is still alive (or settings are
            // unavailable). Persistent WFP filters and ICMP rules must stay in place. Disposing
            // the engine handle does not delete persistent filters. The tunnel is left running
            // so host DNS through the tunnel keeps working; the idle sweep finishes cleanup.
            try { _wfp?.Dispose(); } catch { }
            _wfp = null;
            AppLogger.Error("Guard: FAIL-CLOSED: RobloxEnv is not confirmed empty; WFP/ICMP protections were NOT removed.");
        }
        _isolationApplied = false;
        _tunnelLuid = 0;

        string tunnelService = _settings?.TunnelService ?? "WireGuardTunnel$RobloxVPN";
        if (envClear)
        {
            try
            {
                await WindowsServiceHelper.StopIfRunningAsync(tunnelService, CancellationToken.None).ConfigureAwait(false);
                await WindowsServiceHelper.SetManualAsync(tunnelService, CancellationToken.None).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                AppLogger.Warn("Guard: stopping tunnel failed: " + ex.Message);
            }
        }

        try
        {
            await WindowsServiceHelper.SetManualAsync("WireGuardManager", CancellationToken.None).ConfigureAwait(false);
        }
        catch { }

        // Final sweep after the tunnel is stopped: catches any environment process spawned
        // while the teardown was in progress (for example a Roblox updater/bootstrapper).
        if (envClear)
        {
            try
            {
                if (_settings != null &&
                    !EnvironmentProcessManager.SweepAllEnvironmentProcesses(_settings, TimeSpan.FromSeconds(3)))
                {
                    envClear = false;
                    AppLogger.Error("Guard: a RobloxEnv process appeared during teardown; re-applying fail-closed isolation.");
                    if (previousLuid != 0)
                    {
                        try
                        {
                            using var wfp = new WfpIsolation();
                            wfp.Apply(_settings, previousLuid, includeDns: true);
                        }
                        catch (Exception ex)
                        {
                            AppLogger.Error("Guard: CRITICAL: could not re-apply WFP isolation after late process: " + ex.Message);
                        }
                    }
                    var icmpAgain = IcmpEchoBlocker.EnsureBlocked();
                    if (!icmpAgain.Ok) AppLogger.Error("Guard: CRITICAL: " + icmpAgain.Message);
                }
            }
            catch (Exception ex)
            {
                AppLogger.Warn("Guard: final environment sweep failed: " + ex.Message);
            }
        }

        try { if (File.Exists(GuardPaths.SessionFile)) File.Delete(GuardPaths.SessionFile); } catch { }
        OwnerHeartbeat.DeleteAll();

        _phase = "Idle";
        _ownerPid = 0;
        _ownerStartUtc = null;
        _activeSinceUtc = null;
        _lastVpn = null;
        _probeFailures = 0;
        _lastCleanupReason = envClear ? reason : reason + " [filters retained: environment not empty]";
        // Roblox may have re-added its auto-start entry while the session was active. The
        // idle sweep removes it once the profile hive has been unloaded.
        _autoStartCleanNeeded = true;
        AppLogger.Info(envClear
            ? "Guard: session stopped; protective filters removed after confirming RobloxEnv is empty."
            : "Guard: session stopped with FAIL-CLOSED filters retained; idle sweep will finish cleanup.");
    }

    private async Task<GuardStatus> BuildStatusAsync(CancellationToken token)
    {
        bool ownerAlive = false;
        bool heartbeatFresh = false;
        if (_ownerPid > 0 && _ownerStartUtc != null)
        {
            ownerAlive = OwnerProcess.IsAlive(_ownerPid, _ownerStartUtc);
            heartbeatFresh = OwnerHeartbeat.IsFreshFor(_ownerPid, _ownerStartUtc.Value, TimeSpan.FromSeconds(20));
        }

        var status = new GuardStatus
        {
            Phase = _phase,
            OwnerPid = _ownerPid > 0 ? _ownerPid : null,
            OwnerAlive = ownerAlive,
            HeartbeatFresh = heartbeatFresh,
            TunnelLuid = _tunnelLuid,
            ActiveSinceUtc = _activeSinceUtc,
            LastError = _lastError,
            LastCleanupReason = _lastCleanupReason,
            Provider = _settings?.VpnProvider
        };

        if (_phase == "Active" && _wfp != null)
        {
            try
            {
                status.FilterCount = _wfp.CountInstalled();
                status.IsolationApplied = _wfp.IsApplied(includeDns: true);
                _isolationApplied = status.IsolationApplied;
            }
            catch
            {
                status.IsolationApplied = false;
            }
        }

        if (_settings != null)
        {
            try
            {
                var vpn = _vpn ?? new VpnManager(_settings);
                var snapshot = await vpn.GetSnapshotAsync(false, token).ConfigureAwait(false);
                status.TunnelServiceRunning = snapshot.ServiceStatus == "Running";
                status.AdapterUp = snapshot.AdapterUp;
                status.HandshakeFresh = snapshot.HandshakeFresh;
                status.TunnelUp = snapshot.TunnelUp;
            }
            catch
            {
                // Keep the status readable if the service cannot be queried.
            }
        }

        if (_lastVpn != null)
        {
            status.EgressIp = _lastVpn.EgressIp;
            status.Country = _lastVpn.Location;
            status.VpnMessage = _lastVpn.Message;
            status.VpnVerified = _lastVpn.ProbeOk;
        }

        return status;
    }

    private void WriteSessionState()
    {
        try
        {
            if (_phase == "Idle")
            {
                if (File.Exists(GuardPaths.SessionFile)) File.Delete(GuardPaths.SessionFile);
                return;
            }

            GuardJson.WriteAtomic(GuardPaths.SessionFile, new GuardSessionState
            {
                Phase = _phase,
                OwnerPid = _ownerPid,
                OwnerStartUtc = _ownerStartUtc,
                StartedUtc = _activeSinceUtc ?? DateTime.UtcNow,
                StartedBy = "guard",
                TunnelLuid = _tunnelLuid,
                IsolationApplied = _isolationApplied,
                Reason = _lastCleanupReason
            });
        }
        catch (Exception ex)
        {
            AppLogger.Warn("Guard: could not write session state: " + ex.Message);
        }
    }

    private static bool ServiceRunning(string serviceName)
    {
        try
        {
            using var sc = new ServiceController(serviceName);
            sc.Refresh();
            return sc.Status == ServiceControllerStatus.Running;
        }
        catch
        {
            return false;
        }
    }

    private static void TryDelete(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); } catch { }
    }
}
