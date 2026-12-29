using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace RobloxVpn.Core;

public static class GuardPaths
{
    public const string ServiceName = "RobloxVpnGuard";
    public static string IpcDir => Path.Combine(AppPaths.StateDir, "ipc");
    public static string SessionFile => AppPaths.SessionStateFile;
    /// <summary>Legacy single heartbeat file (pre per-owner heartbeats); removed during cleanup.</summary>
    public static string LegacyHeartbeatFile => Path.Combine(AppPaths.StateDir, "owner-heartbeat.json");
    /// <summary>Each potential owner writes its own heartbeat so an idle launcher cannot overwrite a CLI session's heartbeat.</summary>
    public static string HeartbeatFile(int pid) => Path.Combine(AppPaths.StateDir, $"owner-{pid}.heartbeat.json");
    public static string RequestFile(string id) => Path.Combine(IpcDir, id + ".req.json");
    public static string ResponseFile(string id) => Path.Combine(IpcDir, id + ".rsp.json");
}

public static class GuardJson
{
    public static readonly JsonSerializerOptions Options = new()
    {
        PropertyNameCaseInsensitive = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    public static void WriteAtomic<T>(string path, T value)
    {
        SecureFileSystem.WriteAllTextAtomic(path, JsonSerializer.Serialize(value, Options),
            new System.Text.UTF8Encoding(false), restrictAcl: false);
    }

    public static T? TryRead<T>(string path)
    {
        for (int attempt = 0; attempt < 5; attempt++)
        {
            try
            {
                if (!File.Exists(path)) return default;
                if (new FileInfo(path).Length > 64 * 1024) return default;
                using var stream = SecureFileSystem.OpenReadExact(path);
                using var reader = new StreamReader(stream, System.Text.Encoding.UTF8);
                return JsonSerializer.Deserialize<T>(reader.ReadToEnd(), Options);
            }
            catch (IOException)
            {
                Thread.Sleep(25);
            }
            catch (JsonException)
            {
                Thread.Sleep(25);
            }
        }
        return default;
    }
}

public sealed class GuardRequest
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Command { get; set; } = "status";
    public int OwnerPid { get; set; }
    public DateTime? OwnerStartUtc { get; set; }
    public string? Reason { get; set; }
    public string? Url { get; set; }
    public DateTime CreatedUtc { get; set; } = DateTime.UtcNow;
    public DateTime ExpiresUtc { get; set; } = DateTime.UtcNow.AddSeconds(60);
}

public sealed class GuardResponse
{
    public string Id { get; set; } = "";
    public bool Ok { get; set; }
    public string Message { get; set; } = "";
    public GuardStatus? Status { get; set; }
    public VpnSnapshot? Vpn { get; set; }
    public DateTime CompletedUtc { get; set; } = DateTime.UtcNow;
}

public sealed class GuardStatus
{
    public string Phase { get; set; } = "Idle";
    public bool IsolationApplied { get; set; }
    public bool TunnelServiceRunning { get; set; }
    public bool AdapterUp { get; set; }
    public bool HandshakeFresh { get; set; }
    public bool TunnelUp { get; set; }
    /// <summary>True when the guard's last egress probe through the tunnel passed.</summary>
    public bool VpnVerified { get; set; }
    public int? OwnerPid { get; set; }
    public bool OwnerAlive { get; set; }
    public bool HeartbeatFresh { get; set; }
    public long TunnelLuid { get; set; }
    public string? VpnMessage { get; set; }
    public string? EgressIp { get; set; }
    public string? Country { get; set; }
    public string? Provider { get; set; }
    public DateTime? ActiveSinceUtc { get; set; }
    public string? LastError { get; set; }
    public string? LastCleanupReason { get; set; }
    public int FilterCount { get; set; }
}

public sealed class GuardSessionState
{
    public string Phase { get; set; } = "Idle";
    public int OwnerPid { get; set; }
    public DateTime? OwnerStartUtc { get; set; }
    public DateTime StartedUtc { get; set; } = DateTime.UtcNow;
    public string? StartedBy { get; set; }
    public long TunnelLuid { get; set; }
    public bool IsolationApplied { get; set; }
    public string? Reason { get; set; }
}

/// <summary>Mutable heartbeat written by the launcher / session owner every two seconds.</summary>
public static class OwnerHeartbeat
{
    private sealed class Payload
    {
        public int Pid { get; set; }
        public DateTime StartUtc { get; set; }
        public DateTime UpdatedUtc { get; set; }
    }

