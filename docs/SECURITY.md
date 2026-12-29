# 🔐 SECURITY — Roblox VPN (per-account WFP isolation)

> **Short version:** Roblox VPN is an account + WFP + WireGuard isolation layer for the
> official Roblox client. It is **not a VM**, the installer is **not code-signed yet**, and
> the guard service runs as **LocalSystem** because it must manage WFP, Windows services and
> a separate account. The source is MIT-licensed and public; this document describes the
> threat model, trust boundaries, what was reviewed, and what remains.

**Related documents**

- 🧾 [SECURITY_AUDIT.md](SECURITY_AUDIT.md) — code review notes for the WFP filters, guard,
  VPN verification, updater and packaging/PowerShell scripts (what was checked, what was
  fixed, what still needs an independent audit).
- ✅ [VERIFYING_RELEASES.md](VERIFYING_RELEASES.md) — how to verify a downloaded installer
  (SHA-256 + manifest) and how to build from source.
- 🧪 [TESTING.md](TESTING.md) — how to run the isolation / fail-closed tests yourself.
- 🏗️ [ARCHITECTURE.md](ARCHITECTURE.md) — component and data-flow details.
- ⚖️ [SECURITY policy at repo root](../SECURITY.md) — how to report a vulnerability.

## 1. 🧭 Threat model

**Protected against**

- Accidental or policy failure that lets Roblox / the internal browser reach the internet
  outside the VPN.
- VPN / server / unexpected tunnel failure leaking environment TCP/UDP traffic.
- Program termination (launcher, CLI session, guard, tunnel service), an adapter being
  disabled, a reboot with stale state, or a stale armed session.
- A VPN exit country that policy forbids (`forbiddenEgressCountries`, default Gulf list).
- The environment account being usable while no protected session is active.
- Tampered/partial update downloads: the updater verifies size and SHA-256 before running
  an installer, requires a checksum for manual installs, and runs only while idle.
- A tampered Roblox installer: the installer must carry a valid Authenticode signature
  whose signer is Roblox Corporation.

**Not protected against**

- A **local administrator** who deliberately changes services, WFP, firewall, files or
  drivers. The environment is not a security boundary against the host admin. The guard
  runs as LocalSystem, and its configuration/state live in admin-only locations.
- A malicious/compromised VM/hypervisor/firmware/kernel, or malware already running as
  SYSTEM.
- A compromised or malicious **VPN provider** (it sees connection metadata and, unless you
  use encrypted DNS inside the tunnel, DNS queries).
- A compromise of the **GitHub repository/account** (the update manifest and installers are
  hosted there) or of the builder's machine/token. The update channel relies on HTTPS and
  GitHub's integrity; see §7.
- Full file-system isolation: this is a standard Windows account with file ACLs, not a VM.
  `RobloxEnv` can read world-readable/shared files (for example on `D:` or public folders),
  but not the host user's profile or `C:\ProgramData\RobloxVPN` (SYSTEM/Administrators ACLs).
- Coercing Roblox itself to behave; Roblox is trusted to use the blocked network paths.
- ICMP exfiltration from hostile code running inside `RobloxEnv` (see §6).

## 2. ✅ Guarantees of the current design

1. 🧱 **Host networking is not filtered by RobloxVPN.** Windows Firewall profile defaults
   stay `Allow`; the DNS allow rule `CoreNet-DNS-Out-UDP` stays enabled; no rules are added
   to a `RobloxVPN` firewall group. Removing the tunnel service/interface immediately
   returns the host to direct internet/LAN. There is no "host restore" button because the
   host is never blocked by a firewall rule.
2. 🛡️ **Fail-closed for `RobloxEnv` TCP/UDP.** While a session is active, WFP permits the
   `RobloxEnv` SID to send TCP/UDP only over the WireGuard tunnel interface LUID and blocks
   all other TCP/UDP. Two additional persistent permits allow **loopback only** (local IPC
   needed by Roblox). The account filters are persistent, so they survive a guard crash
   until recovery. If the tunnel is stopped or its interface is disabled, the tunnel permit
   no longer matches and environment internet/LAN traffic fails closed.
