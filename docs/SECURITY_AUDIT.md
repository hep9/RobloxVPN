# 🧾 SECURITY_AUDIT — maintainer code review (2026-12-29)

This document records a **manual static review** of the Roblox VPN source, focused on the
areas an outside reviewer would ask about first: WFP isolation, the LocalSystem guard
service, VPN verification, the updater, and packaging/PowerShell scripts. It lists what
was checked, what was changed as a result, and what still needs independent verification.

> **Independence / scope:** this review was performed by the project maintainer with the
> help of an AI coding assistant. It is **not** an independent third-party audit, not a
> penetration test and not a proof that no backdoor exists. No dynamic WFP/tunnel tests were
> re-run during this review (the installed guard on the development machine was left
> untouched); the functional test scripts remain in `tests/` for anyone to run. See
> [SECURITY.md](SECURITY.md) §5.

## 1. 🗂️ Scope

| Area | Files reviewed |
|---|---|
| WFP isolation | `src/RobloxVpn.Core/WfpIsolation.cs`, `TunnelConfigValidator.cs` |
| Guard service / IPC | `src/RobloxVpn.Guard/GuardService.cs`, `GuardProtocol.cs`, `scripts/Install-GuardService.ps1` |
| VPN start/verify | `src/RobloxVpn.Core/VpnManager.cs`, `VpnConfigHelper.cs` |
| Updates | `src/RobloxVpn.Core/UpdateService.cs`, `src/RobloxVpn.Cli/Program.cs` (update), `src/RobloxVpn.Launcher/UpdateDialog.cs`, `scripts/Update-RobloxVpn.ps1`, `AppInfo.cs` |
| Setup / downloads | `src/RobloxVpn.Core/SetupService.cs`, `SecretStore.cs`, `EnvironmentAccount.cs`, `NativeMethods.cs` (environment launcher/process sweep) |
| Packaging / build | `build/package.ps1`, `build/publish-github.ps1`, `packaging/RobloxVPN.iss`, `scripts/*.ps1`, bundle hashes in `vendor/`, `third_party/` |
| Network exposure | `git grep` for URLs, `HttpClient`, `WebClient`, `Process.Start`, `powershell`, `cmd.exe`, download APIs, `FromBase64String`, etc. |

Method: read the code paths end to end, follow all network/process launches, check integrity
verification, and compare documentation claims with the implementation. No obfuscated or
packed code is present.

## 2. ✅ What was verified (summary)

| # | Check | Result |
|---|---|---|
| 1 | Per-account WFP filters use `ALE_USER_ID` SID + tunnel interface LUID, protocol, permit>block weight; loopback flag permit; DNS port 53 tunnel-only; **all 18 filters persistent**; machine-wide ICMPv4/ICMPv6 echo block rules; transactional replacement; full set verified after apply | ✅ Implemented; ICMP/persistent changes are part of the P0 hardening round (see VULNERABILITY_REPORT.md) |
| 2 | Host firewall profile defaults are never set to Block; `Set-KillSwitch.ps1 -Mode Arm` refuses; DNS/ICMP protections are persistent and removed only after RobloxEnv is confirmed empty | ✅ Verified in code (P0 hardening round; elevated runtime tests pending) |
| 3 | Guard activation requires live owner PID + matching start time + fresh heartbeat; state machine serialized with a semaphore; no listening socket/HTTP/RPC server | ✅ Verified in code |
| 4 | Teardown order: disable account → sweep processes → remove WFP → stop tunnel → sweep again; startup recovery is fail-closed | ✅ Verified in code |
| 5 | Monitor checks owner, tunnel service, adapter, unchanged interface LUID, handshake < 180 s, all 18 filters present, egress probe (2 consecutive failures → teardown) | ✅ Verified in code |
| 6 | VPN probe uses `https://www.cloudflare.com/cdn-cgi/trace` with `UseProxy=false` (no system proxy bypass), requires handshake + adapter + successful probe, enforces forbidden exit countries | ✅ Verified in code |
| 7 | WireGuard config is rejected if `AllowedIPs` contains literal `0.0.0.0/0` or `::/0`; config import is size-limited (64 KB) and normalized | ✅ Verified in code |
| 8 | Update manifest validation: schema, product, channel, semver, 64-hex SHA-256, http(s) URL, `.exe`, 2 GB cap; download to `.part`; size + SHA-256 verified before move; helper re-verifies SHA-256 before silent install | ✅ Verified in code (hardened further, see §4) |
| 9 | Manual `update --file` requires a SHA-256 (previously optional) | ✅ Fixed |
| 10 | Unused Downloads/Desktop/OneDrive installer scanner (dead code) removed | ✅ Fixed |
| 11 | Roblox installer must be validly Authenticode-signed by Roblox Corporation before running (download and manual pick) | ✅ Added |
| 12 | Inno Setup auto-download in `package.ps1` verified by pinned SHA-256 + Authenticode signature | ✅ Fixed |
| 13 | .NET 8 EOL: solution moved to .NET 10 LTS; installer downloads .NET 10 Desktop Runtime 10.0.16 with pinned SHA-256 | ✅ Fixed / built with SDK 10.0.405 |
| 14 | Secrets: DPAPI password + WireGuard private key stored only under `C:\ProgramData\RobloxVPN` with SYSTEM/Administrators ACLs; `RobloxVPN.conf` never logged; no bundled keys | ✅ Verified in code / repository scan |
| 15 | Scripts avoid string-interpolated shell arguments where user input could reach them; PowerShell helper scripts receive arguments via `ArgumentList` | ✅ Verified (a few local admin-controlled settings strings are quoted; see §6) |
| 16 | External endpoints limited to GitHub feed/releases, Cloudflare trace, roblox.com download, VPN endpoint, DNS diagnostic, optional user-clicked links | ✅ Verified by `git grep`; documented in [SECURITY.md](SECURITY.md) §4 |
| 17 | Vendor binaries: WireGuard MSI signed (WireGuard LLC), WebView2 bootstrapper signed (Microsoft), `wgcf.exe` SHA-256 matches upstream v2.3.1; hashes recorded | ✅ Verified |
| 18 | No telemetry/analytics/crash upload, no browser cookie/password reading, no hidden encoded commands (`-EncodedCommand`, `FromBase64String` only for DPAPI/API base64) | ✅ Verified by grep/manual review |

