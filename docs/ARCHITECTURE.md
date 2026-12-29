# ARCHITECTURE — RobloxEnv isolation (v2, 2026-12-27)

> This document describes the **current** architecture (per-account WFP isolation with a
> guard service). The earlier global-firewall design is retired; see the README.
> Public overview and recovery steps: [README.md](../README.md).

## 1. Goals

1. The host user (an administrator) keeps normal internet and LAN access **at all times**.
2. Roblox and the internal browser run as the standard local account `RobloxEnv`.
3. `RobloxEnv` has no direct internet path: all TCP/UDP must leave through the WireGuard
   tunnel. Off-tunnel traffic is blocked.
4. Protection is short-lived and self-healing: it exists only while a session owner and
   the tunnel are healthy; closing, crashing, stopping or rebooting cleans everything.
5. The VPN must not exit in a forbidden country (the Gulf list in `settings.json`).

## 2. Components

```
┌──────────────────────────────────────────────────────────────────────────────┐
│ Host user (administrator, elevated UI/CLI)                                   │
│                                                                              │
│  RobloxVpn.Launcher (WinForms)                 RobloxVpn.Cli session         │
│  ├─ decodes DPAPI environment password          ├─ same orchestrator          │
│  ├─ starts Roblox/browser as RobloxEnv          ├─ used by CLI/tests          │
│  └─ writes owner-<pid> heartbeat every 2s       └─ writes owner-<pid> heartbeat │
│            │  JSON request/response files in state\ipc                        │
│            ▼                                                                  │
│  RobloxVpnGuard  (Windows service, LocalSystem, delayed-auto)                 │
│  ├─ GuardService.cs  (state machine, monitor, recovery)                       │
│  ├─ WFP isolation (WfpIsolation.cs)                                           │
│  ├─ VpnManager (WireGuard startup/stop, handshake, egress policy probe)       │
│  ├─ EnvironmentAccount (enable only when Active; disable otherwise)            │
│  └─ EnvironmentProcessManager (stop/kill environment-owned programs)           │
│            │                                                                  │
│            ├─ WireGuardTunnel$RobloxVPN (Manual)  ──► VPN provider server    │
│            └─ WFP "RobloxVPN Isolation" sub-layer                             │
└──────────────────────────────────────────────────────────────────────────────┘
                    │
        RobloxPlayerBeta / RobloxIsoBrowser / WebView2 (RobloxEnv)
```

Important: the **only** firewall-like enforcement is the per-account WFP sub-layer. The
Windows Firewall profile defaults are never changed by v2 (they remain `Allow`).

## 3. Session ownership, IPC and state

- A session owner is the elevated process that requested protection: the WinForms launcher
  or a `RobloxVpn.Cli.exe session` process.
- The owner writes `C:\ProgramData\RobloxVPN\state\owner-<pid>.heartbeat.json` every
  ~2 seconds with its PID, process start time (UTC) and update time. Each potential owner
  has its own file, so an idle launcher cannot overwrite a CLI session's heartbeat. The
  guard reads only the current owner's file; a legacy single-file heartbeat is accepted
  as a compatibility fallback for an older running launcher.
- The owner sends a `GuardRequest` JSON to `state\ipc\<id>.req.json` and polls for
  `state\ipc\<id>.rsp.json`. The state directory is ACL-restricted to SYSTEM/Administrators.
  Commands: `status`, `activate`, `deactivate`.
- The guard persists `state\session.json` for phases `Starting`, `Active`, `Stopping`.
  Existence of this file after a crash/reboot is the signal for startup recovery.
- The guard also runs an **idle sweep** every 10 seconds: stops any environment-owned
  processes, disables `RobloxEnv`, removes stale WFP objects, stops a stray tunnel and
  enforces Manual start types.

### Owner validation

The guard accepts `activate` only if:

- the owner PID exists and its process start time matches the request (within 3s),
- the heartbeat file matches the same PID/start time and is < 15s old at activation
  (< 20s during monitoring).

After activation, killing the owner or losing its heartbeat makes the guard clean up.

## 4. Activation (arm) sequence

