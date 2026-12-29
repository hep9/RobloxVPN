# SETUP — rebuild/redeploy/setup guide (v2, 2026-12-27)

> Current installation already exists on this PC. This document is for rebuilding,
> replacing a VPN config, or repairing the installation. It does not contain private keys.
> The old Cloudflare WARP instructions are historical/retired for this use case (WARP's
> GeoExit returns an egress near the real location; Roblox saw SA). The active provider is
> Proton VPN.

## v2.1 — clean installs use the installer (recommended)

For another PC (or to send to someone), use the single distributable installer:
`dist\RobloxVPN-Setup-2.1.0.exe`. It installs .NET/VC++/WireGuard/WebView2 automatically
when missing, copies the app, and opens the Setup assistant (`Launcher.exe --setup`),
which provisions the account/secret/settings/guard/tunnel service, imports+normalizes+tests
the WireGuard config, downloads/installs Roblox into `RobloxEnv`, and guides the one-time
default-browser step and Roblox sign-in. See [DISTRIBUTION.md](DISTRIBUTION.md) and
[USER_GUIDE.md](USER_GUIDE.md). Build it with `build\package.ps1`.

Your own `RobloxVPN.conf` must contain a working `Endpoint` from your VPN provider. The
Setup wizard normalizes the file, keeps endpoints listed in
`# RobloxVPN endpoint alternatives: ...` as fallback candidates, and
`RobloxVpn.Cli.exe test-vpn` tries them automatically. If the test still fails, download a
fresh WireGuard config for a working server and import it from the Setup wizard (or
`RobloxVpn.Cli.exe import-vpn <file>`).

Everything below remains valid for manual rebuilds, custom VPN configs, repair, and for the
existing PC. New helper commands/scripts:

- `RobloxVpn.Cli.exe setup-info` / `setup-apply` / `import-vpn <file>` / `test-vpn` /
  `install-roblox` / `download-roblox` / `verify-assoc` / `assoc-begin` / `assoc-end`.
- `scripts\Install-TunnelService.ps1` — creates/repairs the WireGuard tunnel service
  from `C:\ProgramData\RobloxVPN\config\RobloxVPN.conf` (Manual, stopped).
- `scripts\Uninstall-RobloxVpn.ps1` — used by the installer's uninstaller.

## 0. Prerequisites

- Windows 11 x64, .NET 10 SDK/runtime, administrator rights for the host user.
- WireGuard for Windows installed at `C:\Program Files\WireGuard`.
- Roblox official installed for the environment account:
  `C:\Users\RobloxEnv\AppData\Local\Roblox\Versions\...\RobloxPlayerBeta.exe`.
- Local standard account `RobloxEnv` (SID is in `settings.json`).
- The environment password is stored DPAPI-protected in
  `C:\ProgramData\RobloxVPN\secrets\env-password.dpapi` for the host user. The guard (SYSTEM)
  does not need it; the launcher/CLI (run as the host user, elevated) uses it to launch
  apps in `RobloxEnv`.

## 1. Get a Proton VPN WireGuard config (outside the Gulf)

1. Sign in at `https://account.protonvpn.com` (works on the Free plan).
2. Build a WireGuard configuration (`Downloads → WireGuard configuration`, platform
   Windows) for a free server outside the countries you want to block (the default policy
   forbids Gulf egress).
3. Download the `.conf`. It contains a private key; keep it out of chat/project/git.
4. Install it at `C:\ProgramData\RobloxVPN\config\RobloxVPN.conf` with ACLs allowing only
   SYSTEM and Administrators:
   ```powershell
   $cfg = 'C:\ProgramData\RobloxVPN\config\RobloxVPN.conf'
   Copy-Item <downloaded.conf> $cfg -Force
   icacls $cfg /inheritance:r
   icacls $cfg /grant:r 'SYSTEM:F' 'Administrators:F'
   ```
   The destination directory already has restricted ACLs.

### Required edits before use

1. **Split AllowedIPs.** Replace any line
   `AllowedIPs = 0.0.0.0/0, ::/0` with:
   ```
   AllowedIPs = 0.0.0.0/1, 128.0.0.0/1, ::/1, 8000::/1
   ```
   Why: WireGuard for Windows adds an implicit kill switch when a single-peer tunnel has
   literal `/0`; it blocks host LAN/internet. The guard's `TunnelConfigValidator` rejects
   literal `/0` before starting the tunnel.
