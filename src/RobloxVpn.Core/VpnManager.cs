using System.Diagnostics;
using System.Net;
using System.Net.Http;
using System.Net.NetworkInformation;
using System.ServiceProcess;
using System.Text;

namespace RobloxVpn.Core;

public sealed record VpnProbe(bool Ok, string? Ip, bool? Warp, string? Colo, string? Location, string Message);

public sealed class VpnSnapshot
{
    public string ServiceStatus { get; set; } = "Unknown";
    public bool AdapterUp { get; set; }
    public long HandshakeUnix { get; set; }
    public int? HandshakeAgeSeconds { get; set; }
    public bool HandshakeFresh { get; set; }
    public bool ProbeOk { get; set; }
    public string? EgressIp { get; set; }
    public bool? Warp { get; set; }
    public string? Colo { get; set; }
    public string? Location { get; set; }
    public string? Message { get; set; }
    public bool TunnelUp => ServiceStatus == "Running" && AdapterUp && HandshakeFresh;
    public bool Ready => TunnelUp && ProbeOk;
}

public sealed record VpnReadyResult(bool Ok, string Message, VpnSnapshot? Snapshot);

public sealed class VpnManager
{
    private readonly AppSettings _settings;
    private readonly HttpClient _http;
    private bool _wireGuardExeVerified;