1. Validate request and owner identity.
2. Set state `Starting`, persist session file.
3. Stop managed environment programs; disable the `RobloxEnv` account.
4. Set `WireGuardTunnel$RobloxVPN` and `WireGuardManager` to Manual; stop the manager.
5. Validate `RobloxVPN.conf` (reject literal `0.0.0.0/0` or `::/0` in AllowedIPs).
6. Start the tunnel.
7. Wait for service Running, adapter up, fresh WireGuard handshake, and a successful
   egress probe through `https://www.cloudflare.com/cdn-cgi/trace`.
   `VpnManager` checks `warp=on` only if `requireWarpTrace` is true (false for Proton) and
   rejects any egress country in `forbiddenEgressCountries`.
8. Resolve the tunnel interface LUID (`ConvertInterfaceAliasToLuid`).
9. Apply WFP isolation for that LUID and verify all 18 filters exist.
10. Re-check owner liveness/heartbeat.
11. Enable `RobloxEnv`.
12. Set phase `Active`; return a status snapshot and VPN probe result.

The launcher then starts Roblox or the internal browser as `RobloxEnv` using the DPAPI
password. If application launch or association checks fail, the orchestrator stops the
session.

## 5. WFP isolation details

Class: `src/RobloxVpn.Core/WfpIsolation.cs` (Vanara.PInvoke.FwpUClnt, MIT).

- Provider and sub-layer names: `RobloxVPN Isolation`.
- Layer: `FWPM_LAYER_ALE_AUTH_CONNECT_V4` and `_V6`.
- **Account filters** (persistent; 10 = two layers × TCP/UDP × permit/block, plus two
  loopback permits):
  - Condition `FWPM_CONDITION_ALE_USER_ID` matches a security descriptor granting access
    to the `RobloxEnv` SID.
  - Permit filter weight is higher than block weight; permit requires
    `FWPM_CONDITION_IP_LOCAL_INTERFACE == tunnel LUID` plus protocol.
  - Block filter matches the account and protocol only, so any connection whose local
    interface is not the tunnel is blocked.
  - **Loopback permit** (one per IPv4/IPv6) matches the account plus
    `FWPM_CONDITION_FLAGS` with `FWP_CONDITION_FLAG_IS_LOOPBACK`. Roblox needs local
    loopback IPC; without these it fails with `Failed to download or apply critical
    settings` even though curl/WinINet to the CDN works. Loopback is on-machine only and
    is not an egress path.
- **DNS filters** (persistent; 8 = two layers × TCP/UDP × permit/block):
  - Permit requires tunnel LUID + remote port 53 + protocol.
  - Block matches remote port 53 + protocol for all other interfaces.
  - They are persistent fail-closed filters: a guard crash keeps DNS blocked until recovery
    disables RobloxEnv, stops all its processes, and then removes the filters (or an admin
    runs `cleanup`).
- **ICMP echo policy:** WFP attributes ICMP echo to SYSTEM, so a per-account filter cannot
  match it. `IcmpEchoBlocker` adds persistent Windows Firewall outbound rules blocking
  ICMPv4 Echo Request (type 8) and ICMPv6 Echo Request (type 128) machine-wide while a
  session is active; the guard verifies them and removes them only after RobloxEnv is empty.
- The provider/sub-layer are created inside the apply transaction and removed on cleanup.
- The account SID comes from `settings.environmentSid`.
- Verification (`IsApplied`) uses `FwpmFilterGetByKey0` for all 18 deterministic filter
  keys. A missing filter is treated as a failure; the monitor stops the session.

### Why DNS is global while a session is active

The Windows DNS Client service performs DNS as a service (SYSTEM), so WFP cannot attribute
a DNS query to `RobloxEnv` via `ALE_USER_ID`. To prevent off-VPN DNS, DNS is forced onto the
tunnel interface and blocked on other interfaces for the duration of protection. Host DNS
therefore goes through the tunnel while a session is active. DNS filters are persistent and
removed only after RobloxEnv is disabled and all its processes are gone (or by explicit
admin cleanup); if the guard is down they stay fail-closed until recovery. This is a
documented tradeoff.

