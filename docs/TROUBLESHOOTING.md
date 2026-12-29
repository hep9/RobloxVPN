# TROUBLESHOOTING — v2 per-account isolation (2026-12-27)

> The old global kill switch is retired. If you have instructions from an older
> conversation that say to "arm the kill switch" or that the host's firewall profiles
> should be `Block`, those instructions are obsolete. `Set-KillSwitch.ps1 -Mode Arm` now
> refuses to run.

## 30-second health check

```powershell
$cli = 'C:\Program Files\RobloxVPN\Cli\RobloxVpn.Cli.exe'
& $cli guard-status
& $cli status
Get-Service RobloxVpnGuard,'WireGuardTunnel$RobloxVPN',WireGuardManager | Select Name,Status,StartType
Get-NetFirewallProfile | Select Name,DefaultOutboundAction
Get-NetFirewallRule -Group 'RobloxVPN' -ErrorAction SilentlyContinue
Get-LocalUser RobloxEnv | Select Name,Enabled
```

Healthy Idle state:
- Guard Running, phase Idle, isolationApplied=false, filterCount=0.
- Tunnel Stopped/Manual; WireGuardManager Stopped/Manual.
- Firewall Domain/Private/Public = Allow; no `RobloxVPN` group rules.
- `RobloxEnv` disabled.
- `C:\ProgramData\RobloxVPN\reports\wfp-failclosed-test.log` and
  `isolation-lifecycle-test.log` show PASS.

## Host internet/LAN appears blocked

This is no longer caused by the normal design. Check in this order:

1. **Verify the firewall profiles are still Allow.**
   ```powershell
   Get-NetFirewallProfile | Select Name,DefaultOutboundAction
   ```
   If they are Block, the host may have legacy state or another program changed them.
   Run the restored legacy script (it cannot arm):
   ```powershell
   powershell -ExecutionPolicy Bypass -File 'C:\Program Files\RobloxVPN\scripts\Set-KillSwitch.ps1' -Mode Disarm
   ```
   That script restores recorded DNS rules and profile Allow from the old
   `state\firewall-state.json`, removes old `RobloxVPN` firewall rules, then calls
   `RobloxVpn.Cli.exe cleanup`.
2. **Check WireGuard's implicit kill switch.** If `AllowedIPs` in
   `C:\ProgramData\RobloxVPN\config\RobloxVPN.conf` contains literal `0.0.0.0/0` or `::/0`
   for a single peer, WireGuard for Windows adds its own firewall that blocks LAN/internet.
   Replace it with:
   ```
   AllowedIPs = 0.0.0.0/1, 128.0.0.0/1, ::/1, 8000::/1
   ```
   The guard refuses to start the tunnel with literal `/0`, so check for this if you edited
   the config manually. Stop `WireGuardTunnel$RobloxVPN` after fixing.
3. **Stop the tunnel.** In the new design no global firewall block exists, so stopping
   the tunnel restores the physical default route:
   ```powershell
   Stop-Service 'WireGuardTunnel$RobloxVPN' -Force
   ```
   If this fixes the host, the problem was the tunnel's route or WireGuard's implicit
   kill switch, not the RobloxVPN guard.
4. **Check guard/WFP leftovers:**
   ```powershell
   & $cli cleanup
   Restart-Service RobloxVpnGuard
   ```
   `cleanup` removes WFP objects, stops the tunnel, disables the environment account,
   restores legacy state, and does not require DPAPI.
5. If host LAN/ping is still broken with the tunnel stopped and profiles Allow, the
   cause is outside this project (adapter/route/third-party firewall/VPN driver). Check
   `Get-NetAdapter`, `route print`, `Get-NetFirewallProfile`, and any installed VPN
   clients (Proton VPN app, VPN Unlimited TAP, etc.).

## VPN location still shows the Gulf / a forbidden country

- The guard refuses to activate if `VpnManager` probe returns a country in
  `settings.json → forbiddenEgressCountries` (`SA, AE, KW, QA, BH, OM, YE, IQ, IR`). Check
  `guard-status.lastError` and `app.log` for `Egress country '..' is blocked by policy`.
- Cloudflare WARP free is **not** suitable for this goal: its GeoExit deliberately returns
  an egress IP geolocated near the user's real location (previously `loc=SA` while
`warp=on`). A typical config uses a Proton VPN free US server and exits US.
- Verify manually during an active session:
  ```powershell
  curl.exe -4 -s https://www.cloudflare.com/cdn-cgi/trace
  curl.exe -6 -s https://www.cloudflare.com/cdn-cgi/trace
  ```
  Check `loc=` on both. If not US/outside-Gulf, get a new Proton WireGuard config for an
  allowed country, split the AllowedIPs, and replace `RobloxVPN.conf` (then restart the
  guard/tunnel). See SETUP.md.
