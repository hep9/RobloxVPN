# TESTING

The test scripts exercise the per-account WFP isolation, the guard service, the WireGuard
tunnel and the setup pipeline on a real Windows machine.

> These tests change real system state: they stop/start the `RobloxVpnGuard` service, the
> WireGuard tunnel and the `RobloxEnv` account, and temporarily apply WFP filters. Run
> them only on a machine where the app is installed, with a valid WireGuard configuration,
> **while nobody is using a protected session** (no Roblox, no internal browser, launcher
> idle). Always run PowerShell as Administrator.

## How to run

```powershell
git clone https://github.com/hep9/RobloxVPN.git
cd RobloxVPN

# 1) Low-level WFP fail-closed test (stops the guard temporarily; host DNS is never blocked
#    by this test because it uses wfp-hold --no-dns)
powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\tests\Test-FailClosed.ps1

# 2) Full guard lifecycle test (starts/stops real guarded sessions and failures)
powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\tests\Test-Isolation.ps1
```

Both scripts write a report under `C:\ProgramData\RobloxVPN\reports\` by default; pass
`-ReportPath` to save it elsewhere. Both scripts restore the guard to Running/Idle and
ensure the tunnel is stopped and `RobloxEnv` is disabled in `finally`.

The gateway used for host LAN checks is auto-detected from the physical network adapter
(the `RobloxVPN` tunnel adapter is ignored). Pass `-Gateway <ip>` to override it.

Other test scripts (require a working VPN configuration and an installed app):

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\tests\Test-Setup.ps1
powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\tests\Test-AssociationFlow.ps1
```

## What each test covers

### `Test-FailClosed.ps1` — low-level WFP isolation

- Stops the guard temporarily and applies the WFP isolation directly (`wfp-hold --no-dns`).
- Host connectivity baseline: gateway ping, internet ping, DNS, HTTPS, LAN HTTP.
- `RobloxEnv` traffic through the WireGuard tunnel succeeds while the tunnel is up.
- After the tunnel stops, `RobloxEnv` TCP/UDP fails closed (no egress) while the host
  keeps gateway/internet/DNS/HTTPS/LAN access.
- Global Windows Firewall profile defaults are not modified.
- Cleanup removes the WFP objects, stops the tunnel, disables `RobloxEnv`, restores the
  guard service.

### `Test-Isolation.ps1` — full guard lifecycle

- Idle baseline: guard Running/Idle, tunnel stopped/Manual, `RobloxEnv` disabled, no
  `RobloxVPN` WFP filters, global firewall profiles Allow.
- Protected session: guard Active, 18 WFP filters, tunnel up, `RobloxEnv` egress through the
  VPN, `RobloxEnv` loopback IPC works. While active, ICMPv4/ICMPv6 echo is blocked
  machine-wide (fail-closed); host DNS/HTTPS/LAN must keep working while host ping is expected
  to fail. Both ICMP echo block rules must be present.
- Normal stop: everything returns to the idle state.
- Session owner killed: guard detects lost heartbeat and cleans up.
- Tunnel service stopped: environment egress fails closed and session tears down.
- Tunnel adapter disabled: guard detects it and cleans up.
- Guard service stopped normally: teardown removes filters/rules only after confirming zero
  processes owned by the RobloxEnv account remain, then host DNS/HTTPS/ping work.
- Guard process killed (SCM restart + startup recovery): persistent WFP filters (18) and ICMP
  echo rules must survive the crash; startup recovery removes them only after the account is
  disabled and all RobloxEnv processes are stopped; host connectivity verified after recovery.
- Launcher opened without a session: host stays online; no tunnel is started implicitly.

### `Test-Setup.ps1` — setup and provisioning

- `setup-info` JSON snapshot (settings, account, DPAPI secret, guard, WireGuard, tunnel
  service, Roblox, browser, `readyToPlay`).
- Idempotent provisioning (`setup-apply`).
- WireGuard config normalization preview (`vpn-normalize`): split `AllowedIPs`, no literal
  `/0`, endpoint candidates parsed.
- Official Roblox installer download (`download-roblox`) produces a PE executable.
- Short protected session + `verify-assoc`.
- Host connectivity after the session ends.

### `Test-AssociationFlow.ps1` — browser association flow

- Exercises the `assoc-begin` / `assoc-end` flow for registering the built-in
  `RobloxIsoBrowser` as the `RobloxEnv` default HTTP/HTTPS handler (UCPD means the final
  default-app selection is a user-driven Settings step).

