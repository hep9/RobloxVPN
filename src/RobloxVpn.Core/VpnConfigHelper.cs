using System.Text;
using System.Text.RegularExpressions;

namespace RobloxVpn.Core;

public sealed class VpnImportResult
{
    public bool Ok { get; init; }
    public string Message { get; init; } = "";
    public string Normalized { get; init; } = "";
    public string? PrimaryEndpoint { get; init; }
    public List<string> Endpoints { get; init; } = new();
}

/// <summary>
/// Imports arbitrary provider WireGuard configs and makes them safe for this application:
/// required fields are validated, AllowedIPs is split into the two half-default routes (to avoid
/// WireGuard for Windows' implicit kill switch), DNS is ensured, keepalive is set and
/// wg-quick-only keys are dropped.
/// </summary>
public static class VpnConfigHelper
{
    public const string SplitAllowedIps = "0.0.0.0/1, 128.0.0.0/1, ::/1, 8000::/1";
    public const string DefaultDns = "1.1.1.1, 1.0.0.1";
    private static readonly string[] DnsFallbacks = { "1.1.1.1", "1.0.0.1" };

    private const int MaxConfigBytes = 64 * 1024;
    private static readonly Regex EndpointPattern =
        new(@"(?:\[[0-9A-Fa-f:]+\]|\d{1,3}(?:\.\d{1,3}){3}):\d{1,5}", RegexOptions.Compiled);

    private static readonly HashSet<string> UnsupportedKeys = new(StringComparer.OrdinalIgnoreCase)
    {
        "table", "saveconfig", "preup", "postup", "predown", "postdown", "fwmark"
    };

    private sealed class Section
    {
        public string Name = "";
        public List<string> Lines = new();
    }