2. **Choose the endpoint.** Use the `Endpoint` from your provider's config, e.g.:
   ```
   Endpoint = [2001:db8::10]:51820
   # IPv4 fallback endpoint for this server: 203.0.113.10:51820
   ```
   The IPv6/IPv4 addresses above are documentation examples (RFC 3849 / RFC 5737). Any
   commented alternatives placed in `# RobloxVPN endpoint alternatives:` lines are tried
   by the Setup wizard / `test-vpn`. Keep the provider's `DNS` line unreduced; the app
   appends public fallback DNS servers when needed.
3. Do not add `Table = off` or other changes unless you know what they do.
4. Keep `PersistentKeepalive = 25` (useful for keeping NAT mappings alive).

### Settings

`C:\ProgramData\RobloxVPN\config\settings.json` should contain (non-secret fields):

```json
{
  "environmentUser": "RobloxEnv",
  "environmentSid": "S-1-5-21-...",
  "environmentProfile": "C:\\Users\\RobloxEnv",
  "tunnelName": "RobloxVPN",
  "tunnelService": "WireGuardTunnel$RobloxVPN",
  "tunnelInterface": "RobloxVPN",
  "vpnProvider": "Proton VPN (WireGuard)",
  "requireWarpTrace": false,
  "forbiddenEgressCountries": ["SA","AE","KW","QA","BH","OM","YE","IQ","IR"],
  "associationsConfigured": true,
  "robloxExe": "C:\\Users\\RobloxEnv\\AppData\\Local\\Roblox\\Versions\\...\\RobloxPlayerBeta.exe",
  "version": "2"
}
```

- The file contains no private key. It contains local SID/paths and a diagnostic
  `hostRealIpAtInstall`; keep it local.
- `requireWarpTrace` must be false for Proton (Proton trace shows `warp=off`). For a WARP
  config it would be true.
- `forbiddenEgressCountries` is enforced by `VpnManager.ProbeAsync`; activation fails if
  the egress is in this list.

## 2. Build and deploy

```powershell
git clone https://github.com/hep9/RobloxVPN.git
cd RobloxVPN
dotnet build src\RobloxVPN.sln -c Release
```

Stop the launcher and the guard before copying (the running guard locks `RobloxVpn.Core.dll`):

```powershell
Stop-Service RobloxVpnGuard -Force -ErrorAction SilentlyContinue
$inst = 'C:\Program Files\RobloxVPN'
Copy-Item src\RobloxVpn.Launcher\bin\Release\net10.0-windows\* (Join-Path $inst 'Launcher') -Recurse -Force
Copy-Item src\RobloxVpn.Cli\bin\Release\net10.0-windows\*      (Join-Path $inst 'Cli')      -Recurse -Force
Copy-Item src\RobloxVpn.Guard\bin\Release\net10.0-windows\*    (Join-Path $inst 'Guard')    -Recurse -Force
Copy-Item scripts\*.ps1 (Join-Path $inst 'scripts') -Force
# Audio diagnostics/dormant selector assets (not applied by StartRobloxAsync)
Copy-Item scripts\EnvironmentAudio.ps1 (Join-Path $inst 'scripts') -Force
New-Item -ItemType Directory -Force -Path (Join-Path $inst 'Audio') | Out-Null
Copy-Item third_party\AudioDeviceCmdlets\AudioDeviceCmdlets.* (Join-Path $inst 'Audio') -Force
```

- Or build the single installer instead: `powershell -NoProfile -ExecutionPolicy Bypass
  -File .\build\package.ps1 -Version 2.1.0` (see [DISTRIBUTION.md](DISTRIBUTION.md)).
- Copy the full build output, including `.deps.json`, `runtimeconfig.json`, `RobloxVpn.Core.dll`
  and the `Vanara.*.dll` files. Copying only the `.exe` will fail.
- New in v2.1: `scripts\Install-TunnelService.ps1`,
  `scripts\Uninstall-RobloxVpn.ps1`; the launcher's `--setup` mode and the **Setup /
  Repair** wizard are in the same `RobloxVpn.Launcher.exe`.
- The build emits a known `MSB3277` WindowsBase warning for `RobloxIsoBrowser`; it is
  unrelated and does not mean failure.