### Roblox loopback requirement

Roblox uses local loopback IPC during startup (and for WinINet/WinHTTP helpers). Blocking
loopback for `RobloxEnv` causes the immediate error `Failed to download or apply critical
settings` / `HttpError: Unknown`, even though `curl` and WinINet probes to Roblox's CDN
succeed through the tunnel. The two persistent loopback-permit filters are therefore part
of the isolation design; they allow only on-machine loopback, never LAN or internet.

### Known WFP limitation

ICMP is attributed to SYSTEM on Windows, so the per-account filter does not block ICMP from
`RobloxEnv`. Roblox and WebView2 do not require ICMP. TCP/UDP—the traffic that matters—is
covered.

## 6. WireGuard and host routing

- The tunnel interface is `RobloxVPN`; service is `WireGuardTunnel$RobloxVPN`.
- `AllowedIPs` **must** use half-default routes:
  `0.0.0.0/1, 128.0.0.0/1, ::/1, 8000::/1`.
  - With a single peer and literal `0.0.0.0/0`/`::/0`, WireGuard for Windows enables an
    implicit firewall kill switch that blocks all traffic outside the tunnel, including
    host LAN and host internet. That was one cause of the 2026-12-27 incident.
  - `TunnelConfigValidator` rejects literal `/0` before the guard starts the tunnel.
- While a session is active, the half-routes send host **internet** traffic through the
  VPN; the on-link LAN route (for example `192.168.1.0/24`) still uses the physical adapter, so LAN
  (gateway ping, local HTTP, etc.) works.
- When the tunnel service stops or the adapter is disabled, the half-routes disappear and
  the host returns to its physical default route. No firewall default-block exists to
  keep the host offline.
- Endpoint: use the `Endpoint` from your own VPN provider's WireGuard config (IPv4 or
  IPv6). Any endpoints listed in commented `# RobloxVPN endpoint alternatives:` lines are
  tried by the Setup wizard / `test-vpn`.
- DNS for the tunnel: the DNS server(s) from the provider's config (for example
  `10.2.0.1`).

## 7. Monitoring and self-healing

`GuardService.MonitorAsync` runs in the 200ms loop (under a semaphore):

| Check | Interval | Failure action |
|---|---|---|
| Owner process alive + heartbeat fresh | ~1s | stop env, disable account, remove WFP, stop tunnel |
| Tunnel service Running + adapter Up + LUID matches | ~0.5s | same |
| WireGuard handshake age ≤ 180s | ~3s | same |
| All 18 WFP filters present | ~5s | same |
| Egress probe via Cloudflare trace (2s timeout) | ~2s, 2 consecutive failures | same |
| Idle sweep (env processes/account/WFP/tunnel) | ~10s while Idle | remove leftovers |

`DeactivateCoreAsync` order: stop environment programs → disable account → remove WFP →
dispose engine → stop tunnel (Manual) → clear session/heartbeat → phase Idle. The host was
never blocked, so there is no host firewall restoration step.

### Startup recovery / autostart

- `RobloxVpnGuard` is installed as delayed-auto **only** so it can recover a stale state
  after a reboot or guard crash. It does not start the VPN or isolation by itself.
- On startup it: restores any legacy global firewall state (`Set-KillSwitch.ps1 -Mode
  Disarm -LegacyOnly`), stops environment programs, disables the account, removes WFP
  objects, stops the tunnel and sets it Manual, stops/sets `WireGuardManager` Manual,
  deletes stale session/heartbeat files and IPC files, and enters Idle.
- SCM failure recovery for the guard: restart after 1s, 5s, 15s.
- Tunnel failure actions are cleared by the installer; the tunnel never restarts
  implicitly. The guard is the only component that starts it.

### Windows service shutdown

`OnStop` and `OnShutdown` cancel the loop, wait for cleanup, and the loop's finally block
runs `DeactivateCoreAsync("service-stop")`. If power is lost before cleanup, the next
startup recovery removes stale objects and stops the tunnel.

## 8. UI and CLI