- WARP's old config backup under `C:\ProgramData\RobloxVPN\backup-20261227-1608` is not
  used and would be rejected by the guard if it still had literal `/0`. Do not copy it
  back.

## Session refuses to activate

Look at `guard-status` (`lastError`, `phase`) and the `Guard:` lines in `app.log`. Common
causes:

| Symptom | Cause / fix |
|---|---|
| `The session owner process is not running` / `heartbeat is missing or stale` | The owner exited before activation or the heartbeat stopped. Start from the launcher or `session` again; check the owner PID. |
| `A protected session is already active (owner PID …)` | Another launcher/CLI session owns protection. Stop it first (`& $cli disarm` or close the launcher). |
| `The guard service is not running` | Start it: `Start-Service RobloxVpnGuard` (or reinstall with the install script). Status/stop commands do not auto-start it. |
| `VPN is not ready: …` / `VPN egress probe timed out` | See the next section (endpoint/connectivity). |
| `Egress country 'SA' is blocked by policy` | VPN exit is in the forbidden list; change provider/server/endpoint. |
| `The WireGuard config uses a literal 0.0.0.0/0 …` | Split AllowedIPs to the half-routes; do not start the tunnel with `/0`. |
| `VPN tunnel service ... is not installed` | Run `scripts\Install-GuardService.ps1`; confirm the `WireGuardTunnel$RobloxVPN` service exists. |
| `The guard is busy transitioning state` | Retry briefly; a transition/cleanup is in progress. |
| `The environment account is disabled` from `check-assoc` | Expected in idle. Associations are verified only during a protected session; or stop the guard and enable the account temporarily for manual setup (README). |

## VPN has no handshake / probe timeout

Check:

```powershell
& 'C:\Program Files\WireGuard\wg.exe' show RobloxVPN
Get-Content 'C:\ProgramData\RobloxVPN\config\RobloxVPN.conf' |
  Where-Object { $_ -match 'Endpoint|AllowedIPs|DNS' }
```

- `latest handshake` should be recent (< 3 minutes) and `transfer` should show received
  bytes. If `transfer: 0 B received`, the server/endpoint is not answering.
- Free-server endpoints change or stop responding. If `wg show` gets no handshake, compare
  the active `Endpoint =` in `RobloxVPN.conf` with your provider's current config (and with
  any commented alternatives) and switch to a reachable one.
- To try the fallback manually (only if you know the endpoint is reachable):
  1. Ensure the guard is idle and not starting anything.
  2. Edit `RobloxVPN.conf` and replace the active `Endpoint =` line with
     `Endpoint = <your-endpoint-host>:51820` from your provider.
  3. Keep `AllowedIPs` split.
  4. `Start-Service 'WireGuardTunnel$RobloxVPN'` then `wg show RobloxVPN` to check for a
     handshake; `Stop-Service 'WireGuardTunnel$RobloxVPN'` when done.
5. Start protection with the green button, wait for the verified state, then press Start Roblox
   from the Roblox tile/sidebar; the guard verifies egress before enabling the account.
- Check the host has working IPv6 if using the IPv6 endpoint:
  `curl.exe -6 -s -o NUL -w "%{http_code}" https://www.cloudflare.com/cdn-cgi/trace`.
- Proton free server IPs/keys can change. If neither endpoint works, generate a new Proton
  WireGuard config in `account.protonvpn.com` for a free server outside the Gulf and split
  its AllowedIPs before installing it.
- The guard's `EnsureReadyAsync` can restart the tunnel once on failure. Activation can
  take up to ~90s in bad network conditions; the launcher/CLI shows the failure and the
  host stays online.

## Roblox or the internal browser does not start

- `RobloxVpn.Cli.exe find-roblox` should print the installed `RobloxPlayerBeta.exe`.
- `RobloxVpn.Cli.exe check-assoc` only works while a protected session is active (the
  account is enabled by the guard). If it reports the environment account is disabled,
  that is expected in idle.
- The default browser association for `RobloxEnv` is one-time UCPD-protected; the launcher
  Settings dialog explains it. To redo it manually:
  ```powershell
  sc.exe stop RobloxVpnGuard
  net user RobloxEnv /active:yes
  # sign in as RobloxEnv, set Roblox Isolated Browser as HTTP/HTTPS default, sign out
  net user RobloxEnv /active:no
  sc.exe start RobloxVpnGuard
  ```
- Check `app.log` for `Roblox launch failed`/`Browser launch failed`. Both go through the
  DPAPI password; run the CLI as the host user (elevated) and do not delete
  `secrets\env-password.dpapi`.
- The environment account is disabled in idle by design. Start a protected session first.

## Roblox shows "Failed to download or apply critical settings" / `HttpError: Unknown`