    public static void Write(int pid, DateTime startUtc)
    {
        try
        {
            GuardJson.WriteAtomic(GuardPaths.HeartbeatFile(pid), new Payload
            {
                Pid = pid,
                StartUtc = startUtc,
                UpdatedUtc = DateTime.UtcNow
            });
        }
        catch
        {
            // The launcher must never crash because a heartbeat could not be written.
        }
    }

    private static bool TryGetFor(int pid, out DateTime startUtc, out DateTime updatedUtc)
    {
        startUtc = default;
        updatedUtc = default;
        var payload = GuardJson.TryRead<Payload>(GuardPaths.HeartbeatFile(pid));
        // Backwards compatibility for an already-running pre-per-owner launcher: only
        // fall back when this owner has no per-process heartbeat of its own.
        if (payload == null)
            payload = GuardJson.TryRead<Payload>(GuardPaths.LegacyHeartbeatFile);
        if (payload == null || payload.UpdatedUtc == default || payload.Pid != pid) return false;
        startUtc = payload.StartUtc;
        updatedUtc = payload.UpdatedUtc;
        return true;
    }

    public static bool IsFreshFor(int pid, DateTime startUtc, TimeSpan maxAge)
    {
        if (!TryGetFor(pid, out DateTime heartbeatStart, out DateTime updated)) return false;
        if (Math.Abs((heartbeatStart.ToUniversalTime() - startUtc.ToUniversalTime()).TotalSeconds) > 3) return false;
        return DateTime.UtcNow - updated.ToUniversalTime() <= maxAge;
    }

    public static void Delete(int pid)
    {
        try
        {
            string path = GuardPaths.HeartbeatFile(pid);
            if (File.Exists(path)) File.Delete(path);
        }
        catch { }
    }

    public static void DeleteAll()
    {
        try
        {
            if (!Directory.Exists(AppPaths.StateDir)) return;
            foreach (var file in Directory.GetFiles(AppPaths.StateDir, "owner-*.heartbeat.json"))
            {
                try { File.Delete(file); } catch { }
            }
            if (File.Exists(GuardPaths.LegacyHeartbeatFile)) File.Delete(GuardPaths.LegacyHeartbeatFile);
        }
        catch { }
    }
}

public static class OwnerProcess
{
    public static DateTime GetCurrentStartUtc()
    {
        try { return Process.GetCurrentProcess().StartTime.ToUniversalTime(); }
        catch { return DateTime.UtcNow; }
    }

    public static bool TryGetStartUtc(int pid, out DateTime startUtc)
    {
        startUtc = default;
        try
        {
            using var process = Process.GetProcessById(pid);
            startUtc = process.StartTime.ToUniversalTime();
            return true;
        }
        catch
        {
            return false;
        }
    }

    public static bool IsAlive(int pid, DateTime? expectedStartUtc)
    {
        if (pid <= 0) return false;
        if (!TryGetStartUtc(pid, out DateTime actual)) return false;
        if (expectedStartUtc is { } expected &&
            Math.Abs((actual - expected.ToUniversalTime()).TotalSeconds) > 3)
            return false;
        return true;
    }
}

public static class GuardClient
{
    public static async Task EnsureServiceRunningAsync(CancellationToken ct = default)
    {
        System.ServiceProcess.ServiceController? sc = null;
        try
        {
            sc = new System.ServiceProcess.ServiceController(GuardPaths.ServiceName);
            sc.Refresh();
            if (sc.Status == System.ServiceProcess.ServiceControllerStatus.Running) return;
            if (sc.Status is System.ServiceProcess.ServiceControllerStatus.Stopped)
                sc.Start();
            var deadline = DateTime.UtcNow.AddSeconds(20);
            while (DateTime.UtcNow < deadline)
            {
                ct.ThrowIfCancellationRequested();
                await Task.Delay(200, ct).ConfigureAwait(false);
                sc.Refresh();
                if (sc.Status == System.ServiceProcess.ServiceControllerStatus.Running) return;
            }
            throw new InvalidOperationException("The guard service did not reach Running.");
        }
        catch (InvalidOperationException)
        {
            throw new InvalidOperationException(
                $"The guard service '{GuardPaths.ServiceName}' is not installed. Run scripts\\Install-GuardService.ps1 as administrator.");
        }
        catch (System.ComponentModel.Win32Exception ex)
        {
            throw new InvalidOperationException("Could not start the guard service: " + ex.Message, ex);
        }
        finally
        {
            sc?.Dispose();
        }
    }