## 3. 🛡️ WFP isolation review (`WfpIsolation.cs`)

- **Layers:** `FWPM_LAYER_ALE_AUTH_CONNECT_V4` and `_V6` are used for both address families.
- **Account permit (4 filters):** conditions are
  `ALE_USER_ID` = security descriptor granting only the `RobloxEnv` SID (`D:(A;;CC;;;<sid>)`),
  `IP_LOCAL_INTERFACE` = tunnel LUID, `IP_PROTOCOL` = TCP or UDP. Weight `0xF000000000000000`.
  These only allow TCP/UDP whose outgoing interface is the WireGuard tunnel.
- **Account block (4 filters):** same user SID + protocol, no interface condition, weight
  `0x1000000000000000`. Because the permit has higher weight than the block inside the same
  sub-layer, traffic on the tunnel matches the permit; everything else from `RobloxEnv`
  matches the block. The four filters cover IPv4/IPv6 × TCP/UDP and are persistent.
- **Loopback permit (2 filters):** user SID + `FWP_CONDITION_FLAG_IS_LOOPBACK` all-set.
  Loopback stays on-machine and is required by Roblox's local IPC; it is not an egress path.
- **DNS filters (8):** remote port 53 + protocol (+ tunnel LUID for permit). They apply to all
  accounts because Windows DNS Client sends queries as SYSTEM. They are **persistent**
  (fail-closed); after a guard crash, recovery removes them only after confirming zero
  RobloxEnv processes remain. `IsApplied` checks all 18 keys while active.
- **ICMP echo (supplemental firewall rules):** WFP attributes echo to SYSTEM, so
  `IcmpEchoBlocker` blocks ICMPv4 type 8 / ICMPv6 type 128 machine-wide via persistent
  Windows Firewall rules while active; monitor verifies; teardown removes only after
  RobloxEnv is empty. Raw-socket ICMP types require admin (outside threat model).
- **Atomicity:** apply runs inside a WFP transaction; on failure it aborts and throws; the
  guard catches activation failure and runs teardown.
- **Cleanup:** `DeleteFiltersAndProviderObjects` deletes every filter key, the sublayer and
  the provider; cleanup uses the same keys, so no leftover stale `RobloxVPN` filters remain.
- **Kill-switch avoidance:** `TunnelConfigValidator` rejects literal `/0` AllowedIPs so
  WireGuard for Windows does not install its implicit host-wide block.
- **Known limits (by design, documented):** no per-account ICMP block; DNS is machine-wide
  while active; guard crash leaves persistent account filters blocking TCP/UDP but removes
  persistent DNS filters until SCM restarts the guard and recovery confirms the environment
  is empty. See SECURITY.md §6.