3. 🌐 **DNS only through the tunnel while active.** WFP permits port 53 only on the tunnel
   interface and blocks it elsewhere. The DNS filters are non-persistent, owned by the
   guard's WFP engine handle; if the guard process dies they disappear immediately so the
   host's DNS is never left blocked. On guard restart, startup recovery stops the
   environment and cleans the persistent account filters.
4. ⏱️ **Short-lived protection.** The tunnel is `Manual` and starts only on an explicit
   session; the guard itself is delayed-auto only for stale-state recovery. Normal stop, app
   close, launcher kill, tunnel/adapter failure, guard service stop, Windows shutdown and
   idle sweeps all trigger cleanup. Startup recovery handles reboot/crash remnants and
   legacy firewall state.
5. 👤 **Account state.** `RobloxEnv` is disabled when idle and enabled only during an
   `Active` session. The guard's idle sweep re-disables it. `check-assoc` is read-only and
   refuses to run while the account is disabled.
6. 🌍 **Egress country policy.** Before activating, the guard probes the egress through the
   VPN and rejects any country in `forbiddenEgressCountries`. The same check runs during
   monitoring; a policy violation tears the session down. A probe failure twice in a row
   tears the session down (fail-closed).
7. 🪢 **WireGuard implicit kill-switch prevention.** `TunnelConfigValidator` rejects configs
   with literal `0.0.0.0/0` or `::/0` in `[Peer] AllowedIPs`. The normalized config uses
   `0.0.0.0/1, 128.0.0.0/1, ::/1, 8000::/1`, which avoids WireGuard's implicit host-wide
   firewall block while still routing all internet traffic into the tunnel.
8. 🔑 **Secrets.** `RobloxVPN.conf` (WireGuard private key) and
   `secrets/env-password.dpapi` live under `C:\ProgramData\RobloxVPN` with
   SYSTEM/Administrators-only ACLs. They are never logged by the project. Logs contain
   egress IP/country and errors; they live in the same admin-only tree.
9. 📦 **Update integrity.** Update manifests are validated (schema, product, channel,
   version, SHA-256 format, URL, `.exe`, size limit). Downloads go to a temporary `.part`
   file, must match the manifest size and SHA-256, and only then replace the target. The
   helper script verifies the SHA-256 again before running the installer silently. Since
   v2.5.10 source, a SHA-256 is mandatory also for manual `update --file` installs.
10. 🖊️ **Installer provenance checks.**
    - The Roblox installer (downloaded or picked locally) must be validly Authenticode-signed
      by **Roblox Corporation** before it is run.
    - The Inno Setup build tool, when auto-downloaded by `build/package.ps1`, is checked
      against a pinned SHA-256 and a valid Authenticode signature (Pyrsys B.V.).
    - `.NET 10 Desktop Runtime` and the VC++ redistributable are downloaded with
      SHA-256 pinned in `packaging/RobloxVPN.iss`.
    - Bundled vendor binaries (`vendor/SHA256SUMS.txt`) are hashed; WireGuard MSI and the
      Microsoft WebView2 bootstrapper are signed by their vendors, and `wgcf.exe` matches
      the upstream v2.3.1 SHA-256.
11. 🧾 **Least data.** No telemetry, no analytics, no crash-reporting upload. The app does not
    read browser cookies/passwords or other users' files.

## 3. 🧩 Components and privileges

| Component | Runs as | Why | Notes |
|---|---|---|---|
| `RobloxVpn.Launcher` (WinForms) | Host user, elevated | DPAPI secret, create processes, manage services | Requests elevation via manifest |
| `RobloxVpn.Cli` | Host user, elevated | Same orchestrator; diagnostics/recovery | |
| `RobloxVpnGuard` (Windows service) | **LocalSystem** | Must start/stop services, enable/disable the account, install persistent WFP filters, read protected state | Only component that touches WFP/tunnel state; small state machine; no network server/socket; IPC is admin-only files |
| `RobloxVpn.Core` | Library | Shared logic | |
| `RobloxIsoBrowser` | `RobloxEnv` | Optional default browser | Runs isolated like Roblox |
| `RobloxPlayerBeta` | `RobloxEnv` | Official Roblox client | Installed via official signed installer |

