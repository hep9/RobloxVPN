using System.Diagnostics;
using System.Runtime.InteropServices;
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
                $"protocol=icmpv4:8,any profile=any enable=yes");
            if (add.ExitCode != 0)
                return (false, "Could not add the ICMPv4 echo block rule: " + add.Output);
            add = RunNetsh(
                $"advfirewall firewall add rule name=\"{RuleNameV6}\" dir=out action=block " +
                $"protocol=icmpv6:128,any profile=any enable=yes");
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
        try
        {
            if (!FirewallServiceRunning())
                return (false, "Windows Firewall service (MpsSvc) is not running.");

            // Presence by name is not enough: an administrator (or malware running as admin)
            // could keep the rule name and change its action to Allow, disable it, narrow its
            // profiles, or widen/narrow the ICMP type. Inspect the live rule properties through
            // the Windows Firewall COM policy API (locale-independent, no netsh output parsing).
            Type? policyType = Type.GetTypeFromProgID("HNetCfg.FwPolicy2");
            if (policyType == null)
                return (false, "Windows Firewall COM policy API is unavailable.");
            object? policy = Activator.CreateInstance(policyType);
            if (policy == null)
                return (false, "Could not open the Windows Firewall policy.");
            try
            {
                var v4 = FindMatchingRule(policy, RuleNameV4, protocol: 1, icmpType: "8");
                if (!v4.Ok)
                    return (false, "ICMPv4 echo block rule missing or tampered: " + v4.Message);
                var v6 = FindMatchingRule(policy, RuleNameV6, protocol: 58, icmpType: "128");
                if (!v6.Ok)
                    return (false, "ICMPv6 echo block rule missing or tampered: " + v6.Message);
                return (true, "ICMP echo blocking rules present and verified (outbound block, IPv4 type 8 / IPv6 type 128, all profiles).");
            }
            finally
            {
                try { Marshal.FinalReleaseComObject(policy); } catch { }
            }
        }
        catch (Exception ex)
        {
            return (false, "Could not inspect the ICMP echo firewall rules: " + ex.Message);
        }
    }

    private static (bool Ok, string Message) FindMatchingRule(object policy, string name, int protocol, string icmpType)
    {
        dynamic rules = ((dynamic)policy).Rules;
        dynamic? rule = null;
        try
        {
            // INetFwRules::Item takes the rule NAME (not a numeric index). Calling it with an
            // integer (as an earlier version did) raises ERROR_FILE_NOT_FOUND for every rule and
            // made activation fail after the COM-based validation was introduced. Look the rule
            // up by name and inspect its live properties.
            try
            {
                rule = rules.Item(name);
            }
            catch
            {
                return (false, "rule not found");
            }
            if (rule == null) return (false, "rule not found");

            if (!Convert.ToBoolean(rule.Enabled)) return (false, "rule is disabled");
            if (Convert.ToInt32(rule.Direction) != 2) return (false, "direction is not outbound");
            if (Convert.ToInt32(rule.Action) != 0) return (false, "action is not block");
            if (Convert.ToInt32(rule.Protocol) != protocol)
                return (false, "protocol is not the expected ICMP protocol");
            int profiles = Convert.ToInt32(rule.Profiles);
            if ((profiles & 7) != 7)
                return (false, "rule does not apply to Domain, Private and Public profiles");

            string types = Convert.ToString(rule.IcmpTypesAndCodes) ?? "";
            bool typeOk = false;
            foreach (var raw in types.Split(new[] { ';', ',' },
                         StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                if (raw == "*") { typeOk = true; continue; }
                var parts = raw.Split(':', 2);
                if (!string.Equals(parts[0].Trim(), icmpType, StringComparison.OrdinalIgnoreCase)) continue;
                string code = parts.Length > 1 ? parts[1].Trim() : "";
                if (code.Length == 0 || code == "*" || code.Equals("any", StringComparison.OrdinalIgnoreCase) ||
                    code == "0" || code == "65535")
                    typeOk = true;
            }
            if (!typeOk) return (false, "ICMP type/code is not the expected echo request");
            return (true, "");
        }
        catch (Exception ex)
        {
            return (false, "could not inspect rule properties: " + ex.Message);
        }
        finally
        {
            if (rule != null) { try { Marshal.FinalReleaseComObject(rule); } catch { } }
        }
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