    public static VpnImportResult Normalize(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return Fail("The WireGuard config file is empty.");
        if (text.Length > MaxConfigBytes)
            return Fail("The WireGuard config file is too large (more than 64 KB).");

        text = text.TrimStart('\uFEFF').Replace("\r\n", "\n").Replace('\r', '\n');
        var sections = Parse(text);
        var interfaces = sections.Where(s => s.Name.Equals("Interface", StringComparison.OrdinalIgnoreCase)).ToList();
        var peers = sections.Where(s => s.Name.Equals("Peer", StringComparison.OrdinalIgnoreCase)).ToList();

        if (interfaces.Count != 1)
            return Fail("The file is not a valid WireGuard config: exactly one [Interface] section is required.");
        if (peers.Count != 1)
            return Fail("Only single-peer WireGuard configs are supported (found " + peers.Count + " [Peer] sections).");
        if (sections.Any(s => s.Name.Length > 0 &&
                              !s.Name.Equals("Interface", StringComparison.OrdinalIgnoreCase) &&
                              !s.Name.Equals("Peer", StringComparison.OrdinalIgnoreCase)))
            return Fail("The WireGuard config contains an unsupported section. Use a standard [Interface]/[Peer] config.");

        var interfaceSection = interfaces[0];
        bool privateKey = false, address = false, dns = false;
        var normalizedInterface = new List<string>();
        foreach (var raw in interfaceSection.Lines)
        {
            string trimmed = raw.Trim();
            if (trimmed.Length == 0) { normalizedInterface.Add(raw); continue; }
            if (trimmed.StartsWith('#') || trimmed.StartsWith(';')) { normalizedInterface.Add(raw.TrimEnd()); continue; }
            if (!TrySplitKey(trimmed, out string key, out string value)) { normalizedInterface.Add(raw.TrimEnd()); continue; }
            if (UnsupportedKeys.Contains(key)) continue;
            if (key.Equals("PrivateKey", StringComparison.OrdinalIgnoreCase))
            {
                if (value.Length == 0) return Fail("The WireGuard [Interface] section has an empty PrivateKey.");
                privateKey = true;
            }
            else if (key.Equals("Address", StringComparison.OrdinalIgnoreCase))
            {
                if (value.Length == 0) return Fail("The WireGuard [Interface] section has an empty Address.");
                address = true;
            }
            else if (key.Equals("DNS", StringComparison.OrdinalIgnoreCase))
            {
                dns = value.Length > 0;
                if (!dns) continue;
                var servers = value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                    .Where(v => v.Length > 0).ToList();
                foreach (string fallback in DnsFallbacks)
                {
                    if (!servers.Any(s => string.Equals(s, fallback, StringComparison.OrdinalIgnoreCase)))
                        servers.Add(fallback);
                }
                normalizedInterface.Add("DNS = " + string.Join(", ", servers));
                continue;
            }
            normalizedInterface.Add(raw.TrimEnd());
        }
        if (!privateKey) return Fail("The WireGuard config has no [Interface] PrivateKey.");
        if (!address) return Fail("The WireGuard config has no [Interface] Address.");
        if (!dns)
        {
            normalizedInterface.Add("# DNS added by Roblox VPN setup (the imported config had no DNS server).");
            normalizedInterface.Add("DNS = " + DefaultDns);
        }

        var peerSection = peers[0];
        bool publicKey = false, endpoint = false, keepalive = false, allowedIps = false;
        var normalizedPeer = new List<string>();
        foreach (var raw in peerSection.Lines)
        {
            string trimmed = raw.Trim();
            if (trimmed.Length == 0) { normalizedPeer.Add(raw); continue; }
            if (trimmed.StartsWith('#') || trimmed.StartsWith(';')) { normalizedPeer.Add(raw.TrimEnd()); continue; }
            if (!TrySplitKey(trimmed, out string key, out string value)) { normalizedPeer.Add(raw.TrimEnd()); continue; }
            if (UnsupportedKeys.Contains(key)) continue;
            if (key.Equals("PublicKey", StringComparison.OrdinalIgnoreCase))
            {
                if (value.Length == 0) return Fail("The WireGuard [Peer] section has an empty PublicKey.");
                publicKey = true;
            }
            else if (key.Equals("Endpoint", StringComparison.OrdinalIgnoreCase))
            {
                if (value.Length == 0) return Fail("The WireGuard [Peer] section has an empty Endpoint.");
                endpoint = true;
            }
            else if (key.Equals("AllowedIPs", StringComparison.OrdinalIgnoreCase))
            {
                if (allowedIps) continue; // drop duplicate AllowedIPs lines
                allowedIps = true;
                normalizedPeer.Add("AllowedIPs = " + SplitAllowedIps);
                continue;
            }
            else if (key.Equals("PersistentKeepalive", StringComparison.OrdinalIgnoreCase))
            {
                keepalive = true;
                normalizedPeer.Add("PersistentKeepalive = 25");
                continue;
            }
            normalizedPeer.Add(raw.TrimEnd());
        }
        if (!publicKey) return Fail("The WireGuard config has no [Peer] PublicKey.");
        if (!endpoint) return Fail("The WireGuard config has no [Peer] Endpoint.");
        if (!allowedIps) normalizedPeer.Add("AllowedIPs = " + SplitAllowedIps);
        if (!keepalive) normalizedPeer.Add("PersistentKeepalive = 25");

        var output = new StringBuilder();
        var preamble = sections.FirstOrDefault(s => s.Name.Length == 0);
        if (preamble != null && preamble.Lines.Any(l => l.Trim().Length > 0))
        {
            foreach (var line in TrimBlankEdges(preamble.Lines)) output.Append(line.TrimEnd()).Append("\r\n");
            output.Append("\r\n");
        }
        output.Append("[Interface]\r\n");
        foreach (var line in TrimBlankEdges(normalizedInterface)) output.Append(line.TrimEnd()).Append("\r\n");
        output.Append("\r\n[Peer]\r\n");
        foreach (var line in TrimBlankEdges(normalizedPeer)) output.Append(line.TrimEnd()).Append("\r\n");

        string normalized = output.ToString();
        var endpoints = GetEndpoints(normalized);
        return new VpnImportResult
        {
            Ok = true,
            Message = "WireGuard config normalized: split AllowedIPs, DNS and keepalive ensured.",
            Normalized = normalized,
            PrimaryEndpoint = endpoints.Primary,
            Endpoints = endpoints.Candidates
        };
    }

