# SECURITY — v2 per-account isolation (2026-12-27)

> The previous global kill switch (firewall default outbound = Block for the whole PC) is
> retired. It must not be reintroduced. Host internet/LAN must keep working even if the
> VPN fails.

## Threat model

Protected:
- Accident or policy failure that lets Roblox / the internal browser reach the internet
  outside the VPN.
- VPN/server/unexpected tunnel failure leaking environment traffic.
- Program termination (launcher, CLI session, guard, tunnel service), an adapter being
  disabled, a reboot with stale state, or a stale armed session.
- A VPN exit country that policy forbids (the Gulf list).
- The environment account being usable while no protected session is active.

Not protected against:
- A local administrator (any admin) who deliberately changes services, WFP,
  firewall or files. The environment is not a security boundary against the host admin.
- A malicious/compromised VM/hypervisor/firmware/kernel.
- A compromised VPN provider or a provider that logs traffic.
- Full file-system isolation: this is a standard Windows account with file ACLs, not a VM.
  `RobloxEnv` could read world-readable/shared files (e.g. on `D:`), but not
  `C:\Users\<host-user>` or `C:\ProgramData\RobloxVPN` (SYSTEM/Administrators ACLs).
- Coercing Roblox itself to behave; Roblox is trusted to use the blocked network paths.

## Guarantees of the current design

1. **Host networking is not filtered by RobloxVPN.** Windows Firewall profile defaults
   stay `Allow`; the DNS allow rule `CoreNet-DNS-Out-UDP` stays enabled; no rules are added
   to the `RobloxVPN` group. Removing the tunnel service/interface immediately returns the
   host to direct internet/LAN. v2 has no "host restore" button because nothing is blocked.
2. **Fail-closed for RobloxEnv TCP/UDP.** While a session is active, WFP permits the
   `RobloxEnv` SID to send TCP/UDP only over the WireGuard tunnel interface LUID and
   blocks all other TCP/UDP. Two additional persistent permits allow **loopback only**
   (local IPC needed by Roblox); loopback stays on this machine and is not an egress path.
   The account filters are persistent, so they survive a guard crash until recovery. If
   the tunnel is stopped or its interface is disabled, the tunnel permit no longer matches
   and environment internet/LAN traffic fails closed.
3. **DNS only through the tunnel while active.** WFP permits port 53 only on the tunnel
   interface and blocks it elsewhere. The DNS filters are non-persistent, owned by the
   guard's WFP engine handle; if the guard process dies they disappear immediately so the
   host's DNS is never left blocked. On guard restart, startup recovery stops the
   environment and cleans the persistent account filters.
4. **Short-lived protection.** The tunnel is Manual and starts only on an explicit session;
   the guard itself is delayed-auto only for stale-state recovery. Normal stop, app close,
   launcher kill, tunnel/adapter failure, guard service stop and Windows shutdown all
   trigger cleanup. Startup recovery handles reboot/crash remnants and legacy firewall
   state.
5. **Account state.** `RobloxEnv` is disabled when idle and enabled only during an `Active`
   session. The guard's idle sweep re-disables it. `check-assoc` is read-only and refuses
   to run while the account is disabled.
6. **Egress country policy.** Before activating, the guard probes the egress through the
   VPN and rejects any country in `forbiddenEgressCountries` (`SA, AE, KW, QA, BH, OM, YE,
   IQ, IR` currently). The same check runs during monitoring; a policy violation tears the
   session down. For Proton `warp=off` is expected; `requireWarpTrace` is false.
7. **WireGuard implicit kill-switch prevention.** `TunnelConfigValidator` rejects configs
   with literal `0.0.0.0/0` or `::/0` in `[Peer] AllowedIPs`. The active config uses
   `0.0.0.0/1, 128.0.0.0/1, ::/1, 8000::/1`. This is required for host LAN/internet to
   remain usable on Windows.
8. **Secrets.** `RobloxVPN.conf` (WireGuard private key) and
   `secrets/env-password.dpapi` live under `C:\ProgramData\RobloxVPN` with
   SYSTEM/Administrators-only ACLs. They are never logged by the project. Logs contain
   public egress IPs and errors only. Any legacy WARP backup config is also secret and
   unused.

## Important tradeoffs and residual risks

### Host internet goes through the VPN while a session is active
WireGuard's half-default routes are machine-wide. During an active session both the host
and `RobloxEnv` use the VPN for internet traffic; LAN on-link traffic stays direct. The
host is therefore online but its public egress is the VPN (US). This is the cost of
per-account isolation without a VM. If the VPN server goes dark while the interface stays
up, the host may be temporarily blackholed until the guard's egress probe fails twice
(about 2–6 s) and it stops the tunnel. Tested failures were tunnel service stop and adapter
disable (detected in <1 s and ~5 s respectively); a real dead server was not tested.
Stopping the tunnel or the guard removes the routes/visibility and the host falls back to
its physical default route.