### `tests/security` — non-admin security unit tests

- Filesystem: normal file open via handle identity, directory junction rejection, path through
  junction rejected by handle-identity check, atomic write rejects junction parent, no temp
  leftovers; elevated-only pre-created directory ACL/owner test (SKIP when not admin).
- Ed25519 manifests: valid accepted; tampered, expired, future signedAt, unknown key, revoked
  key and overlong lifetime rejected; rotation overlap accepts old+new then rejects the revoked
  old key; repository feeds verify with the pinned production key.
- Run: `dotnet tests\security\bin\x64\Release\net10.0-windows\RobloxVpn.SecurityTests.dll`.

### `Test-NoLeak.ps1` — packet-capture "Proof of No Leak" suite (elevated)

- Captures physical NIC traffic with `pktmon` and checks that a unique plaintext HTTP probe
  marker never appears outside the WireGuard tunnel across: active session
  (IPv4/IPv6/ICMP/DNS), tunnel stop, guard crash with SCM restart disabled + tunnel down
  (persistent WFP/DNS/ICMP protections), WireGuard process kill, and launch-before-readiness;
  includes host connectivity preservation and the elevated security unit tests.
- **Executed and PASSED** (elevated, 2026-12-29 17:26–17:28, on the installed hardened
  build): `RESULT: PASS (41 checks, 0 failures, 0 skips)` and security unit tests
  `RESULT pass=23 fail=0 skip=0`. Evidence:
  `C:\ProgramData\RobloxVPN\reports\no-leak\no-leak-20261229-172602\`. Remaining manual
  scenarios: [NO_LEAK_TESTING.md](NO_LEAK_TESTING.md) and
  [VULNERABILITY_REPORT.md](VULNERABILITY_REPORT.md).

## Expected results

On a machine with a working WireGuard config, the environment account and Roblox set up:

- `Test-FailClosed.ps1`: all checks PASS.
- `Test-Isolation.ps1`: all checks PASS; idle state restored at the end (updated expectations:
  host ping is blocked while active / ICMP echo rules present; host DNS/HTTPS/LAN work).
- `Test-Setup.ps1`: all checks PASS; `readyToPlay=true`.
- `Test-AssociationFlow.ps1`: all checks PASS (the interactive default-app click is manual).
- `Test-NoLeak.ps1`: PASS (41 checks, 0 failures, 0 skips) — elevated evidence recorded
  2026-12-29 17:26–17:28.
- `tests/security`: 25 PASS / 0 FAIL when elevated with a TPM; on a non-elevated
  developer machine with a TPM: 24 PASS / 0 FAIL / 1 SKIP (the elevated-only filesystem test).
  Without a TPM the TPM CNG test is also skipped. Run it via the .NET host
  (`dotnet tests\security\bin\x64\Release\net10.0-windows\RobloxVpn.SecurityTests.dll`) in
  sandboxed shells where a directly launched apphost may have a restricted token.

Free VPN servers can be unavailable or drop egress during a long test run. A timeout in
`VPN egress probe timed out` is a provider/network problem, not proof of a WFP failure; fix
the VPN configuration and re-run. A real isolation failure appears as an explicit FAIL
(for example `RobloxEnv egress succeeded while the tunnel was down`).

## Not tested / open items

- A completely fresh Windows installation without .NET 10 Desktop Runtime, WireGuard,
  WebView2, the `RobloxEnv` account and Roblox — the installer's automatic prerequisite
  download/install and `CreateProfile` from scratch were exercised only in parts, and
  Windows profile creation failed at the OS level on the development machine. This is the
  most important remaining test before broad distribution.
- A real Windows reboot with stale Active state after the final deployment (the guard crash
  test exercises the same startup-recovery path: kill guard → SCM restart → startup
  recovery → idle).
- A real VPN server outage while the tunnel interface remains up (the monitor's egress
  probe failure path is implemented but was exercised only via tunnel service stop and
  adapter disable).
- IPv6 failure on networks without working IPv6 (the active config uses an IPv6 endpoint on
  the development machine; no automatic fallback during a session).
- Real Roblox login and gameplay, including purchases; opening links inside Roblox by
  clicking them; voice chat over a long session.
- Voice-chat audio cut-outs seen with certain default audio devices. Custom audio-device
  selection is not wired into launching Roblox.
- Automatic endpoint fallback during a session (only setup / `test-vpn` try alternatives).
- Wrong-SHA-256 rejection through the GUI update dialog (the code verifies size and SHA-256
  before running the installer; the negative path was not exercised through the UI).
- GitHub raw CDN propagation beyond the observed ~5 minute cache window.
- Long-term stability (days), major Windows updates, third-party security software and
  penetration testing.
- Windows 10 (development/testing was done on Windows 11).

## Diagnostics / logs

- `C:\ProgramData\RobloxVPN\logs\app.log` — `Guard:` lifecycle lines, cleanup reasons
  (`owner-lost`, `tunnel-down`, `service-stop`, `startup-recovery`, …), egress results and
  launch lines.
- `RobloxVpn.Cli.exe guard-status` — phase/flags/filterCount/country/owner state.
- `RobloxVpn.Cli.exe status` — protection, VPN snapshot, guard status, environment
  process/account state. In Idle it deliberately does not probe the host's real egress.
- `RobloxVpn.Cli.exe wfp-hold <seconds> [--no-dns]` — diagnostic only; it applies the WFP
  layer directly and must not be used alongside a live session. Clean it up with `cleanup`
  if interrupted.
- `RobloxVpn.Cli.exe setup-info`, `vpn-normalize <file>`, `audio-list` — additional
  diagnostics.

## Final-verification scripts (added 2026-12-29)

These cover the remaining P0 scenarios and were authored **but not executed** in the non-elevated
editing session. Their status is tracked in [FINAL_VERIFICATION.md](FINAL_VERIFICATION.md); a
prepared script is not a PASS.

```powershell
# Elevated, no user session, working WireGuard config:
#   EnvProcess  – cmd.exe/powershell.exe under RobloxEnv removed by SID sweep before filters go
#   DnsExfil    – direct UDP/TCP sockets to 1.1.1.1:53 / 8.8.8.8:53 with the guard dead, plus pktmon
#   Tamper      – firewall rule changed to Allow; WFP filter deleted; block filter re-added as Permit
#   Blackhole   – local firewall drop of the WireGuard endpoint UDP while Wintun stays Up
powershell -NoProfile -ExecutionPolicy Bypass -File .\tests\Test-FinalVerification.ps1
powershell -NoProfile -ExecutionPolicy Bypass -File .\tests\Test-FinalVerification.ps1 -Scenario Tamper