    public VpnManager(AppSettings settings)
    {
        _settings = settings;
        var handler = new SocketsHttpHandler
        {
            UseProxy = false,
            ConnectTimeout = TimeSpan.FromSeconds(8),
            PooledConnectionLifetime = TimeSpan.FromMinutes(2)
        };
        _http = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(12) };
        _http.DefaultRequestHeaders.UserAgent.ParseAdd("RobloxVPN-Verifier/1.0");
    }

    public string ServiceName => _settings.TunnelService;

    /// <summary>
    /// The guard service runs as LocalSystem and executes wg.exe. Only run a binary that is
    /// validly Authenticode-signed by WireGuard LLC, even if settings.json was tampered with.
    /// </summary>
    private bool EnsureTrustedWireGuardExecutable()
    {
        if (_wireGuardExeVerified) return true;
        if (!File.Exists(_settings.WgExe))
        {
            AppLogger.Error("VPN: wg.exe not found: " + _settings.WgExe);
            return false;
        }
        if (!AuthenticodeVerifier.IsValidlySignedBy(_settings.WgExe, "WireGuard LLC"))
        {
            AppLogger.Error("VPN: refusing to run wg.exe because it is not validly signed by WireGuard LLC: " + _settings.WgExe);
            return false;
        }
        _wireGuardExeVerified = true;
        return true;
    }

    public async Task<string> GetServiceStatusAsync()
    {
        try
        {
            using var sc = new ServiceController(_settings.TunnelService);
            await Task.CompletedTask;
            return sc.Status.ToString();
        }
        catch (InvalidOperationException)
        {
            return "NotInstalled";
        }
        catch
        {
            return "Unknown";
        }
    }

    public async Task<bool> SetStartupTypeAsync(bool automatic)
    {
        // RobloxVPN never lets the tunnel start implicitly at boot. The guard/launcher is the
        // only component that starts it, and only as part of an explicit protected session.
        string sc = Path.Combine(Environment.SystemDirectory, "sc.exe");
        if (!File.Exists(sc))
            sc = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "sc.exe");
        var result = await RunExeAsync(sc, new[]
        {
            "config", _settings.TunnelService, "start=", automatic ? "demand" : "demand"
        }, 20000).ConfigureAwait(false);
        if (result.ExitCode != 0)
            AppLogger.Warn($"sc config {_settings.TunnelService} failed: {result.Output}");
        return result.ExitCode == 0;
    }

    public async Task StartTunnelAsync(CancellationToken ct = default)
    {
        using var sc = new ServiceController(_settings.TunnelService);
        if (sc.Status == ServiceControllerStatus.Running) return;
        try
        {
            if (sc.Status == ServiceControllerStatus.Stopped || sc.Status == ServiceControllerStatus.Paused)
                sc.Start();
            await WaitForStatusAsync(sc, ServiceControllerStatus.Running, TimeSpan.FromSeconds(25), ct)
                .ConfigureAwait(false);
        }
        catch (InvalidOperationException)
        {
            throw new InvalidOperationException(
                $"VPN tunnel service '{_settings.TunnelService}' is not installed. Run the installer first.");
        }
    }

    public async Task StopTunnelAsync(CancellationToken ct = default)
    {
        try
        {
            using var sc = new ServiceController(_settings.TunnelService);
            if (sc.Status == ServiceControllerStatus.Stopped) return;
            sc.Stop();
            await WaitForStatusAsync(sc, ServiceControllerStatus.Stopped, TimeSpan.FromSeconds(20), ct)
                .ConfigureAwait(false);
        }
        catch (InvalidOperationException)
        {
            // Not installed is fine when stopping.
        }
    }

    private static async Task WaitForStatusAsync(ServiceController sc, ServiceControllerStatus wanted,
        TimeSpan timeout, CancellationToken ct)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            ct.ThrowIfCancellationRequested();
            sc.Refresh();
            if (sc.Status == wanted) return;
            await Task.Delay(350, ct).ConfigureAwait(false);
        }
        sc.Refresh();
        throw new System.TimeoutException($"Service '{sc.ServiceName}' did not reach {wanted} (current: {sc.Status}).");
    }

    public async Task<long> GetHandshakeUnixAsync()
    {
        if (!EnsureTrustedWireGuardExecutable()) return 0;
        var result = await RunExeAsync(_settings.WgExe, new[]
        {
            "show", _settings.TunnelName, "latest-handshakes"
        }, 10000).ConfigureAwait(false);
        if (result.ExitCode != 0) return 0;
        foreach (var raw in result.Output.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
        {
            var parts = raw.Split('\t', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length >= 2 && long.TryParse(parts[^1], out long ts) && ts > 0) return ts;
        }
        return 0;
    }

    public bool IsAdapterUp()
    {
        try
        {
            return NetworkInterface.GetAllNetworkInterfaces().Any(n =>
                string.Equals(n.Name, _settings.TunnelInterface, StringComparison.OrdinalIgnoreCase) &&
                n.OperationalStatus == OperationalStatus.Up);
        }
        catch
        {
            return false;
        }
    }

    public async Task<VpnProbe> ProbeAsync(CancellationToken ct = default)
    {
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get,
                "https://www.cloudflare.com/cdn-cgi/trace");
            using var response = await _http.SendAsync(request, ct).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
                return new VpnProbe(false, null, null, null, null,
                    $"Connectivity probe returned HTTP {(int)response.StatusCode}.");
            var text = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            var fields = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var line in text.Split('\n', StringSplitOptions.RemoveEmptyEntries))
            {
                int eq = line.IndexOf('=');
                if (eq > 0) fields[line[..eq].Trim()] = line[(eq + 1)..].Trim();
            }
            fields.TryGetValue("ip", out var ip);
            fields.TryGetValue("colo", out var colo);
            fields.TryGetValue("loc", out var loc);
            bool? warp = null;
            if (fields.TryGetValue("warp", out var warpText)) warp = warpText.StartsWith("on", StringComparison.OrdinalIgnoreCase);

            if (_settings.RequireWarpTrace && warp != true)
            {
                return new VpnProbe(false, ip, warp, colo, loc,
                    "Egress is reachable but Cloudflare WARP is not active (trace warp is not 'on').");
            }

            if (_settings.ForbiddenEgressCountries.Count > 0)
            {
                if (string.IsNullOrWhiteSpace(loc))
                {
                    return new VpnProbe(false, ip, warp, colo, loc,
                        "Could not determine the egress country; the VPN is not considered verified.");
                }

                if (_settings.IsEgressCountryForbidden(loc))
                {
                    return new VpnProbe(false, ip, warp, colo, loc,
                        $"Egress country '{loc}' is blocked by policy: the VPN must exit outside the Gulf.");
                }
            }

            return new VpnProbe(true, ip, warp, colo, loc, "VPN egress verified.");
        }
        catch (Exception ex)
        {
            return new VpnProbe(false, null, null, null, null, ex is TaskCanceledException
                ? "VPN egress probe timed out."
                : $"VPN egress probe failed: {ex.Message}");
        }
    }

    public async Task<VpnSnapshot> GetSnapshotAsync(bool probe, CancellationToken ct = default)
    {
        var snap = new VpnSnapshot
        {
            ServiceStatus = await GetServiceStatusAsync().ConfigureAwait(false),
            AdapterUp = IsAdapterUp()
        };

        long hs = await GetHandshakeUnixAsync().ConfigureAwait(false);
        snap.HandshakeUnix = hs;
        if (hs > 0)
        {
            var age = DateTimeOffset.UtcNow.ToUnixTimeSeconds() - hs;
            snap.HandshakeAgeSeconds = (int)Math.Max(0, age);
            snap.HandshakeFresh = age >= 0 && age < 180;
        }

        if (probe)
        {
            var p = await ProbeAsync(ct).ConfigureAwait(false);
            snap.ProbeOk = p.Ok;
            snap.EgressIp = p.Ip;
            snap.Warp = p.Warp;
            snap.Colo = p.Colo;
            snap.Location = p.Location;
            snap.Message = p.Message;
        }

        return snap;
    }

    /// <summary>
    /// Arms nothing itself. Caller must already have applied the kill switch.
    /// Starts the tunnel (or restarts it once if its handshake is stale) and verifies
    /// both the WireGuard handshake and real egress through the VPN before returning success.
    /// </summary>
    public async Task<VpnReadyResult> EnsureReadyAsync(CancellationToken ct = default)
    {
        if (!EnsureTrustedWireGuardExecutable())
            return new VpnReadyResult(false,
                "The WireGuard command-line tool (wg.exe) is missing or is not validly signed by WireGuard LLC.",
                await GetSnapshotAsync(false, ct).ConfigureAwait(false));

        // Read the config once so a dead primary endpoint can fall back to the alternative
        // IP:port endpoints stored in the peer comments (the provider's backup servers). The
        // working endpoint is persisted so the next session fails over less often.
        string configPath = AppPaths.WireGuardConfigFile;
        VpnImportResult? normalized = null;
        var candidates = new List<string>();
        try
        {
            if (File.Exists(configPath))
            {
                string configText = File.ReadAllText(configPath);
                var parsed = VpnConfigHelper.Normalize(configText);
                if (parsed.Ok)
                {
                    normalized = parsed;
                    candidates = parsed.Endpoints
                        .Distinct(StringComparer.OrdinalIgnoreCase).Take(4).ToList();
                }
            }
        }
        catch (Exception ex)
        {
            AppLogger.Warn("VPN: could not read endpoint alternatives: " + ex.Message);
        }

        string lastMessage = "";
        for (int attempt = 0; attempt < 2; attempt++)
        {
            try
            {
                await SetStartupTypeAsync(false).ConfigureAwait(false);
                await StartTunnelAsync(ct).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                lastMessage = ex.Message;
                AppLogger.Error("VPN start failed: " + ex.Message);
                return new VpnReadyResult(false, lastMessage, await GetSnapshotAsync(false, ct).ConfigureAwait(false));
            }

            var timeout = attempt == 0 ? TimeSpan.FromSeconds(18) : TimeSpan.FromSeconds(25);
            var ready = await WaitForReadyAsync(timeout, ct).ConfigureAwait(false);
            if (ready.Ok)
                return new VpnReadyResult(true, ready.Message, ready.Snapshot);
            if (!string.IsNullOrEmpty(ready.Message)) lastMessage = ready.Message;

            if (attempt == 0)
            {
                AppLogger.Warn("VPN not ready after first wait; restarting tunnel once.");
                try { await StopTunnelAsync(ct).ConfigureAwait(false); }
                catch { /* continue to restart attempt */ }
                await Task.Delay(1500, ct).ConfigureAwait(false);
            }
        }

        // The primary endpoint failed. Try each alternative endpoint from the config comments,
        // restarting the tunnel with that endpoint and persisting the first one that verifies.
        if (normalized != null && normalized.Ok && candidates.Count > 1)
        {
            string primary = normalized.PrimaryEndpoint ?? candidates[0];
            foreach (string candidate in candidates)
            {
                if (string.Equals(candidate, primary, StringComparison.OrdinalIgnoreCase)) continue;
                ct.ThrowIfCancellationRequested();
                AppLogger.Warn("VPN: primary endpoint failed; trying an alternative endpoint.");
                try
                {
                    await StopTunnelAsync(ct).ConfigureAwait(false);
                    string updated = VpnConfigHelper.WithEndpointKeepingAlternatives(
                        normalized.Normalized, candidate, candidates);
                    SecureFileSystem.WriteAllTextAtomic(configPath, updated, new UTF8Encoding(false));
                    await StartTunnelAsync(ct).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    lastMessage = ex.Message;
                    AppLogger.Warn("VPN: alternative endpoint could not be started: " + ex.Message);
                    try { await StopTunnelAsync(ct).ConfigureAwait(false); } catch { }
                    continue;
                }

                var altReady = await WaitForReadyAsync(TimeSpan.FromSeconds(22), ct).ConfigureAwait(false);
                if (altReady.Ok)
                {
                    AppLogger.Info("VPN: alternative endpoint verified and saved as the active endpoint.");
                    return new VpnReadyResult(true, altReady.Message, altReady.Snapshot);
                }
                if (!string.IsNullOrEmpty(altReady.Message)) lastMessage = altReady.Message;
                try { await StopTunnelAsync(ct).ConfigureAwait(false); } catch { }
            }

            // Nothing worked: restore the original primary endpoint (keeping the normalized
            // DNS fallback and the alternatives comment) instead of leaving a failed one active.
            try
            {
                string restored = VpnConfigHelper.WithEndpointKeepingAlternatives(
                    normalized.Normalized, primary, candidates);
                SecureFileSystem.WriteAllTextAtomic(configPath, restored, new UTF8Encoding(false));
            }
            catch (Exception ex)
            {
                AppLogger.Warn("VPN: could not restore the original endpoint after fallback attempts: " + ex.Message);
            }
        }

        var final = await GetSnapshotAsync(true, ct).ConfigureAwait(false);
        lastMessage = string.IsNullOrEmpty(lastMessage) ? "VPN tunnel did not become ready." : lastMessage;
        return new VpnReadyResult(false, lastMessage, final);
    }

    private async Task<(bool Ok, string Message, VpnSnapshot? Snapshot)> WaitForReadyAsync(
        TimeSpan timeout, CancellationToken ct)
    {
        string lastMessage = "";
        var deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            ct.ThrowIfCancellationRequested();
            await Task.Delay(1000, ct).ConfigureAwait(false);
            long hs = await GetHandshakeUnixAsync().ConfigureAwait(false);
            bool fresh = hs > 0 && DateTimeOffset.UtcNow.ToUnixTimeSeconds() - hs < 180;
            if (!fresh || !IsAdapterUp()) continue;

            var probe = await ProbeAsync(ct).ConfigureAwait(false);
            if (probe.Ok)
            {
                var snap = await GetSnapshotAsync(false, ct).ConfigureAwait(false);
                snap.ProbeOk = true;
                snap.EgressIp = probe.Ip;
                snap.Warp = probe.Warp;
                snap.Colo = probe.Colo;
                snap.Location = probe.Location;
                snap.Message = probe.Message;
                return (true, probe.Message, snap);
            }
            lastMessage = probe.Message;
        }
        return (false, lastMessage, null);
    }

    private static async Task<(int ExitCode, string Output)> RunExeAsync(string exe, IEnumerable<string> args, int timeoutMs)
    {
        if (!File.Exists(exe)) return (127, $"Missing executable: {exe}");
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = exe, UseShellExecute = false, CreateNoWindow = true,
                RedirectStandardOutput = true, RedirectStandardError = true
            };
            foreach (var arg in args) psi.ArgumentList.Add(arg);
            using var process = Process.Start(psi);
            if (process == null) return (1, "Failed to start process.");
            var stdout = process.StandardOutput.ReadToEndAsync();
            var stderr = process.StandardError.ReadToEndAsync();
            using var cts = new CancellationTokenSource(timeoutMs);
            try
            {
                await process.WaitForExitAsync(cts.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                try { process.Kill(true); } catch { }
                return (124, "Process timed out.");
            }
            return (process.ExitCode, (await stdout.ConfigureAwait(false)) + (await stderr.ConfigureAwait(false)));
        }
        catch (Exception ex)
        {
            return (1, ex.Message);
        }
    }
}
