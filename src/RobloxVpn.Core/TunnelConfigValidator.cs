namespace RobloxVpn.Core;

/// <summary>
/// Guards against WireGuard for Windows' implicit kill-switch behaviour for single-peer
/// tunnels whose AllowedIPs contain a literal 0.0.0.0/0 or ::/0. That behaviour installs
/// its own firewall rules that block every non-tunnel packet, including the host's LAN.
/// The equivalent half-routes (0.0.0.0/1,128.0.0.0/1,::/1,8000::/1) route the same address
/// space without activating it.
/// </summary>
public static class TunnelConfigValidator
{
    public static (bool Ok, string Message) Validate(string configPath)
    {
        if (!File.Exists(configPath))
            return (false, "WireGuard config not found: " + configPath);

        bool peerSeen = false;
        bool allowedIpsSeen = false;
        try
        {
            using var stream = SecureFileSystem.OpenReadExact(configPath);
            using var reader = new StreamReader(stream, System.Text.Encoding.UTF8);
            string? raw;
            while ((raw = reader.ReadLine()) != null)
            {
                string line = raw.Trim();
                if (line.Length == 0 || line.StartsWith('#') || line.StartsWith(';')) continue;
                if (line.StartsWith('[') && line.EndsWith(']'))
                {
                    if (line.Equals("[Peer]", StringComparison.OrdinalIgnoreCase)) peerSeen = true;
                    continue;
                }
                if (!peerSeen || !line.StartsWith("AllowedIPs", StringComparison.OrdinalIgnoreCase)) continue;
                int eq = line.IndexOf('=');
                if (eq < 0) continue;
                allowedIpsSeen = true;
                foreach (var tokenRaw in line[(eq + 1)..].Split(','))
                {
                    string token = tokenRaw.Trim();
                    if (token.Equals("0.0.0.0/0", StringComparison.Ordinal) ||
                        token.Equals("::/0", StringComparison.Ordinal))
                    {
                        return (false,
                            "The WireGuard config uses a literal " + token + " in AllowedIPs. On Windows, a single-peer " +
                            "tunnel with /0 enables WireGuard's own implicit kill switch, which blocks host LAN/internet " +
                            "traffic. Replace the AllowedIPs line with: 0.0.0.0/1, 128.0.0.0/1, ::/1, 8000::/1");
                    }
                }
            }
        }
        catch (Exception ex)
        {
            return (false, "Could not read the WireGuard config: " + ex.Message);
        }

        if (!allowedIpsSeen)
            return (false, "The WireGuard config has no [Peer] AllowedIPs line.");
        return (true, "WireGuard config uses split default routes (no implicit kill switch).");
    }
}
