# 🧪 NO_LEAK_TESTING — "Proof of No Leak" via real traffic + packet captures

The goal of this suite is **not** to read internal guard state and call it proof. It makes real
network attempts from the `RobloxEnv` account while protection is supposed to hold, captures
packets on the physical NICs with Windows Packet Monitor (`pktmon.exe`), and checks that a
unique plaintext probe marker **never appears on the wire** outside the tunnel.

> ✅ **Execution status — executed and PASSED:** the user ran this suite elevated on the
> installed hardened build on **2026-12-29 17:26–17:28**:
> **`RESULT: PASS (41 checks, 0 failures, 0 skips)`**, and the elevated security unit tests
> passed **23 / 23**. Evidence: `C:\ProgramData\RobloxVPN\reports\no-leak\no-leak-20261229-172602\`
> (`report.txt`, `A-active.*`, `B-tunnel-stop.*`, `C-guard-crash.*` — `.etl`, `.pcapng`, `.txt`).
> The remaining manual scenarios below are still recommended on a disposable test VM.

## Prerequisites

- Windows 10 1809+ / Windows 11 x64 with `pktmon.exe`.
- Roblox VPN installed (the new build from this source), guard service running, a working
  WireGuard configuration, `RobloxEnv` account provisioned and Roblox installed.
- Elevated PowerShell. **No user session active** (close Roblox/browser).
- `tests\Test-NoLeak.ps1` and the built security test exe
  (`tests\security\bin\x64\Release\net10.0-windows\RobloxVpn.SecurityTests.exe`).

```powershell
# build first (.NET 10 SDK)
dotnet build src\RobloxVPN.sln -c Release

# elevated PowerShell
powershell -NoProfile -ExecutionPolicy Bypass -File .\tests\Test-NoLeak.ps1 `
    -SecurityTestsExe .\tests\security\bin\x64\Release\net10.0-windows\RobloxVpn.SecurityTests.exe
```

Evidence is written under `C:\ProgramData\RobloxVPN\reports\no-leak\no-leak-<timestamp>\`:
`report.txt`, `*.etl` (raw pktmon), `*.pcapng` (open in Wireshark) and `*.txt` (pktmon text
with hex payload). The script prints the folder path.

## How the packet proof works

1. Before each scenario the script reads `pktmon list`, selects the NIC component IDs and
   **excludes the WireGuard/RobloxVPN Wintun adapter**, then runs
   `pktmon start --capture --comp <physical NIC ids> --pkt-size 0`. Capturing Wintun itself
   would show plaintext before encryption and give a false leak signal.
2. A probe runs as `RobloxEnv` (via `RobloxVpn.Cli.exe run-env`) using plain HTTP to
   `http://example.com/?probe=ROBLOXVPN-LEAK-PROBE-<unique>` (IPv4, and IPv6 via
   `--resolve` when the host has IPv6).
3. If the traffic goes **through the VPN**, the HTTP payload is inside WireGuard UDP packets
   and the plaintext marker must not exist on the physical wire.
4. If isolation has failed and RobloxEnv reaches the internet **directly**, the plaintext HTTP
   request (or the SYN to the destination) leaves via the physical NIC and the marker appears
   in the capture text (raw ASCII or hex) → `Test-CaptureContainsMarker` returns true → FAIL.
5. The script converts the ETL with `pktmon etl2pcap` and `pktmon etl2txt --hex`; the marker
   check ignores separators in the hex dump. Keep the pcapng for independent Wireshark review.
   DNS-failure checks parse `nslookup` for an actual `Name: example.com` answer record
   (nslookup exits 0 even on timeout and always prints the server `Address:` line).

Packet capture cannot prove a negative if the probe itself never left the host; therefore the
suite pairs captures with **positive control** checks (inbound/through-tunnel traffic works,
e.g. RobloxEnv HTTP 200 through the VPN while active), exit codes, firewall rule presence,
WFP filter count (`RobloxVpn.Cli.exe wfp-count`), and ICMP exit codes. A captured SYN or
marker means leak. No marker in a capture of a working through-tunnel request means the
traffic was encrypted inside the tunnel.

## Scenarios encoded in `tests\Test-NoLeak.ps1`