- **Launcher** (`src/RobloxVpn.Launcher/MainForm.cs`): dark theme, no global kill-switch
  status bar, no host-restore button. It displays per-account isolation and a footer with
  the VPN provider. A background heartbeat timer writes its own `owner-<pid>` file every 2s;
  buttons call the same
  `ProtectionOrchestrator` methods as the CLI. The UI auto-stops when all environment apps
  have been closed for a grace period (or when a launch fails to produce an app).
- **CLI** (`src/RobloxVpn.Cli/Program.cs`):
  - `status`, `guard-status`, `vpn`, `find-roblox`, `check-assoc`, `env-dump`,
    `run-env`, `wfp-hold`.
  - `arm`/`start-roblox`/`open-browser` spawn an independent `session` owner process.
  - `session --app none|roblox|browser [--url ...] [--max-seconds N]` runs the owner in
    the foreground.
  - `disarm`/`stop-env` → `StopEnvironmentAsync` (full stop).
  - `cleanup` → emergency cleanup that does not need DPAPI: guard deactivate (if running),
    stop env, disable account, remove WFP standalone, stop tunnel, set Manual, restore
    legacy firewall state, clear files.
- **Settings** (`settings.json`) include `environmentUser`, `environmentSid`,
  `tunnelService`, `tunnelInterface`, `vpnProvider`, `requireWarpTrace`,
  `forbiddenEgressCountries`, Roblox/browser paths. It contains no private key.
- **Audio endpoints:** Roblox uses the `RobloxEnv` account's Windows default playback and
  recording devices. The current launcher does **not** change them; `settings.json` has no
  audio-device fields and `StartRobloxAsync` does not call the audio helper. A prototype
  selection flow (`AudioDeviceService`/`AudioSettingsForm`/`EnvironmentAudio.ps1` plus
  AudioDeviceCmdlets in `C:\Program Files\RobloxVPN\Audio`) exists for diagnostics/future
  work but is not wired into starting Roblox. Reason: setting a default in the helper's own
  `CreateProcessWithLogonW` logon session did not persist to the RobloxEnv logon session
  that launched Roblox.

## 9. Files

| Path | Purpose |
|---|---|
| `src/RobloxVpn.Guard/GuardService.cs` | service state machine, monitor, IPC, recovery |
| `src/RobloxVpn.Core/WfpIsolation.cs` | WFP provider/sub-layer/filters |
| `src/RobloxVpn.Core/GuardProtocol.cs` | IPC models/state/heartbeat/client |
| `src/RobloxVpn.Core/AudioDeviceService.cs` | audio endpoint listing/apply (dormant; `audio-list` diagnostic) |
| `src/RobloxVpn.Core/ProtectionOrchestrator.cs` | launcher/CLI front-end |
| `src/RobloxVpn.Core/VpnManager.cs` | WireGuard start/stop/probe |
| `src/RobloxVpn.Core/TunnelConfigValidator.cs` | rejects literal `/0` AllowedIPs |
| `src/RobloxVpn.Core/EnvironmentAccount.cs` | enable/disable/read env account |
| `src/RobloxVpn.Core/LegacyCleanup.cs` | legacy global-firewall restoration only |
| `scripts/Set-KillSwitch.ps1` | compatibility restore entry point; never arms |
| `scripts/Install-GuardService.ps1` | installs guard + Manual tunnel/manager |
| `tests/Test-FailClosed.ps1` | low-level WFP fail-closed test |
| `tests/Test-Isolation.ps1` | full guard lifecycle acceptance test |
| `scripts/EnvironmentAudio.ps1` | audio endpoint list/apply helper (not wired into Roblox start) |
| `src/RobloxVpn.Launcher/AudioSettingsForm.cs` | dormant audio selector UI (not exposed) |
| `third_party/AudioDeviceCmdlets` | MIT AudioDeviceCmdlets module (audio diagnostics) |
| `src/RobloxVpn.Core/SetupService.cs` | first-run provisioning/repair, VPN import+test, Roblox auto-install, guided browser association |
| `src/RobloxVpn.Core/VpnConfigHelper.cs` | single-peer WireGuard config normalization and endpoint alternatives |
| `src/RobloxVpn.Launcher/SetupForm.cs`, `SetupDialogs.cs` | in-app setup/repair wizard (`Launcher --setup`, Settings button, auto-open when setup incomplete) |
| `scripts/Install-TunnelService.ps1` | creates/repairs the WireGuard tunnel service from the imported config |
| `scripts/Uninstall-RobloxVpn.ps1` | installer/uninstaller cleanup (services, WFP, ProgramData) |
| `packaging/RobloxVPN.iss`, `build/package.ps1` | single-file installer build (Inno Setup + prerequisite downloads) |