- This was a real bug in the first v2 build: WFP blocked Roblox's **local loopback IPC** even
  though `curl`/WinINet to `clientsettingscdn.roblox.com` succeeded through the tunnel.
  The current build adds 2 persistent loopback permits (IPv4/IPv6); the guard must report
  `filterCount` = **18** while Active.
- If `filterCount` is 16, an older Guard/Core build is deployed. Rebuild and copy all three
  components (Launcher/Cli/Guard) after stopping the guard, then start it.
- Verify with `tests\Test-Isolation.ps1` (the check `RobloxEnv loopback IPC works`).
- Check the client log under `C:\Users\RobloxEnv\AppData\Local\Roblox\logs\<...>_last.log`
  for `Failed to download or apply critical settings` / `Critical failure fetching flags`.
  See [TESTING.md](TESTING.md) for the test matrix.
- Do not "fix" this by allowing LAN or disabling WFP; only loopback is needed and is safe.

## تقطيع المايك/السماعة داخل RobloxEnv (الوضع الحالي: افتراضي النظام)

- Roblox يستخدم **افتراضي حساب RobloxEnv** في ويندوز (جهاز التشغيل والمايك الافتراضيان
  للحساب). المشغّل لا يفرض أجهزة صوت (حقول `audio*` غير موجودة في `settings.json`)، وزر
  الإعدادات يرجع لتعليمات إعداد المتصفح.
- في بعض إعدادات المايك/السماعة ظهرت أخطاء `SharedFmodRecording::update failed` في سجل
  RobloxEnv مع تقطيع في voice chat، بينما فحوص شبكة الصوت STUN كانت سليمة. السبب المحتمل
  محلي و**المشكلة ما زالت مفتوحة** إذا استمر التقطيع مع الافتراضي.
- جُرّب اختيار جهاز صوت مخصص عبر `AudioDeviceCmdlets`، لكن الإعداد لم يثبت في جلسة دخول
  RobloxEnv التالية (كل تشغيل عبر `CreateProcessWithLogonW` جلسة منفصلة). لذلك أُلغي ربط
  اختيار الصوت ببدء Roblox.
- أدوات التشخيص: `RobloxVpn.Cli.exe audio-list` و`scripts\EnvironmentAudio.ps1` ووحدة
  `AudioDeviceCmdlets` في `C:\Program Files\RobloxVPN\Audio` (غير موصولة ببدء Roblox).
- إن أردت متابعة المشكلة: شغّل Roblox عبر الحارس (VPN أولاً)، ادخل voice chat، ثم راجع
  أحدث سجل داخل `C:\Users\RobloxEnv\AppData\Local\Roblox\logs` بحثاً عن
  `SharedFmodRecording` و`RbxTransportStunPopProbe`، وسجّل إن كان الفشل من المايك المحلي
  أم من اتصال الصوت. لا تغيّر جهاز RobloxEnv قبل حل مسألة ثبات الافتراضي بين جلسات الدخول.
- لمزيد من التشخيص راجع [TESTING.md](TESTING.md) وسجل `app.log`.

## CLI session dies with `owner-lost` while the launcher is open

- Older builds wrote one shared `owner-heartbeat.json`; an idle launcher could overwrite a
  CLI session's heartbeat and the guard would stop the CLI session.
- The current build writes `state\owner-<pid>.heartbeat.json` per potential owner and the
  guard reads only the current owner's file (with a legacy-file fallback for an older
  running launcher). Rebuild/redeploy if you see this with the old file.

## Guard service missing/stopped or after an update

```powershell
# Deploy the latest binaries first (stop the service so Core.dll/Guard dlls are not locked)
Stop-Service RobloxVpnGuard -Force
Copy-Item ...\Guard\bin\Release\net10.0-windows\* 'C:\Program Files\RobloxVPN\Guard' -Recurse -Force
& 'C:\Program Files\RobloxVPN\scripts\Install-GuardService.ps1'
```

The install script recreates the service (delayed-auto, SCM restart 1s/5s/15s), sets
WireGuardTunnel and WireGuardManager to Manual, stops them, and clears the tunnel's
failure actions. On start the guard runs startup recovery and stays Idle; it does not arm.

Copying only the exe is not enough: copy the Core/Vanara DLLs from the build output too.

## WFP artifacts remain / "isolation missing" appears

- Run `& $cli cleanup` (removes WFP objects standalone, stops tunnel, disables account).
- `Restart-Service RobloxVpnGuard`; startup recovery removes stale WFP objects and clears
  stage files.
- The guard's idle sweep also checks every ~10s.
- Do not leave `RobloxVpn.Cli.exe wfp-hold N` running alongside a real session; it applies
  the WFP layer directly and is for tests. If an interrupted hold leaves persistent
  filters, `cleanup` removes them.