### DNS is global while active
Windows DNS Client sends DNS as SYSTEM, so WFP cannot match it to `RobloxEnv`. The design
forces DNS through the tunnel and blocks DNS off-tunnel for all users while active. Host
DNS is restored when the guard stops or dies (dynamic DNS filters). If the guard crashes
while a session was active, the persistent account filters remain, but env processes could
still use the host DNS for a short window until SCM restarts the guard and startup
recovery stops them. This window is a deliberate tradeoff for never leaving host DNS
blocked.

### ICMP is not per-account-filtered
WFP attributes ICMP echo to SYSTEM; `ALE_USER_ID` filters do not block ICMP from
`RobloxEnv`. Roblox/WebView2 do not use ICMP. A hostile environment process could in
theory exfiltrate via ICMP; this is not in the current threat model.

### The guard is not a hypervisor
This is not Windows Sandbox/Hyper-V. A kernel compromise or admin on the host defeats it.
File isolation is account ACL-based.

### DNS-over-HTTPS / other encrypted DNS
Host applications can use DoH/DoT (443/853) through the tunnel while active; that is still
tunnel traffic. Environment processes are blocked TCP/UDP except via the tunnel interface,
so DoH from `RobloxEnv` is likewise tunnel-only. There is no guarantee about what a remote
service sees inside the tunnel (that is the provider's trust domain).

### Provider trust
Your VPN provider can see connection metadata and plaintext DNS if it chooses. Verify your
provider's privacy policy and terms. Providers can change server availability, IPs, or
terms at any time; free servers are often volatile. No automatic endpoint fallback is
implemented during an active session.

### Wide-open WFP account permit for the tunnel interface
The permit allows `RobloxEnv` TCP/UDP on the tunnel interface for all destinations. That
is intentional: the tunnel itself is the only egress. It does not allow direct egress.
The separate loopback permits allow only local loopback IPC for `RobloxEnv`; they are not
an internet/LAN path. Without them Roblox fails at startup (`Failed to download or apply
critical settings`) even though curl/WinINet to the CDN succeeds through the tunnel.
If the tunnel interface is compromised, the block condition still applies to
non-tunnel, non-loopback interfaces.

## Incident history (why the old design was unsafe)

On 2026-12-27 the old launcher armed a **global** kill switch: every Windows Firewall
profile was set to `DefaultOutboundAction = Block`. When the VPN failed/was stopped, the
host lost internet and LAN (including pings to the gateway). Manually setting the profile
back to Allow was not enough while WireGuard's own implicit kill switch (triggered by a
literal `/0` in AllowedIPs for a single-peer tunnel) was active; stopping the WireGuard
services cleared it. v2 removes both mechanisms:
- no global firewall defaults are changed;
- no literal `/0` AllowedIPs; the guard refuses such a config;
- no host firewall restoration is needed because there is no host block.

`Set-KillSwitch.ps1` is kept only to restore host state left by the old version if
`state/firewall-state.json` exists; it can never arm.

## Recovery / operational safety

- Normal stop: Stop Environment/close launcher, or `RobloxVpn.Cli.exe disarm` / `stop-env`.
- Emergency: `RobloxVpn.Cli.exe cleanup` (no DPAPI needed). It asks the guard (if running)
  to stop, then stops environment processes, disables the account, removes WFP objects
  standalone, stops the tunnel, enforces Manual start types, restores legacy firewall
  state, and clears state files.
- Guard hung/stopped: `Restart-Service RobloxVpnGuard`. Startup recovery runs.
- Old global restore: `Set-KillSwitch.ps1 -Mode Disarm` (also invokes CLI cleanup).
- Never leave `wfp-hold` (diagnostic) or a manual tunnel running alongside a real session.
- `Test-Isolation.ps1` and `Test-FailClosed.ps1` manage the guard/tunnel themselves; do
  not run them during a live user session.

## Verification

- Run `tests/Test-Isolation.ps1` and `tests/Test-FailClosed.ps1` on your machine to verify
  the lifecycle and the fail-closed behavior. See [TESTING.md](TESTING.md).
- Tested on the development machine: host and RobloxEnv IPv4/IPv6 egress were observed
  through the allowed VPN exit; host LAN/ping worked; firewall profiles stayed Allow;
  Roblox and the built-in browser launched as RobloxEnv and were stopped on session end.
- Not tested: a real Windows reboot after final deployment (simulated with guard crash +
  SCM restart + startup recovery), Roblox login/gameplay, a real VPN server blackhole, a
  real dead IPv6 path, and open-ended long-term stability.