    public static async Task<GuardResponse> SendAsync(GuardRequest request, TimeSpan timeout,
        CancellationToken ct = default, bool ensureService = true)
    {
        if (ensureService)
        {
            await EnsureServiceRunningAsync(ct).ConfigureAwait(false);
        }
        else if (!IsServiceRunning())
        {
            return new GuardResponse
            {
                Id = request.Id, Ok = false, Message = "The guard service is not running."
            };
        }
        Directory.CreateDirectory(GuardPaths.IpcDir);
        string requestPath = GuardPaths.RequestFile(request.Id);
        string responsePath = GuardPaths.ResponseFile(request.Id);
        request.ExpiresUtc = DateTime.UtcNow.Add(timeout) - TimeSpan.FromSeconds(1);
        try
        {
            GuardJson.WriteAtomic(requestPath, request);
        }
        catch (Exception ex)
        {
            return new GuardResponse
            {
                Id = request.Id, Ok = false, Message = "Could not write the guard request: " + ex.Message
            };
        }

        var deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            ct.ThrowIfCancellationRequested();
            if (File.Exists(responsePath))
            {
                var response = GuardJson.TryRead<GuardResponse>(responsePath);
                if (response != null)
                {
                    TryDelete(requestPath);
                    TryDelete(responsePath);
                    return response;
                }
            }
            await Task.Delay(100, ct).ConfigureAwait(false);
        }

        TryDelete(requestPath);
        TryDelete(responsePath);
        return new GuardResponse
        {
            Id = request.Id,
            Ok = false,
            Message = "Timed out waiting for the guard service (" + request.Command + ")."
        };
    }

    public static Task<GuardResponse> StatusAsync(CancellationToken ct = default) =>
        SendAsync(new GuardRequest { Command = "status" }, TimeSpan.FromSeconds(20), ct, ensureService: false);

    public static async Task<GuardResponse> ActivateAsync(int ownerPid, DateTime ownerStartUtc,
        CancellationToken ct = default)
    {
        var request = new GuardRequest
        {
            Command = "activate",
            OwnerPid = ownerPid,
            OwnerStartUtc = ownerStartUtc
        };
        var response = await SendAsync(request, TimeSpan.FromSeconds(90), ct).ConfigureAwait(false);

        // Starting a stopped guard service runs its startup recovery (which clears all
        // heartbeat files) before it processes requests. A heartbeat written just before
        // that can therefore be deleted, making the first activation fail with "heartbeat
        // is missing or stale". Refresh the owner's heartbeat and retry once.
        if (!response.Ok &&
            response.Message.Contains("heartbeat", StringComparison.OrdinalIgnoreCase) &&
            OwnerProcess.IsAlive(ownerPid, ownerStartUtc))
        {
            OwnerHeartbeat.Write(ownerPid, ownerStartUtc);
            await Task.Delay(1500, ct).ConfigureAwait(false);
            response = await SendAsync(new GuardRequest
            {
                Command = "activate",
                OwnerPid = ownerPid,
                OwnerStartUtc = ownerStartUtc
            }, TimeSpan.FromSeconds(90), ct).ConfigureAwait(false);
        }
        return response;
    }

    public static Task<GuardResponse> DeactivateAsync(string reason, CancellationToken ct = default) =>
        SendAsync(new GuardRequest { Command = "deactivate", Reason = reason }, TimeSpan.FromSeconds(45), ct,
            ensureService: false);

    public static GuardResponse DeactivateBlocking(string reason, int timeoutSeconds = 45)
    {
        try
        {
            var task = Task.Run(() => DeactivateAsync(reason));
            return task.Wait(TimeSpan.FromSeconds(timeoutSeconds))
                ? task.Result
                : new GuardResponse { Ok = false, Message = "Deactivate timed out." };
        }
        catch (Exception ex)
        {
            return new GuardResponse { Ok = false, Message = ex.Message };
        }
    }

    private static bool IsServiceRunning()
    {
        try
        {
            using var sc = new System.ServiceProcess.ServiceController(GuardPaths.ServiceName);
            sc.Refresh();
            return sc.Status == System.ServiceProcess.ServiceControllerStatus.Running;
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