    /// <summary>
    /// Ensures the config's DNS line lists the public fallback resolvers after the provider's
    /// own DNS servers (deduplicated). The tunnel routes them through the VPN too, so a
    /// provider DNS that is dead, slow or missing cannot break name resolution for every
    /// program in the protected session (Windows falls back to the public resolvers). The
    /// provider DNS stays first so it is still preferred while it works. Used on imports and
    /// by the guard on existing saved configs before a session starts.
    /// </summary>
    public static string WithFallbackDns(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return text;
        bool hadBom = text.StartsWith('\uFEFF');
        string body = hadBom ? text[1..] : text;
        bool crlf = body.Contains("\r\n");
        var lines = body.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n').ToList();

        bool inInterface = false;
        int interfaceStart = -1;
        int dnsIndex = -1;
        for (int i = 0; i < lines.Count; i++)
        {
            string trimmed = lines[i].Trim();
            if (trimmed.Length > 2 && trimmed.StartsWith('[') && trimmed.EndsWith(']'))
            {
                inInterface = trimmed[1..^1].Trim().Equals("Interface", StringComparison.OrdinalIgnoreCase);
                if (inInterface) interfaceStart = i;
                continue;
            }
            if (!inInterface || trimmed.StartsWith('#') || trimmed.StartsWith(';')) continue;
            if (TrySplitKey(trimmed, out string key, out _) && key.Equals("DNS", StringComparison.OrdinalIgnoreCase))
            {
                dnsIndex = i;
                break;
            }
        }

        if (dnsIndex >= 0)
        {
            TrySplitKey(lines[dnsIndex].Trim(), out _, out string value);
            var servers = value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Where(v => v.Length > 0).ToList();
            bool added = false;
            foreach (string fallback in DnsFallbacks)
            {
                if (servers.Any(s => string.Equals(s, fallback, StringComparison.OrdinalIgnoreCase))) continue;
                servers.Add(fallback);
                added = true;
            }
            if (!added) return text;
            lines[dnsIndex] = "DNS = " + string.Join(", ", servers);
        }
        else if (interfaceStart >= 0)
        {
            lines.Insert(interfaceStart + 1, "DNS = " + DefaultDns);
        }
        else
        {
            return text;
        }

        string result = string.Join(crlf ? "\r\n" : "\n", lines);
        return (hadBom ? "\uFEFF" : "") + result;
    }

    /// <summary>Returns the active Endpoint and any alternative IP:port endpoints found in the peer's comments.</summary>
    public static (string? Primary, List<string> Candidates) GetEndpoints(string text)
    {
        var candidates = new List<string>();
        string? primary = null;
        var peer = FindSinglePeer(text);
        if (peer == null) return (null, candidates);
        foreach (var raw in peer.Lines)
        {
            string trimmed = raw.Trim();
            if (trimmed.Length == 0 || trimmed.StartsWith('#') || trimmed.StartsWith(';')) continue;
            if (TrySplitKey(trimmed, out string key, out string value) &&
                key.Equals("Endpoint", StringComparison.OrdinalIgnoreCase))
            {
                primary = value;
                break;
            }
        }

        if (!string.IsNullOrWhiteSpace(primary) && IsValidEndpoint(primary)) candidates.Add(primary);
        foreach (Match match in EndpointPattern.Matches(string.Join("\n", peer.Lines)))
        {
            string value = match.Value;
            if (!IsValidEndpoint(value)) continue;
            if (candidates.Any(c => c.Equals(value, StringComparison.OrdinalIgnoreCase))) continue;
            candidates.Add(value);
        }
        // If the configured endpoint is a hostname (not an IP), it stays first even though the
        // regex only finds IP alternatives in comments.
        if (!string.IsNullOrWhiteSpace(primary) &&
            !candidates.Any(c => c.Equals(primary, StringComparison.OrdinalIgnoreCase)))
            candidates.Insert(0, primary);
        return (string.IsNullOrWhiteSpace(primary) ? null : primary, candidates);
    }