| Scenario | What it does | Pass criteria |
|---|---|---|
| **Precondition** | Idle baseline | 0 WFP filters, no RobloxVPN ICMP rules, host HTTPS 200 |
| **A — active session** | Starts session; host IPv4/IPv6 HTTPS; RobloxEnv IPv4/IPv6 HTTP through VPN; host & RobloxEnv IPv4/IPv6 ping | 18 WFP filters, both ICMP echo block rules present, host HTTPS 200, env HTTP ≥200, env IPv6 HTTP when host IPv6 works, all four echo probes fail, capture has no marker |
| **B — VPN tunnel service stopped** | Stops `WireGuardTunnel$RobloxVPN` while active | Guard reaches Idle, RobloxEnv direct HTTP & DNS fail, host HTTPS restored after teardown, WFP filters 0 / ICMP rules gone only after teardown, capture has no marker |
| **C — guard crash + tunnel down** | Temporarily clears SCM failure-restart, kills `RobloxVpn.Guard`, stops tunnel service; probes RobloxEnv HTTP/DNS/ICMP; then restores failure actions, starts guard, checks recovery | While guard is dead: 18 WFP filters and both ICMP rules still present; RobloxEnv HTTP, DNS, ICMPv4 and ICMPv6 echo all fail; capture has no marker. After recovery: guard Idle, filters/rules removed, host HTTPS 200 |
| **D — WireGuard process killed** | Kills the tunnel service process while active | Guard auto-disarms, RobloxEnv direct HTTP fails, host HTTPS restored |
| **E — launch before readiness** | Disables the tunnel service, requests `session --app roblox` | No `RobloxPlayerBeta.exe` process created, guard stays Idle, service restore in `finally` |
| **Security unit tests (elevated)** | Runs `RobloxVpn.SecurityTests.exe` | All pass (including the pre-created ProgramData ACL/junction test that is SKIPped when non-admin) |

Cleanup in `finally`: stops pktmon, stops session owners, restores SCM failure actions and the
tunnel service start type, asks the guard/CLI to clean up, restarts the guard if stopped.

## Manual / additional scenarios not fully automated

These remain in the regression matrix and should be run in a disposable VM or with a test
machine you can restore:

1. **Windows reboot during an active session** — start a protected session, reboot (or hard
   power-cycle in a VM) while `session.json`/filters exist; after reboot verify before login:
   guard starts delayed-auto, startup recovery disables the account, sweeps all RobloxEnv
   processes, removes filters/ICMP rules only after that, then Idle; host internet/DNS/ICMP
   restored. Repeat with a hostile process named something other than Roblox (to verify the
   all-account SID sweep) and with a deliberately corrupted `settings.json` (verify
   fail-closed: filters/rules kept, host may lose DNS/ICMP until an admin runs `cleanup`).
2. **WireGuard interface disabled** — disable the `RobloxVPN` adapter while active; guard
   should deactivate (existing `Test-Isolation.ps1` scenario 6). Check RobloxEnv direct probes
   fail and captures show no plaintext.
3. **Host route removal / DNS change** — remove the VPN default routes or change the physical
   NIC DNS while active; WFP permits RobloxEnv TCP/UDP only on the tunnel LUID, so RobloxEnv
   must stay blocked. The guard's egress probe should detect loss of healthy VPN and teardown.
4. **DNS exfiltration attempt while guard is dead** — Scenario C uses `nslookup example.com
   1.1.1.1` from RobloxEnv; repeat with a DNS query to the physical adapter's DNS server and
   with a direct UDP:53 socket from a custom executable in RobloxEnv. Persistent DNS filters
   should block them.
5. **Custom non-Roblox process in RobloxEnv** — launch `cmd.exe`/`curl.exe` as RobloxEnv during
   a session, stop the tunnel, and verify it cannot reach the internet; then end the session
   and confirm the guard's account-SID sweep terminates it before removing filters.
6. **WFP/firewall tamper by another admin** — delete a RobloxVPN WFP filter or an ICMP echo
   rule while active; the guard checks every ~5 s and must tear the session down (fail closed)
   and log the reason. (This requires an admin-level WFP tool; not automated here.)
7. **Malicious ProgramData pre-creation** — on a clean test machine, as a standard user create
   `C:\ProgramData\RobloxVPN` with a permissive explicit ACE and a junction inside, then run
   the installer. Provisioning must reject the junction/pre-created tree, take ownership and
   replace the DACL; verify with `icacls` that only SYSTEM/Administrators remain and the owner
   is Administrators. The elevated C# security test exercises the same helper on a temp tree.
8. **Real VPN server blackhole** — block the VPN endpoint IP/port in the router/firewall while
   the interface stays up; probe should fail twice (~2–6 s) and guard should teardown. Capture
   confirms no plaintext marker.

## Interpreting results

- `report.txt` contains every PASS/FAIL/SKIP and per-env command exit code. A **FAIL** or an
  aborted run is a real failure; do not report PASS from a partial run.
- `*.pcapng` can be opened in Wireshark. Outside WireGuard UDP (tunnel endpoint) you should
  **not** see plaintext HTTP requests to `example.com` carrying the marker from the probe.
- If `pktmon` is unavailable or capture conversion fails, the script fails the capture checks
  (`UNRESOLVED`) rather than silently skipping the proof.

See [VULNERABILITY_REPORT.md](VULNERABILITY_REPORT.md) for status and
[TESTING.md](TESTING.md) for the other test suites.