**Why LocalSystem is required:** applying machine-wide WFP filters, changing service start
types, and enabling/disabling a local account require administrative/SYSTEM privileges.
The guard does **not** open a listening port or expose an RPC/HTTP interface; launcher/CLI
talk to it through JSON files in `C:\ProgramData\RobloxVPN\state\ipc`, a directory ACL-limited
to SYSTEM and Administrators. Requests are validated (live owner PID + start time + fresh
heartbeat; canonical request IDs only).

**Local admin trust:** a local administrator can replace binaries, edit services or change
WFP anyway. This project does not pretend to defend against that.

## 4. 🌐 Network endpoints contacted by the app

| Destination | When | Purpose |
|---|---|---|
| `raw.githubusercontent.com/hep9/RobloxVPN/main/feed/update-*.json` | Periodic update check (~60 s) and at startup | Read the update manifest |
| `github.com/hep9/RobloxVPN/releases/download/...` | Only when the user chooses **Update now** | Download the installer (size + SHA-256 verified) |
| Your WireGuard provider's endpoint | Only during an active session | VPN tunnel |
| `https://www.cloudflare.com/cdn-cgi/trace` | Activation and periodic monitoring while active | Read egress IP/country (`ip`, `loc`, `colo`, `warp`); guard does not use a system proxy for this probe |
| `https://www.roblox.com/download/client` | Only during Setup → Install Roblox | Download the official Roblox installer (Authenticode-checked before running) |
| `apis.roblox.com` DNS lookup | Once after isolation is applied | Diagnostic: verify name resolution works through the tunnel; logs only success/failure |
| `ko-fi.com/...` or `account.protonvpn.com` | Only when the user clicks the donation / help button | Opened in the default browser; never automatic |
| `127.0.0.1` loopback | Local IPC | Roblox/browser local IPC and in-browser local pages |

The app does not bundle or contact any analytics, advertising, telemetry or crash-reporting
service. There are no hard-coded VPN keys or credentials. The full source is public so you
can verify each of these with `git grep` (see [SECURITY_AUDIT.md](SECURITY_AUDIT.md)).

## 5. 🛠️ Security review status

- ✅ **Maintainer code review (2026-12-29):** manual static review of `WfpIsolation.cs`,
  `GuardService.cs`, `VpnManager.cs`, `UpdateService.cs`, `SetupService.cs`,
  `ProtectionOrchestrator.cs`, `NativeMethods.cs`, `GuardProtocol.cs`, the installer
  (`packaging/RobloxVPN.iss`), and the build/publish PowerShell scripts. Findings and
  changes are recorded in [SECURITY_AUDIT.md](SECURITY_AUDIT.md).
- ⚠️ **No independent third-party audit yet.** A maintainer review cannot prove the absence
  of a backdoor. No formal security certification, penetration test or long-term fuzzing has
  been completed. Treat this as a transparent, reviewable open-source project — not as an
  audited security product. Independent reviews/PRs are welcome.
- 🧪 **Automated/manual functional tests exist** (`tests/Test-FailClosed.ps1`,
  `Test-Isolation.ps1`, `Test-Setup.ps1`, `Test-AssociationFlow.ps1`), but they are not a
  security audit and require an installed environment with a working VPN.

## 6. ⚠️ Residual risks and known limitations

### 🌐 Host internet goes through the VPN while a session is active
WireGuard's half-default routes are machine-wide. During an active session both the host
and `RobloxEnv` use the VPN for internet traffic; LAN on-link traffic stays direct. The
host is online, but its public egress is the VPN. If the VPN server goes dark while the
interface stays up, the host may be temporarily blackholed until the guard's egress probe
fails twice (about 2–6 s) and it stops the tunnel. The tunnel/guard being stopped removes
the routes. We do not block the host's internet with a firewall rule at any time.