    /// <summary>Replaces the active Endpoint line in the single [Peer] section.</summary>
    public static string WithEndpoint(string text, string endpoint)
    {
        var lines = text.TrimStart('\uFEFF').Replace("\r\n", "\n").Replace('\r', '\n').Split('\n').ToList();
        bool inPeer = false;
        for (int i = 0; i < lines.Count; i++)
        {
            string trimmed = lines[i].Trim();
            if (trimmed.StartsWith("[") && trimmed.EndsWith("]"))
            {
                inPeer = trimmed[1..^1].Trim().Equals("Peer", StringComparison.OrdinalIgnoreCase);
                continue;
            }
            if (!inPeer || trimmed.Length == 0 || trimmed.StartsWith('#') || trimmed.StartsWith(';')) continue;
            if (TrySplitKey(trimmed, out string key, out _) && key.Equals("Endpoint", StringComparison.OrdinalIgnoreCase))
            {
                lines[i] = "Endpoint = " + endpoint;
                return string.Join("\r\n", lines);
            }
        }
        return text;
    }

    /// <summary>
    /// Replaces the active Endpoint and records every other known endpoint in a comment so a
    /// later fallback can switch back (the original provider comment may only mention one
    /// alternative). Comments are ignored by WireGuard; the regex used by GetEndpoints picks
    /// the IP:port values up again.
    /// </summary>
    public static string WithEndpointKeepingAlternatives(string text, string endpoint,
        IEnumerable<string> allEndpoints)
    {
        string updated = WithEndpoint(text, endpoint);
        var others = allEndpoints
            .Where(e => !string.IsNullOrWhiteSpace(e) && !e.Equals(endpoint, StringComparison.OrdinalIgnoreCase))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        var lines = updated.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n').ToList();
        lines.RemoveAll(l => l.Contains("RobloxVPN endpoint alternatives:", StringComparison.OrdinalIgnoreCase));
        if (others.Count > 0)
        {
            string comment = "# RobloxVPN endpoint alternatives: " + string.Join(", ", others);
            int peer = lines.FindIndex(l => l.Trim().Equals("[Peer]", StringComparison.OrdinalIgnoreCase));
            if (peer >= 0) lines.Insert(peer + 1, comment);
            else lines.Add(comment);
        }
        return string.Join("\r\n", lines);
    }

    private static List<string> TrimBlankEdges(List<string> lines)
    {
        int start = 0, end = lines.Count - 1;
        while (start <= end && lines[start].Trim().Length == 0) start++;
        while (end >= start && lines[end].Trim().Length == 0) end--;
        if (start > end) return new List<string>();
        return lines.GetRange(start, end - start + 1);
    }

    private static Section? FindSinglePeer(string text)
    {
        var sections = Parse(text.TrimStart('\uFEFF').Replace("\r\n", "\n").Replace('\r', '\n'));
        return sections.FirstOrDefault(s => s.Name.Equals("Peer", StringComparison.OrdinalIgnoreCase));
    }

    private static List<Section> Parse(string text)
    {
        var sections = new List<Section>();
        var current = new Section { Name = "" };
        sections.Add(current);
        foreach (var raw in text.Split('\n'))
        {
            string line = raw.TrimEnd('\r');
            string trimmed = line.Trim();
            if (trimmed.Length > 2 && trimmed.StartsWith('[') && trimmed.EndsWith(']'))
            {
                current = new Section { Name = trimmed[1..^1].Trim() };
                sections.Add(current);
                continue;
            }
            current.Lines.Add(line);
        }
        return sections;
    }

    private static bool TrySplitKey(string trimmedLine, out string key, out string value)
    {
        int eq = trimmedLine.IndexOf('=');
        if (eq <= 0)
        {
            key = "";
            value = "";
            return false;
        }
        key = trimmedLine[..eq].Trim();
        value = trimmedLine[(eq + 1)..].Trim();
        return key.Length > 0;
    }

    private static bool IsValidEndpoint(string endpoint)
    {
        int colon = endpoint.LastIndexOf(':');
        if (colon <= 0 || colon == endpoint.Length - 1) return false;
        if (!int.TryParse(endpoint[(colon + 1)..], out int port) || port < 1 || port > 65535) return false;
        string host = endpoint[..colon];
        if (host.StartsWith('[') && host.EndsWith(']')) return true;
        if (System.Net.IPAddress.TryParse(host, out _)) return true;
        // Hostnames are accepted for the primary endpoint (comments are only parsed as IP:port).
        return host.All(c => char.IsLetterOrDigit(c) || c is '.' or '-');
    }

    private static VpnImportResult Fail(string message) => new() { Ok = false, Message = message };
}
