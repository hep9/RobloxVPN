using System.Diagnostics;

namespace RobloxVpn.Core;

/// <summary>
/// Restores the host firewall state left behind by the retired global kill switch.
/// The new design never changes Windows Firewall profile defaults or built-in DNS rules,
/// so this only runs when the old state file proves that the old version was armed.
/// </summary>
public static class LegacyCleanup
{
    public static async Task<ActionOutcome> RestoreIfNeededAsync(AppSettings settings,
        CancellationToken ct = default)
    {
        if (!File.Exists(AppPaths.LegacyFirewallStateFile))
            return ActionOutcome.Success("No legacy global kill-switch state present.");

        if (!File.Exists(settings.KillSwitchScript))
        {
            return ActionOutcome.Fail(
                "Legacy firewall state exists but the restore script is missing: " + settings.KillSwitchScript);
        }

        var raw = await ScriptRunner.RunPowerShellAsync(settings.KillSwitchScript,
            "-Mode Disarm -LegacyOnly", 90000, ct).ConfigureAwait(false);
        if (!raw.Ok)
        {
            AppLogger.Error("Legacy firewall restore failed: " + raw.Summary);
            return ActionOutcome.Fail("Legacy firewall restore failed: " + raw.Summary);
        }

        try { File.Delete(AppPaths.LegacyFirewallStateFile); } catch { }
        AppLogger.Info("Legacy global kill-switch state restored to the host default.");
        return ActionOutcome.Success("Legacy global kill-switch state restored.");
    }
}

/// <summary>Small helpers for Windows service start types used by the guard service.</summary>
public static class WindowsServiceHelper
{
    public static async Task<(bool Ok, string Message)> SetManualAsync(string serviceName,
        CancellationToken ct = default)
    {
        string sc = Path.Combine(Environment.SystemDirectory, "sc.exe");
        var result = await RunAsync(sc, new[] { "config", serviceName, "start=", "demand" }, 20000, ct)
            .ConfigureAwait(false);
        return (result.ExitCode == 0, result.Output.Trim());
    }

    public static async Task<bool> StopIfRunningAsync(string serviceName, CancellationToken ct = default)
    {
        try
        {
            using var sc = new System.ServiceProcess.ServiceController(serviceName);
            sc.Refresh();
            if (sc.Status == System.ServiceProcess.ServiceControllerStatus.Stopped) return true;
            sc.Stop();
            var deadline = DateTime.UtcNow.AddSeconds(20);
            while (DateTime.UtcNow < deadline)
            {
                ct.ThrowIfCancellationRequested();
                sc.Refresh();
                if (sc.Status == System.ServiceProcess.ServiceControllerStatus.Stopped) return true;
                await Task.Delay(200, ct).ConfigureAwait(false);
            }
            return false;
        }
        catch (InvalidOperationException)
        {
            return true; // not installed
        }
        catch
        {
            return false;
        }
    }

    public static async Task<(bool Ok, string Message)> EnsureNotAutoStartAsync(string serviceName,
        CancellationToken ct = default)
    {
        await StopIfRunningAsync(serviceName, ct).ConfigureAwait(false);
        return await SetManualAsync(serviceName, ct).ConfigureAwait(false);
    }

    private static async Task<(int ExitCode, string Output)> RunAsync(string exe, IEnumerable<string> args,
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
            using var process = Process.Start(psi);
            if (process == null) return (1, "Failed to start " + exe);
            var stdout = process.StandardOutput.ReadToEndAsync(ct);
            var stderr = process.StandardError.ReadToEndAsync(ct);
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(timeoutMs);
            try
            {
                await process.WaitForExitAsync(timeout.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                try { process.Kill(true); } catch { }
                return (124, "Timed out: " + exe);
            }
            return (process.ExitCode,
                (await stdout.ConfigureAwait(false)) + (await stderr.ConfigureAwait(false)));
        }
        catch (Exception ex)
        {
            return (1, ex.Message);
        }
    }
}