### 🧭 DNS is global while active
Windows DNS Client sends DNS as SYSTEM, so WFP cannot match it to `RobloxEnv`. The design
forces DNS through the tunnel and blocks DNS off-tunnel for all users while active. Host
DNS is restored when the guard stops or dies (dynamic DNS filters). If the guard crashes
while a session was active, the persistent account filters remain, but environment
processes could still use the host DNS for a short window until SCM restarts the guard and
startup recovery stops them. That window (typically seconds) is a deliberate tradeoff to
never leave host DNS blocked. A hostile process in `RobloxEnv` could exfiltrate data via
DNS queries in that window. No real Windows reboot/blackhole was tested on the development
machine; see [TESTING.md](TESTING.md).

### 📡 ICMP is not per-account-filtered
WFP attributes ICMP echo to SYSTEM on Windows; `ALE_USER_ID` filters do not block ICMP from
`RobloxEnv`. Roblox/WebView2 do not use ICMP. A hostile local program running as
`RobloxEnv` could in theory exfiltrate via ICMP; this is outside the current threat model.
Blocking ICMP machine-wide would break host diagnostics and is not done.

### 🧱 The guard is not a hypervisor
This is not Windows Sandbox/Hyper-V. A kernel compromise or admin on the host defeats it.
File isolation is account ACL-based; shared/world-readable drives are still readable.

### 🖊️ Installer is unsigned
The installer has **no code-signing certificate** yet, so SmartScreen may warn. A manifest
SHA-256 proves integrity relative to the manifest, not the publisher's identity. Mitigations:
public source, reproducible build instructions, `.sha256` + manifest for each release, pinned
prerequisites, and [VERIFYING_RELEASES.md](VERIFYING_RELEASES.md). Code signing is planned.

### 🔄 Update channel trust
The manifest is fetched over HTTPS from GitHub (`raw.githubusercontent.com`), and the
installer over HTTPS from GitHub Releases. If the GitHub account/repository, the builder's
token or the builder's machine is compromised, a malicious update could be published. The
manifest has no separate offline signature yet; authenticity depends on GitHub/TLS and the
repository owner's operational security. The app never installs silently: the user must
press **Update now**, only while idle, and the SHA-256 must match.

### 🧪 Not yet fully tested
- Clean Windows installation without prerequisites (installer download/install paths for
  .NET 10, VC++, WireGuard, WebView2, RobloxEnv account and Roblox).
- Real Windows reboot with stale state after the final deployment (the guard-crash test
  exercises the same startup-recovery path).
- Real VPN server blackhole with the interface still up (only tunnel stop / adapter disable
  were tested).
- IPv6 failure on networks without working IPv6 (no automatic endpoint fallback during a
  session).
- Real Roblox login/gameplay, manual in-Roblox link clicks, voice chat over long sessions.
- Windows 10, third-party security software, long-term stability (days) and penetration
  testing.
- A real Roblox update to a newer client version.

### 🎙️ Voice/audio
`RobloxEnv` uses the Windows default audio devices. Voice-chat cut-outs were observed with
some default microphone setups; custom audio-device selection is intentionally not wired
into launching Roblox.

## 7. 📦 Supply chain and build integrity

- Dependencies are pinned: Vanara.PInvoke.FwpUClnt 5.0.8,
  System.Security.Cryptography.ProtectedData 10.0.16, System.ServiceProcess.ServiceController
  10.0.16, Microsoft.Web.WebView2 1.0.4443.33.
- Runtime: .NET 10 LTS (`net10.0-windows`); the .NET 8 target was retired in this revision.
- Bundled binaries and their SHA-256 hashes: `vendor/SHA256SUMS.txt`,
  `third_party/SHA256SUMS.txt`. WireGuard MSI is signed by WireGuard LLC; the WebView2
  bootstrapper is signed by Microsoft Corporation; `wgcf.exe` matches upstream v2.3.1.
- Installer prerequisites: .NET 10 Desktop Runtime 10.0.16, VC++ redistributable, WireGuard
  MSI, WebView2 bootstrapper — hashes pinned where downloaded, vendor-signed where bundled.