# Real reboot / forced power interruption (two phases):
#   Arm starts a real protected session and records Active + 18 filters; -Reboot issues a forced
#   restart. Otherwise reboot/power-cut manually, then run Verify after boot. Verify requires
#   OS events 41/6008 for a forced interruption and lastCleanupReason=startup-recovery.
powershell -NoProfile -ExecutionPolicy Bypass -File .\tests\Test-Reboot.ps1 -Phase Arm
powershell -NoProfile -ExecutionPolicy Bypass -File .\tests\Test-Reboot.ps1 -Phase Verify

# Non-destructive helpers (no VPN needed):
powershell -NoProfile -ExecutionPolicy Bypass -File .\tests\Test-PowerShellSyntax.ps1
powershell -NoProfile -ExecutionPolicy Bypass -File .\tests\Test-AuthenticodeSigning.ps1
powershell -NoProfile -ExecutionPolicy Bypass -File .\build\verify-release.ps1 -AllReleases

# Sanitize text/JSON reports into a staging folder (does NOT publish; raw pcaps are excluded):
powershell -NoProfile -ExecutionPolicy Bypass -File .\tests\helpers\Sanitize-Evidence.ps1 `
  -SourceDir 'C:\ProgramData\RobloxVPN\reports\no-leak\<stamp>' -DestDir "$env:TEMP\rvpn-public-evidence"
```

Notes:

- `Test-FinalVerification.ps1` marks selected scenarios that could not start (for example the VPN
  did not reach Active) as **NOT TESTED**, and a completed scenario with any failed check as
  **FAIL**. Evidence (`report.txt`, `results.json`, pcapng/txt when pktmon is available) is written
  under `C:\ProgramData\RobloxVPN\reports\final-verification\<stamp>\`.
- `Test-Reboot.ps1 -Phase Verify` never reports a forced interruption unless Windows logged an
  unexpected-shutdown event after the Arm time. A clean restart is accepted only with either
  `startup-recovery` or an already-clean state.
- `wfp-tamper <0..17> [delete|permit]` is a CLI diagnostic used only by the tamper test. It
  mutates RobloxVPN's own WFP filters and requires elevation; never use it outside a test.