- Do not deploy `RobloxIsoBrowser` if it was not rebuilt; it does not depend on the new
  WFP code.

## 3. Install/update the guard service

```powershell
& 'C:\Program Files\RobloxVPN\scripts\Install-GuardService.ps1'
```

The script (elevated):

- creates/updates `RobloxVpnGuard` as a LocalSystem delayed-auto service with SCM failure
  restart (1s/5s/15s);
- sets `WireGuardTunnel$RobloxVPN` and `WireGuardManager` to `Manual`, stops them, and
  clears the tunnel service's failure actions;
- starts the guard. On start the guard runs startup recovery and stays **Idle**; it does
  not start the VPN or arm isolation.

Verify:

```powershell
$cli = 'C:\Program Files\RobloxVPN\Cli\RobloxVpn.Cli.exe'
& $cli guard-status
& $cli status
Get-Service RobloxVpnGuard,'WireGuardTunnel$RobloxVPN',WireGuardManager
Get-NetFirewallProfile | Select Name,DefaultOutboundAction
```

Expected idle: guard Running/Idle; tunnel and manager Stopped/Manual; firewall profiles
Allow; `RobloxEnv` disabled; no WFP filters.

## 4. Environment account / browser association

The environment account, Roblox installation, and default HTTP/HTTPS handler were set up
previously. They remain valid. If Windows resets the association:

1. Stop the guard: `sc.exe stop RobloxVpnGuard` (elevated).
2. Enable the account: `net user RobloxEnv /active:yes`.
3. Sign in or switch to `RobloxEnv`, open Settings → Apps → Default apps, select
   "Roblox Isolated Browser", set HTTP/HTTPS, then sign out.
4. Disable the account: `net user RobloxEnv /active:no`; start the guard:
   `sc.exe start RobloxVpnGuard`.
5. Start a protected session and run `RobloxVpn.Cli.exe check-assoc` to verify.

The launcher's "Initial setup" dialog shows the same steps and the current password
(displayed locally only). The password is random and DPAPI-protected; reset helper:
`scripts\Reset-EnvironmentPassword.ps1`.

`check-assoc` is read-only and refuses to run while the account is disabled (idle). This
is intentional so it can never enable the account by itself.

## 5. Verify protection end-to-end

```powershell
# Full lifecycle (takes ~2-3 min); do not run during a live user session
powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\tests\Test-Isolation.ps1
# Low-level WFP isolation (stops the guard temporarily; host DNS stays up)
powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\tests\Test-FailClosed.ps1
```

Expected: both PASS. Evidence paths and details are in [TESTING.md](TESTING.md).

Manual smoke:

```powershell
& $cli session --app none --max-seconds 60 --quiet   # in a background window
& $cli guard-status                                   # Active, 18 filters, country US
curl.exe -4 -s https://www.cloudflare.com/cdn-cgi/trace
curl.exe -6 -s https://www.cloudflare.com/cdn-cgi/trace
& $cli disarm
```

## 6. Restore / recovery

See [TROUBLESHOOTING.md](TROUBLESHOOTING.md) and [README.md](../README.md). Key commands:

```powershell
& $cli disarm
& $cli cleanup
Restart-Service RobloxVpnGuard
powershell -ExecutionPolicy Bypass -File 'C:\Program Files\RobloxVPN\scripts\Set-KillSwitch.ps1' -Mode Disarm
```

The last command restores only legacy global firewall/DNS state and then invokes
`RobloxVpn.Cli.exe cleanup`; it cannot arm anything.

## 7. Legacy migration notes

- `Set-KillSwitch.ps1` from v1 armed a global firewall default-block. It was replaced;
  `-Mode Arm` exits 1 with a refusal message. The service installer and guard never call
  Arm.
- If `C:\ProgramData\RobloxVPN\state\firewall-state.json` exists on an older machine, the
  guard's startup recovery calls `Set-KillSwitch.ps1 -Mode Disarm -LegacyOnly` to re-enable
  recorded DNS rules, remove the old `RobloxVPN` group rules, restore profile Allow and
  delete the state file. The new code never writes that file.
- WARP backups are secret and obsolete. Do not restore them without:
  1. splitting AllowedIPs,
  2. setting `requireWarpTrace` appropriately (`true` for WARP),
  3. changing `vpnProvider`,
  4. updating `forbiddenEgressCountries`/egress verification.