## 11. Distribution and setup assistant (v2.1)

```
RobloxVPN-Setup-<version>.exe  (Inno Setup, sendable single file)
   ├─ installs .NET 10 Desktop Runtime / VC++ x64 only when missing (downloaded, SHA-256 pinned)
   ├─ bundles + installs WireGuard MSI (when missing) and WebView2 bootstrapper (when missing)
   ├─ stops old guard/tunnel/launcher, copies app to C:\Program Files\RobloxVPN
   └─ post-install: RobloxVpn.Launcher.exe --setup
          │
          ▼
RobloxVpn.Launcher --setup  /  Settings button  /  auto-detected missing setup
   ├─ SetupForm → SetupService.ProvisionAsync (account/secret/settings/ACLs/guard/tunnel)
   ├─ import WireGuard .conf → VpnConfigHelper.Normalize → tunnel service → TestVpnAsync
   │     TestVpnAsync = short guard session (owner heartbeat), handshake/egress/country policy,
   │     tries alternative IP:port endpoints found in peer comments
   ├─ Download + run official RobloxPlayerInstaller.exe as RobloxEnv (guard stopped temporarily)
   ├─ guided default-browser step (guard stopped, temp password, register ProgId, rotate, restore)
   └─ verify association inside a short protected session (optional)
```

- The installer contains no VPN private key and no DPAPI secret. Each recipient imports
  their own WireGuard config; the config is normalized on the target.
- `SetupService` is idempotent and repairs a stopped guard, missing/incorrect
  `settings.json`, missing DPAPI secret (password reset), missing Users-group membership
  and the tunnel service. It refuses to run while a protected session is active.
- The launcher opens SetupForm instead of MainForm when `SetupService.IsSetupRequired()`
  is true (missing settings/secret/account/guard/WireGuard/VPN config/Roblox), and MainForm's
  Load starts a stopped guard so interrupted setup self-heals on the next launch/boot.
- The default browser is optional after v2.1: `StartRobloxAsync` no longer fails when the
  internal browser is not the environment default. Roblox login opens in whatever browser
  the RobloxEnv account uses (Edge fallback), which is still covered by the per-account
  WFP filters because isolation is keyed to the account SID, not the application.
- One interactive step remains unavoidable: Windows UCPD blocks programmatic changes of the
  HTTP/HTTPS default handler, so the wizard offers a temporary-password guided flow
  (`BeginBrowserAssociationAsync` → user switches to RobloxEnv → Settings → Default apps →
  `CompleteBrowserAssociationAsync` rotates the password, disables the account and restarts
  the guard). Killing the wizard mid-way leaves the guard stopped/account enabled until the
  next launcher start or boot, which restores the safe idle state.

## 10. Data/log paths

- Config: `C:\ProgramData\RobloxVPN\config\` (`settings.json`, secret `RobloxVPN.conf`).
- Secrets: `C:\ProgramData\RobloxVPN\secrets\env-password.dpapi` (DPAPI, host user
  account).
- State: `C:\ProgramData\RobloxVPN\state\` (`session.json`, `owner-<pid>.heartbeat.json`, `ipc\`).
- Log: `C:\ProgramData\RobloxVPN\logs\app.log` (includes `Guard:` lines).
- Install: `C:\Program Files\RobloxVPN\{Launcher,Cli,Guard,Browser,scripts}`.

All `ProgramData\RobloxVPN` directories are ACL-restricted to SYSTEM and Administrators.
