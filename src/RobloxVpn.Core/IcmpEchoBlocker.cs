using System.Diagnostics;
using System.ServiceProcess;

namespace RobloxVpn.Core;

/// <summary>
/// Machine-wide ICMP Echo blocking for the duration of a protected session.
///
/// WFP attributes ICMP echo requests to SYSTEM, not to the calling account
/// (FWPM_CONDITION_ALE_USER_ID cannot distinguish RobloxEnv — verified by the wfp-lock
/// project's Windows Sandbox probe). A per-account WFP ICMP filter therefore does not match.
/// Fail-closed policy: while a session is active, block ICMPv4 Echo Request (type 8) and
/// ICMPv6 Echo Request (type 128) machine-wide using Windows Firewall rules. Only the echo
/// types are blocked, so IPv6 Neighbor Discovery / Router Advertisement and other ICMP control
/// traffic keep working. Raw sockets that could send other ICMP types require administrator
/// privileges and are outside the RobloxEnv threat model.
///
/// The rules are independent of the guard's WFP engine handle and survive a guard crash.
/// They are removed only after the environment account is disabled and all RobloxEnv processes
/// are confirmed gone.
/// </summary>
public static class IcmpEchoBlocker
{
    public const string RuleNameV4 = "RobloxVPN - Block ICMPv4 Echo";
    public const string RuleNameV6 = "RobloxVPN - Block ICMPv6 Echo";
    public const string RuleGroup = "RobloxVPN";

    public static (bool Ok, string Message) EnsureBlocked()
    {
        try
        {
            if (!FirewallServiceRunning())
                return (false, "Windows Firewall service (MpsSvc) is not running; cannot enforce ICMP echo blocking.");

            if (AreBlocked().Ok) return (true, "ICMP echo blocking rules are present.");

            // Remove stale copies first so repeated activation is deterministic.
            RunNetsh($"advfirewall firewall delete rule name=\"{RuleNameV4}\"");
            RunNetsh($"advfirewall firewall delete rule name=\"{RuleNameV6}\"");

            var add = RunNetsh(
                $"advfirewall firewall add rule name=\"{RuleNameV4}\" dir=out action=block " +
                $"protocol=icmpv4 icmpv4type=8 icmpv4code=any profile=any enable=yes group=\"{RuleGroup}\"");
            if (add.ExitCode != 0)
                return (false, "Could not add the ICMPv4 echo block rule: " + add.Output);
            add = RunNetsh(
                $"advfirewall firewall add rule name=\"{RuleNameV6}\" dir=out action=block " +
                $"protocol=icmpv6 icmpv6type=128 icmpv6code=any profile=any enable=yes group=\"{RuleGroup}\"");
            if (add.ExitCode != 0)
            {
                RunNetsh($"advfirewall firewall delete rule name=\"{RuleNameV4}\"");
                return (false, "Could not add the ICMPv6 echo block rule: " + add.Output);
            }

            var verify = AreBlocked();
            if (!verify.Ok)
            {
                RunNetsh($"advfirewall firewall delete rule name=\"{RuleNameV4}\"");
                RunNetsh($"advfirewall firewall delete rule name=\"{RuleNameV6}\"");
                return (false, "ICMP echo blocking rules could not be verified: " + verify.Message);
            }
            return (true, "ICMPv4/ICMPv6 echo blocking rules installed and verified.");
        }
        catch (Exception ex)
        {
            return (false, "ICMP echo blocking setup failed: " + ex.Message);
        }
    }

    public static (bool Ok, string Message) AreBlocked()
    {
        var v4 = RunNetsh($"advfirewall firewall show rule name=\"{RuleNameV4}\"");
        if (v4.ExitCode != 0 || v4.Output.IndexOf(RuleNameV4, StringComparison.OrdinalIgnoreCase) < 0)
            return (false, "ICMPv4 echo block rule missing.");
        var v6 = RunNetsh($"advfirewall firewall show rule name=\"{RuleNameV6}\"");
        if (v6.ExitCode != 0 || v6.Output.IndexOf(RuleNameV6, StringComparison.OrdinalIgnoreCase) < 0)
            return (false, "ICMPv6 echo block rule missing.");
        return (true, "ICMP echo blocking rules present.");
    }

    public static (bool Ok, string Message) Remove()
    {
        try
        {
            RunNetsh($"advfirewall firewall delete rule name=\"{RuleNameV4}\"");
            RunNetsh($"advfirewall firewall delete rule name=\"{RuleNameV6}\"");
            var check = AreBlocked();
            return check.Ok
                ? (false, "ICMP echo blocking rules are still present after removal.")
                : (true, "ICMP echo blocking rules removed.");
        }
        catch (Exception ex)
        {
            return (false, "ICMP echo rule removal failed: " + ex.Message);
        }
    }

    private static bool FirewallServiceRunning()
    {
        try
        {
            using var sc = new ServiceController("MpsSvc");
            sc.Refresh();
            return sc.Status == ServiceControllerStatus.Running;
        }
        catch
        {
            return false;
        }
    }

    private static (int ExitCode, string Output) RunNetsh(string arguments)
    {
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = Path.Combine(Environment.SystemDirectory, "netsh.exe"),
                Arguments = arguments,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };
            using var process = Process.Start(psi);
            if (process == null) return (127, "Could not start netsh.exe");
            string stdout = process.StandardOutput.ReadToEnd();
            string stderr = process.StandardError.ReadToEnd();
            if (!process.WaitForExit(15000))
            {
                try { process.Kill(true); } catch { }
                return (124, "netsh timed out");
            }
            return (process.ExitCode, (stdout + " " + stderr).Trim());
        }
        catch (Exception ex)
        {
            return (1, ex.Message);
        }
    }
}