**Conclusion:** the implementation matches the described per-account isolation. No path was
found for `RobloxEnv` TCP/UDP to bypass the tunnel through this code. The remaining caveats
are the documented DNS/ICMP/privilege limitations, not hidden bypasses.

## 4. 🔧 Changes made as a result of this review

| Finding | Severity | Change |
|---|---|---|
| Inno Setup installer was downloaded with `curl` and executed without checking a hash or signature (`build/package.ps1`) | Supply-chain / high (build machine) | Pin SHA-256 `A5499293…30E8C` and require a valid Authenticode signature from **Pyrsys B.V.** before running; a cached file is re-verified and re-downloaded if it fails. Pinned hash matches the official GitHub release asset digest. |
| Unused `UpdateService.FindLocalInstaller` scanned Downloads/Desktop/OneDrive for `RobloxVPN-Setup-*.exe` (dead code, contradicted docs) | Attack surface / low | Removed the method and its helper (`GetUpdateDirectories`, `GetKnownDownloadsFolder`, `GetKnownFolderPath` P/Invoke). GUI updates come only from the manifest feed. |
| Manual `update --file` accepted an installer with only a version-info `ProductName` check (helper's `ExpectedSha256` was optional) | Spoofing / medium | `StartUpdateHelper`, `Update-RobloxVpn.ps1` and the CLI now require a valid 64-hex SHA-256; a missing/invalid hash aborts before the installer runs. Manifest/GUI updates always pass the manifest SHA-256. |
| Roblox installer was checked only for size and MZ header | Supply chain / medium | Added `AuthenticodeVerifier` (WinVerifyTrust + signer subject check): the installer must have a valid trusted signature from **Roblox Corporation**. Checked after download and again before launch (also for manually picked files). |
| Guard IPC request `Id` became a response filename without validation | Defense-in-depth / low (IPC dir is admin-only) | Accept only a 32-hex id that equals the request file's base name; otherwise delete the file. Removes any path-separator/traversal possibility. |
| .NET 8 reached end of support (Nov 2026) | Runtime support / medium | All projects target `net10.0-windows`; `ProtectedData` and `ServiceController` packages moved to 10.0.16; installer downloads .NET 10 Desktop Runtime **10.0.16** with pinned SHA-256 and checks for `10.*`; docs/notices updated. |
| Manual `--file` docs/handling | Docs | CLI help/README/UPDATES explain that `--sha256` is required for `--file`. |

The source snapshot was built with .NET SDK **10.0.405** (temporary local install):
`Build succeeded — 0 errors` (known `CS9191`/`MSB3277` code warnings only). A local,
**unpublished** installer build (`2.5.10-dev`) also compiled successfully with Inno Setup
6.7.4 using the .NET 10 output. The Authenticode helper was tested against the cached
official Roblox installer (valid, signer Roblox Corporation → accepted), the Inno Setup
6.7.4 installer (valid, signer Pyrsys B.V. → accepted for that signer, rejected for
Roblox), and unsigned `wgcf.exe`/missing files (rejected). The Inno Setup 6.7.4
hash/signature were verified locally before pinning. The WFP/tunnel tests were not
re-executed in this review to avoid disturbing the installed guard on the development
machine; their scripts are unchanged apart from gateway auto-detection.

## 5. 📦 Packaging and PowerShell review

- `packaging/RobloxVPN.iss`: installs per-machine under `C:\Program Files\RobloxVPN`;
  writes nothing to user-writable paths except standard Inno temp files. Downloads .NET 10
  Desktop Runtime and VC++ only when missing, with SHA-256 pinned in
  `DownloadTemporaryFile`. Bundled WireGuard MSI (signed by WireGuard LLC) and WebView2
  bootstrapper (signed by Microsoft) are extracted when missing. Uninstall runs the
  uninstaller script; it keeps `RobloxEnv` and Roblox data by design.
- `build/package.ps1`: publishes framework-dependent x64 apps with `dotnet publish`, stages
  scripts/licenses, compiles with Inno Setup, writes `.sha256` and the channel manifest.
  Inno Setup auto-download is now hash+signature verified (§4). It has no network access
  beyond downloading Inno Setup and NuGet packages via `dotnet publish`.
- `build/publish-github.ps1`: reads `GITHUB_TOKEN` from `-Token`/env/user env; never writes
  it to disk or prints it. Default repo is `hep9/RobloxVPN`; the legacy mirror repository
  `hep9/RobloxVPN-Releases` was retired on 2026-12-30 (`-LegacyRepo` defaults to empty). It
  creates/updates releases and verifies the published manifest and asset anonymously. The
  script can publish if invoked with a token; there is no CI auto-publish wired in this
  repository.
- `scripts/Update-RobloxVpn.ps1`: single-instance mutex; requires `.exe`, version-info
  product name and (now mandatory) valid SHA-256; waits for the parent; runs the installer
  with fixed silent arguments; relaunches the launcher.
- `scripts/Install-GuardService.ps1`, `Install-TunnelService.ps1`,
  `Register-EnvironmentBrowser.ps1`, `Reset-EnvironmentPassword.ps1`,
  `Uninstall-RobloxVpn.ps1`, `Set-KillSwitch.ps1`, `EnvironmentAudio.ps1`: reviewed by grep
  for dangerous patterns; they run as admin, use system executables with argument arrays,
  and operate on fixed service/account names. `Set-KillSwitch.ps1` can only restore legacy
  firewall state, never arm global blocking.
- Config/secret writes use DPAPI (`ProtectedData`, current-user scope) and `File.Move`
  atomic writes with ACL restrictions (`icacls /inheritance:r /grant:r SYSTEM/Administrators`).
  `C:\ProgramData\RobloxVPN` is ACL-restricted to SYSTEM and Administrators by provisioning.
- External prerequisites: .NET 10 runtime installer and VC++ redistributable are fetched
  over HTTPS with pinned SHA-256; WebView2 bootstrapper and WireGuard MSI are bundled and
  vendor-signed. `wgcf.exe` is bundled and matches upstream v2.3.1's SHA-256
  (`e222fd94…1dcc`). Vendor/third-party hashes are in `vendor/SHA256SUMS.txt` and
  `third_party/SHA256SUMS.txt`.

## 6. ⚠️ Accepted risks and hardening backlog

1. **LocalSystem service / local admin trust:** required by design (WFP, services, account
   management). A local admin can change anything; this project is not a defense against a
   malicious admin. Guard IPC is admin-only files, no network listener.
2. **Unsigned installer:** no code-signing certificate yet. Users should verify SHA-256 or
   build from source ([VERIFYING_RELEASES.md](VERIFYING_RELEASES.md)).
3. **GitHub update-channel trust:** TLS/GitHub account/repo compromise or builder-token
   compromise could publish a malicious update. No offline signature on manifests yet.
4. **DNS/ICMP/guard-crash windows:** see SECURITY.md §6; these are inherent to user-mode
   per-account WFP on Windows without a kernel driver/VM.
5. **Not a VM:** file isolation is account ACL-based; shared/world-readable files remain
   readable.
6. **Pre-existing ProgramData directory ownership:** provisioning restricts ACLs of
   `C:\ProgramData\RobloxVPN` to SYSTEM/Administrators, but a hard guarantee against a
   standard user who pre-created that directory before installation would also require
   taking ownership/replacing the DACL and rejecting reparse points. This is recommended as
   the next installer hardening step and has not been reworked in this review (install on a
   trusted, administrator-controlled machine until then).
7. **No independent audit yet:** this review cannot prove the absence of a backdoor. Treat
   the project as transparent open source, not as certified software.

## 7. 🧪 How to reproduce the checks

```powershell
# 1) List every network endpoint and process-execution sink in the source
git grep -n -I -E 'https?://|HttpClient|WebClient|Process\.Start|powershell|cmd\.exe|EncodedCommand' -- src build scripts packaging

# 2) Build from source (.NET 10 SDK)
dotnet build src\RobloxVPN.sln -c Release

# 3) Verify an installer's SHA-256 against a release
Get-FileHash .\RobloxVPN-Setup-2.5.9.exe -Algorithm SHA256

# 4) Check bundled vendor hashes and signatures
Get-FileHash .\vendor\wireguard\wireguard-amd64-1.1.1.msi -Algorithm SHA256
Get-AuthenticodeSignature .\vendor\wireguard\wireguard-amd64-1.1.1.msi
Get-AuthenticodeSignature .\vendor\webview2\MicrosoftEdgeWebview2Setup.exe
```

For runtime proof run `tests/Test-FailClosed.ps1` and `tests/Test-Isolation.ps1` while idle
(see [TESTING.md](TESTING.md)). For the full security model and residual limitations see
[SECURITY.md](SECURITY.md).