- Build tools: Inno Setup 6.7.4 auto-download verified by pinned SHA-256 + Authenticode.
- No CI release automation publishes packages automatically; publishing is a manual
  maintainer action with a GitHub token (`build/publish-github.ps1`).

## 8. 🆘 Recovery / operational safety

- Normal stop: Stop Environment/close launcher, or `RobloxVpn.Cli.exe disarm` / `stop-env`.
- Emergency: `RobloxVpn.Cli.exe cleanup` (no DPAPI needed). It asks the guard (if running)
  to stop, then stops environment processes, disables the account, removes WFP objects
  standalone, stops the tunnel, enforces Manual start types, restores legacy firewall
  state, and clears state files.
- Guard hung/stopped: `Restart-Service RobloxVpnGuard`; startup recovery runs.
- Old global restore: `Set-KillSwitch.ps1 -Mode Disarm` (also invokes CLI cleanup; it can
  never arm global blocking).
- Never leave `wfp-hold` (diagnostic) or a manual tunnel running alongside a real session.
- `Test-Isolation.ps1` and `Test-FailClosed.ps1` manage the guard/tunnel themselves; do not
  run them during a live user session.

## 9. 📣 Reporting a security issue

Please report vulnerabilities privately through GitHub's **Security** tab → **Report a
vulnerability** (Private Vulnerability Reporting is enabled on this repository). Avoid
public issues for exploitable details. Include the affected version/commit, reproduction
steps and impact. See [../SECURITY.md](../SECURITY.md).

## 10. ✅ Verifying protection on your machine

```powershell
$cli = 'C:\Program Files\RobloxVPN\Cli\RobloxVpn.Cli.exe'
& $cli guard-status      # Idle: filterCount=0; Active: isolationApplied, filterCount=18
& $cli status
Get-NetFirewallProfile | Select-Object Name,DefaultOutboundAction   # Allow
Get-NetFirewallRule -Group 'RobloxVPN' -ErrorAction SilentlyContinue # empty
```

Run `tests/Test-FailClosed.ps1` and `tests/Test-Isolation.ps1` while idle to prove
fail-closed behavior yourself. See [TESTING.md](TESTING.md).

## 11. 💬 FAQ — common concerns

**“It runs a LocalSystem service — isn’t that dangerous?”**  
It is a real privilege, so the guard is a small, auditable state machine with no listening
sockets and no arbitrary command endpoint. It only accepts status/activate/deactivate
requests from admin-only files, validated by owner PID, process start time and heartbeat.
LocalSystem is required for WFP, services and account management. A local admin is trusted.

**“The installer is unsigned.”**  
Correct — there is no code-signing certificate yet. Verify the `.sha256` against the release
manifest, or build from source (`dotnet build`) and package locally. Hashes are published
with every release; see [VERIFYING_RELEASES.md](VERIFYING_RELEASES.md).

**“Is it a VM?”**  
No. Network isolation is strong for TCP/UDP; file isolation is ACL-based. Use Windows
Sandbox/Hyper-V if you need VM-level isolation.

**“Does Roblox leak if the VPN drops?”**  
By design, persistent per-account WFP filters allow TCP/UDP only via the tunnel interface;
if the tunnel stops, environment traffic fails. The guard also tears the session down on
tunnel/handshake/egress failure. The remaining windows (DNS, ICMP, guard crash) are
described in §6. Test it yourself with `tests/Test-FailClosed.ps1`.

**“What about .NET 8 being EOL?”**  
The source now targets **.NET 10 LTS**; the installer downloads the .NET 10 Desktop Runtime
only when missing. Existing older releases remain on .NET 8 until users update.

**“Is there a backdoor or telemetry?”**  
No telemetry is implemented; the complete list of external endpoints is in §4. Every source
file and build script is in the repository, and the manifest/asset publishing is transparent.
No maintainer review can prove the absence of a backdoor — that is why the audit notes and
reproduction steps are public and independent review is invited.