- Check with:
  ```powershell
  & $cli guard-status   # filterCount should be 0 in Idle
  ```

## `arm` appears to hang in automation

`RobloxVpn.Cli.exe arm` spawns a hidden `session` owner process that holds the session.
When launched from a harness/pipe that waits for stdout EOF, the child can keep the pipe
open and the harness may wait. This is not a normal-console problem. For scripts/jobs use:

```powershell
& $cli session --app none --max-seconds 120 --quiet
```

or the explicit `Start-OwnerSession` pattern in `tests\Test-Isolation.ps1`. The child exits
when the guard deactivates or `--max-seconds` elapses.

## `RobloxEnv` is disabled when idle

Expected. The environment account is enabled only by the guard during an Active session.
The idle sweep re-disables it. Do not "fix" this by leaving it enabled; it is part of the
isolation. For a one-time manual setup, temporarily stop the guard and enable it, then
disable it and restart the guard.

## Status output shows the host's real IP

That was an older issue (probing egress while idle). v2's `status` only probes the VPN when
the guard reports an Active, isolated, tunnel-up session. In Idle it returns `service
status=Stopped` and no egress IP. `RobloxVpn.Cli.exe vpn` is an explicit diagnostic that
will probe; do not confuse it with the normal status.

## Setup assistant / installer (v2.1)

- **SmartScreen warning when running RobloxVPN-Setup-*.exe:** the installer is not code-signed.
  Choose *More info → Run anyway*. Verify the SHA-256 printed by `build\package.ps1` if you
  received the file from someone else.
- **Setup window lists missing steps:** open **Roblox VPN → Settings** (same wizard). The
  checklist shows each step and the automatic actions are idempotent.
- **"A protected session is running" when clicking a setup action:** close Roblox and the
  internal browser (or press *Stop Environment*) first; the guard must be Idle.
- **The installer had to download .NET / VC++ but the download failed:** install .NET 10
  Desktop Runtime (x64) from <https://dotnet.microsoft.com/download/dotnet/10.0> and the
  VC++ 2015-2022 Redistributable (x64) from <https://aka.ms/vs/17/release/vc_redist.x64.exe>,
  then run the installer again. The installer skips them once detected.
- **Import VPN fails / test fails:** make sure the file is a WireGuard `.conf` with one
  `[Interface]` and one `[Peer]`. The wizard automatically replaces literal `/0` with split
  routes, adds DNS when missing, and tries commented IP:port endpoints. A test failure
  usually means the server is unreachable or the exit country is in the forbidden list.
- **Roblox install:** the wizard downloads `RobloxPlayerInstaller.exe` from
  <https://www.roblox.com/download/client> and runs it as `RobloxEnv`; if the Roblox
  installer window asks, click Install. A local file can be used instead (`Install from file`).
  If the download fails, put `RobloxPlayerInstaller.exe` into
  `C:\Program Files\RobloxVPN\cache\` and retry or use the file picker.
- **Default browser step:** optional. If you skip it, Roblox login opens in the environment
  account's default browser (usually Edge), still covered by the same WFP isolation. To set
  the internal browser, use Settings → *Setup default browser*, switch user (not sign out)
  to `RobloxEnv` with the temporary password shown, set *Roblox Isolated Browser* as default,
  switch back and click *Finish*. The window re-locks the account and restarts the guard.
- **After the default-browser step guard is stopped/account enabled:** reopen Roblox VPN or
  reboot; the launcher/guard startup recovery disables `RobloxEnv`. Or run
  `RobloxVpn.Cli.exe setup-apply` (elevated) / `Restart-Service RobloxVpnGuard`.
- **Uninstall keeps `RobloxEnv` and Roblox data:** intentional (so a reinstall keeps the
  Roblox account/data). Remove it manually with `net user RobloxEnv /delete` if desired.
- New diagnostic commands: `RobloxVpn.Cli.exe setup-info`, `vpn-normalize <file>`,
  `verify-assoc`, `assoc-begin` / `assoc-end` (the last two are used by the guided flow).

## Emergency recovery

```powershell
$cli = 'C:\Program Files\RobloxVPN\Cli\RobloxVpn.Cli.exe'
& $cli disarm            # normal stop
& $cli cleanup           # full emergency cleanup, no DPAPI needed
Restart-Service RobloxVpnGuard
# Legacy global-firewall restore (also invokes cleanup):
powershell -ExecutionPolicy Bypass -File 'C:\Program Files\RobloxVPN\scripts\Set-KillSwitch.ps1' -Mode Disarm
```

If the machine was shut down or the guard was killed, the next guard start performs
startup recovery automatically. The host is never intentionally left with a firewall
default-block or a disabled network; if it is, check for third-party VPN drivers/WireGuard
implicit kill switch as described above.
