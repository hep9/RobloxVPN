# 🛡️ Roblox VPN — Isolated Roblox Sandbox for Windows

[![License: MIT](https://img.shields.io/badge/License-MIT-green.svg)](LICENSE)
[![Latest release](https://img.shields.io/github/v/release/hep9/RobloxVPN?label=download&color=blue)](https://github.com/hep9/RobloxVPN/releases/latest)
[![Platform](https://img.shields.io/badge/platform-Windows%2010%2F11%20x64-0078D6.svg)](#-requirements)

> 🎮 **Run the official Roblox Player (and an optional built-in browser) as a separate local
> Windows account (`RobloxEnv`)**, with its network locked down by **Windows Filtering
> Platform (WFP)** and a **WireGuard** tunnel.

**⭐ Open source (MIT) + 📦 every release in one place.** This repository is the full source
code **and** the official download page — no hidden download repo.

---

## ⬇️ Download & Install

### 👉 [Download the latest stable release](https://github.com/hep9/RobloxVPN/releases/latest)

The **Releases** section on this page hosts the installers. Pick the channel you need:

| Channel | Who it's for | Where to find it |
|---|---|---|
| 🟢 **Stable** | Everyone | [Latest release](https://github.com/hep9/RobloxVPN/releases/latest) — version without a suffix |
| 🟠 **Dev** | Testers only | [All releases](https://github.com/hep9/RobloxVPN/releases) — pre-release ending in `-dev` |

1. 📥 Download `RobloxVPN-Setup-<version>.exe` and run it (administrator rights required).
2. 🔏 The installer is not code-signed, so Windows SmartScreen may warn — choose
   **More info → Run anyway**. You can verify the published SHA-256.
3. 🧙 Follow the Setup wizard (account → VPN config → Roblox → optional default browser).
4. 🚀 Press the green **Start protection** button to connect the VPN and isolate `RobloxEnv`;
   then press **Start Roblox** (Roblox tile or sidebar) to launch Roblox inside the protected
   session. Closing the apps or the launcher ends the session.

> 🧩 **No VPN keys are included.** You import your own WireGuard `.conf` (for example from a
> free Proton VPN plan) on each machine.

📖 Step-by-step user guide (Arabic): [docs/USER_GUIDE.md](docs/USER_GUIDE.md) ·
Distribution details: [docs/DISTRIBUTION.md](docs/DISTRIBUTION.md) ·
Updates: [docs/UPDATES.md](docs/UPDATES.md)

---

## ✨ What it does

- 🧑‍💻 Creates and manages a dedicated standard local account, `RobloxEnv`.
- 🎮 Runs Roblox (and an optional WebView2 browser) as `RobloxEnv` only.
- 🛡️ When a protected session starts, the `RobloxVpnGuard` Windows service:
  1. disables the environment account and stops leftover environment processes;
  2. starts a WireGuard tunnel (the tunnel service stays `Manual` and never autostarts);
  3. verifies the tunnel handshake and that the VPN exit country is allowed;
  4. installs per-account WFP filters so `RobloxEnv` can send TCP/UDP **only** through the
     tunnel interface, plus loopback-only permits needed by Roblox;
  5. re-enables `RobloxEnv` and marks the session `Active`.
- 🌐 While a session is active, DNS is allowed only through the tunnel. DNS filters and the
  ICMPv4/ICMPv6 echo block rules are **persistent and fail-closed**: a guard crash keeps them
  in place until SCM restarts the guard and recovery confirms no RobloxEnv process remains
  (host DNS/ping may be temporarily blocked during that window). ICMP echo is blocked
  machine-wide while protected because WFP attributes echo to SYSTEM.
- ♻️ When the launcher closes, Roblox exits, the tunnel fails, the guard stops/crashes, or
  the machine reboots with stale state, the guard cleans up: environment stopped, account
  disabled, WFP filters removed, tunnel stopped, state cleared. A failed session is
  **fail-closed** for `RobloxEnv`.

### 🧭 Architecture at a glance

```
 Host user (administrator) — normal internet & LAN
   ├─ RobloxVpn.Launcher (WinForms)  /  RobloxVpn.Cli (session owner)
   │       heartbeat + JSON requests in C:\ProgramData\RobloxVPN\state\ipc
   ▼
 RobloxVpnGuard (Windows service, LocalSystem, delayed-auto for recovery)
   ├─ starts/stops WireGuardTunnel$RobloxVPN (Manual)
   ├─ enables/disables RobloxEnv (enabled only while Active)
   ├─ installs/removes per-account WFP isolation + tunnel-only DNS
   ├─ monitors owner heartbeat, tunnel handshake, WFP filters, VPN egress
   └─ self-heals and cleans up on failure/stop/shutdown/crash
        ├─ RobloxPlayerBeta / RobloxIsoBrowser (as RobloxEnv)
        └─ WireGuard tunnel → VPN provider → allowed exit country
```

Detailed design: [docs/ARCHITECTURE.md](docs/ARCHITECTURE.md) and
[docs/SECURITY.md](docs/SECURITY.md).

---

## 🔒 Security & transparency

We know that "open source" alone is not a security guarantee — so here is exactly what you
can check:

- 📖 **The full source is here.** No closed or obfuscated binaries; bundled third-party
  binaries are upstream files with hashes in `vendor/SHA256SUMS.txt` / `third_party/SHA256SUMS.txt`
  and signatures from their vendors where applicable.
- 🧾 **The maintainer code review is public:** [docs/SECURITY_AUDIT.md](docs/SECURITY_AUDIT.md)
  walks through the WFP filters, the LocalSystem guard, VPN verification, the updater and
  packaging/PowerShell scripts — including what was fixed and what remains open.
- ✅ **Verify before you install:** [docs/VERIFYING_RELEASES.md](docs/VERIFYING_RELEASES.md)
  explains SHA-256/manifest checks and building from source. The installer is not
  code-signed yet, so SmartScreen may warn.
- ✍️ **Signed update manifests (Ed25519)** from a pinned public key, with expiry, downgrade
  rejection, revocation and an overlap rotation procedure. The private seed can be sealed with a
  Windows CNG key (TPM-backed on the maintainer machine) instead of an unencrypted PEM —
  [docs/UPDATE_SIGNING.md](docs/UPDATE_SIGNING.md).
- 🖊️ **Hardening in the current source:** Authenticode checks on the Roblox installer, Roblox
  exe and WireGuard `wg.exe`; mandatory SHA-256 for app updates; pinned hashes/signatures for
  build tools and prerequisites; secure ProgramData ownership/ACLs + reparse/TOCTOU
  protection; strict guard IPC validation; machine-wide ICMP echo blocking + persistent DNS
  filters; account-SID process sweeps before protections are removed; WFP/ICMP tamper detection
  that verifies action/weight/conditions, not just names; Authenticode signing hook for the
  installer (a CA-issued certificate is still required); deterministic/locked-dependency builds
  with signed release provenance for future releases; .NET 10 LTS.
- 🧪 **Proof of No Leak suite:** `tests/Test-NoLeak.ps1` (packet captures via pktmon) +
  `tests/security` unit suite — elevated run on the installed hardened build passed
  **41 checks / 0 failures / 0 skips** and **23/23 security tests** (2026-12-29); the updated
  unit suite (24 pass / 1 elevated-only skip as non-admin, including CNG software+TPM tests) and
  feed/release verification also passed later that day. Details:
  [docs/FINAL_VERIFICATION.md](docs/FINAL_VERIFICATION.md),
  [docs/VULNERABILITY_REPORT.md](docs/VULNERABILITY_REPORT.md) and
  [docs/NO_LEAK_TESTING.md](docs/NO_LEAK_TESTING.md).
- 🗣️ **Honest limits:** it is not a VM, LocalSystem is required for WFP/services, the installer
  is still unsigned, there has been no independent third-party audit yet, and real reboot /
  real VPN blackhole / clean-machine install / tamper end-to-end / live Roblox gameplay are still
  untested. **The project is not fully verified** — see the explicit PASS/FAIL/NOT TESTED matrix in
  [docs/FINAL_VERIFICATION.md](docs/FINAL_VERIFICATION.md) and
  [docs/THREAT_MODEL.md](docs/THREAT_MODEL.md).
- 🛡️ **Found a problem?** Report it privately via the **Security** tab → **Report a
  vulnerability** (see [SECURITY.md](SECURITY.md)).

---

## 🚀 Features

- 🧙 **Guided setup wizard** — account/secret/settings/guard provisioning, WireGuard `.conf`
  import and normalization, VPN test, Roblox download/install, optional default-browser
  association.
- 🔧 **WireGuard config normalization** — splits `0.0.0.0/0, ::/0` into half-default routes
  (`0.0.0.0/1, 128.0.0.0/1, ::/1, 8000::/1`), adds `PersistentKeepalive = 25`, and keeps
  the provider's DNS first while appending public fallback DNS (`1.1.1.1, 1.0.0.1`).
  The guard rejects any config with a literal `/0` route.
- 🌍 **Exit-country policy** — activation fails if the VPN exit is in
  `forbiddenEgressCountries` (default list: `SA, AE, KW, QA, BH, OM, YE, IQ, IR`;
  configurable in `settings.json`).
- 🪟 **Single-instance launcher** — launching the app again focuses the existing window.
- 🔄 **Built-in automatic updates** — the app reads `feed/update-stable.json` or
  `feed/update-dev.json` from this repository, verifies size and SHA-256, installs silently
  only on user request and only while idle, then relaunches.
- 🌐 **Optional built-in browser** (`RobloxIsoBrowser`, WebView2) that can be registered as
  the `RobloxEnv` default HTTP/HTTPS handler. Skip it and the account's normal default
  browser is still covered by the same WFP isolation.
- ⌨️ **CLI with diagnostics and recovery** — `status`, `guard-status`, `setup-info`,
  `import-vpn`, `test-vpn`, `disarm`, `cleanup`, `wfp-hold`, `update-check`, …
- 🌍 **Bilingual installer and guides** — English and Arabic (RTL) installer; user guide in Arabic.
- 🧾 **Verifiable downloads** — every release ships with a `.sha256` file and an
  **Ed25519-signed** update manifest containing the installer size and SHA-256.
- 🖊️ **Signed Roblox installer check** — the Roblox installer (downloaded or picked locally)
  must carry a valid Authenticode signature from Roblox Corporation before it is run.

---

## 🖥️ Requirements

- 🪟 Windows 10 version 2004+ or Windows 11, **x64**.
- 👑 Administrator rights (the launcher requests elevation; the guard runs as LocalSystem).
- 🔐 A VPN provider that gives you a **WireGuard `.conf`** (for example the free plan of
  Proton VPN). No VPN keys or configuration files are included in this repository or in
  the installer. Each user imports their own config.
- 📶 Internet access during setup for prerequisites (the installer downloads .NET 10 Desktop
  Runtime and the VC++ 2015–2022 x64 redistributable only when missing; it embeds the
  WireGuard MSI and the WebView2 bootstrapper).
- 🎮 A Roblox account. The setup wizard downloads and runs the official Roblox installer
  inside `RobloxEnv`.

---

## 🛠️ Build from source

Prerequisites:

- .NET 10 SDK (the projects target `net10.0-windows`; the installer targets x64 Windows).
- Windows PowerShell 5.1 (for packaging scripts) and internet access for NuGet packages.
- Optional, for building the installer: Inno Setup 6.7.4 (downloaded/installed
  automatically by `build/package.ps1` if `ISCC.exe` is not found) and the NuGet package
  `Microsoft.Web.WebView2` 1.0.4443.33.

```powershell
git clone https://github.com/hep9/RobloxVPN.git
cd RobloxVPN
dotnet build src\RobloxVPN.sln -c Release
```

The build output is written under `src\*\bin\Release\net10.0-windows\`. A known `MSB3277`
warning from `RobloxIsoBrowser` (WindowsBase) is unrelated and does not mean failure.

### 📦 Build an installer

```powershell
# dev build (local, channel "dev")
powershell -NoProfile -ExecutionPolicy Bypass -File .\build\package.ps1 -Version 2.5.10-dev -Channel dev

# stable build (local, channel "release")
powershell -NoProfile -ExecutionPolicy Bypass -File .\build\package.ps1 -Version 2.5.9 -Channel release
```

Outputs go to `dist\dev\` or `dist\release\` as `RobloxVPN-Setup-<version>.exe` with a
`.sha256` file and the channel manifest (`update-dev.json` / `update-stable.json`).
`stage\` and `dist\` are build outputs and are not committed.

### 📤 Publish a release (maintainers)

`build\publish-github.ps1` builds the installer, creates/updates a GitHub Release in this
repository, uploads the asset, and commits the update manifest to
`feed/update-stable.json` or `feed/update-dev.json` on `main`. It reads a GitHub token
from `-Token`, `GITHUB_TOKEN`, `GH_TOKEN`, or the user environment variable and never
stores it in the repository. The built-in update feed URL is:

```
https://raw.githubusercontent.com/hep9/RobloxVPN/main/feed/
```

Only the single repository `hep9/RobloxVPN` is updated: the feed is committed on `main` and
the installer assets live in its Releases. The old `hep9/RobloxVPN-Releases` mirror repository
was retired on 2026-12-30 and is no longer written by the script (`-LegacyRepo` defaults to
empty).

```powershell
$env:GITHUB_TOKEN = "<your-token>"
powershell -NoProfile -ExecutionPolicy Bypass -File .\build\publish-github.ps1 -Version 2.5.9 -Channel release
```

> ⚠️ Maintainers: publishing a release is a deliberate, explicit action. Do not publish a new
> release or feed from CI or by accident; the feed is the update channel for all existing
> installations.

---

## 🧪 Tests

The test scripts are elevated PowerShell scripts that exercise the real guard, WFP and
tunnel on a machine where the app is installed and a valid WireGuard config exists.

- 🧱 `tests/Test-FailClosed.ps1` — low-level WFP fail-closed check: environment egress works
  through the tunnel, fails when the tunnel stops, while host gateway internet/DNS/HTTPS/LAN
  keep working.
- 🔁 `tests/Test-Isolation.ps1` — full guard lifecycle: idle, protected session, normal stop,
  owner kill, tunnel stop, adapter disable, service stop, guard kill + SCM restart, and
  `RobloxEnv` loopback IPC.
- ⚙️ `tests/Test-Setup.ps1` — setup snapshot, idempotent provisioning, config normalization,
  Roblox installer download, association probe.
- 🌐 `tests/Test-AssociationFlow.ps1` — environment browser association begin/finish flow.
- 🧾 `tests/security` (C# console) — non-admin unit tests for filesystem reparse/TOCTOU
  protection, Ed25519 manifest verification/rotation/expiry and Windows CNG (software/TPM)
  sealing of the signing seed.
- 🧷 `tests/Test-FinalVerification.ps1` + `tests/Test-Reboot.ps1` — elevated scenarios for the
  remaining P0 gaps (SID process sweep, direct-socket DNS exfiltration with the guard dead,
  WFP/firewall tamper, endpoint blackhole, two-phase reboot/power interruption), plus
  `tests/Test-AuthenticodeSigning.ps1` and `build/verify-release.ps1` (non-destructive).
  These were authored on 2026-12-29 but **not executed** in the non-elevated session — status:
  NOT TESTED in [docs/FINAL_VERIFICATION.md](docs/FINAL_VERIFICATION.md).
- 🧪 `tests/Test-NoLeak.ps1` — elevated packet-capture (pktmon) proof suite: tunnel stop,
  WireGuard process kill, guard crash with persistent protections, ICMPv4/ICMPv6, DNS,
  launch-before-readiness and host connectivity preservation. See
  [docs/NO_LEAK_TESTING.md](docs/NO_LEAK_TESTING.md) and the executed-vs-unverified status in
  [docs/VULNERABILITY_REPORT.md](docs/VULNERABILITY_REPORT.md).

**⚠️ Never run these tests during a live Roblox/browser session**; they stop and restart the
guard, tunnel and environment account. They also need a working VPN config. Details and
known gaps: [docs/TESTING.md](docs/TESTING.md).

---

## 📁 Repository layout

| Path | Contents |
|---|---|
| `src/RobloxVpn.Core` | Shared library: WFP isolation, VPN manager, setup, update service, orchestrator, native helpers |
| `src/RobloxVpn.Guard` | `RobloxVpnGuard` Windows service (state machine, IPC, monitoring, recovery) |
| `src/RobloxVpn.Launcher` | WinForms launcher, dashboard, setup wizard, update dialog |
| `src/RobloxVpn.Cli` | Command-line client and diagnostics |
| `src/RobloxIsoBrowser` | Optional WebView2 browser for the environment account |
| `build/` | Packaging and GitHub publishing scripts |
| `packaging/` | Inno Setup script |
| `scripts/` | Service install/repair/uninstall, environment setup, update helper |
| `tests/` | Elevated PowerShell end-to-end and WFP tests |
| `docs/` | Architecture, security, setup, testing, troubleshooting, update docs, user guide |
| `feed/` | Update manifests read by the installed app (`update-stable.json`, `update-dev.json`) |
| `third_party/` | MIT-licensed AudioDeviceCmdlets module and license |
| `vendor/` | Unmodified redistributables used by packaging: WireGuard MSI, wgcf, WebView2 bootstrapper |

Runtime/install paths:

| Path | Purpose |
|---|---|
| `C:\Program Files\RobloxVPN\` | Installed binaries, scripts, licenses, user guide |
| `C:\ProgramData\RobloxVPN\config\settings.json` | Non-secret settings (local — do not publish) |
| `C:\ProgramData\RobloxVPN\config\RobloxVPN.conf` | **Secret** WireGuard config (private key) |
| `C:\ProgramData\RobloxVPN\secrets\env-password.dpapi` | **Secret** DPAPI-protected environment password |
| `C:\ProgramData\RobloxVPN\state\` | Session state, heartbeats, IPC files |
| `C:\ProgramData\RobloxVPN\logs\app.log` | Application/guard log |

---

## 🔐 Security model and known limitations

This is an account + WFP + WireGuard isolation, **not a VM**. Read
[docs/SECURITY.md](docs/SECURITY.md) for the full threat model and
[docs/SECURITY_AUDIT.md](docs/SECURITY_AUDIT.md) for the code-review notes.

- 🌐 **Host internet goes through the VPN while a session is active.** WireGuard's
  half-default routes are machine-wide. LAN on-link traffic stays direct, and Windows
  Firewall profile defaults are never changed to Block. The host's internet is never
  blocked by a global firewall rule.
- 🧭 **DNS/ICMP are machine-wide fail-closed while protected.** Windows DNS Client sends
  queries as SYSTEM, so WFP cannot match them to `RobloxEnv`; DNS is allowed only through the
  tunnel. DNS filters and the ICMPv4/ICMPv6 echo block rules are persistent: if the guard dies
  or is stopped, host DNS/ICMP echo may stay blocked until recovery/cleanup (host TCP
  internet remains). ICMP echo is blocked machine-wide because WFP attributes echo to SYSTEM;
  IPv6 Neighbor Discovery is preserved.
- 👑 **A local administrator is trusted.** Any administrator can change services, WFP, files
  or drivers. This is not a defense against a malicious local admin, kernel compromise,
  malware running as SYSTEM, or a malicious VPN provider.
- 📂 **File-system isolation is ACL-based**, not a VM. `RobloxEnv` can read world-readable
  files (for example on shared drives); it cannot read the host user's profile or
  `C:\ProgramData\RobloxVPN` secrets (SYSTEM/Administrators ACLs).
- 🎙️ **Voice chat / audio:** the environment account uses the Windows default audio devices.
  Audio cut-outs in `RobloxEnv` voice chat were reported with some microphone setups while
  using the default device; custom audio-device selection is intentionally not wired into
  launching Roblox. See [docs/TROUBLESHOOTING.md](docs/TROUBLESHOOTING.md).
- 🧪 **Not yet proven on a clean machine.** Install, upgrade and uninstall paths were tested
  extensively on the development machine, including a simulated uninstall/reinstall cycle,
  but a completely fresh Windows installation without .NET, WireGuard, WebView2, the
  `RobloxEnv` account and Roblox has not been exercised end-to-end yet. Do that before
  broad distribution.
- 🕰️ **Real reboots, long-running stability, third-party security software and penetration
  testing** are not fully covered. See
  [docs/TESTING.md](docs/TESTING.md#not-tested--open-items).
- 📝 The installer is unsigned (SmartScreen warning). Code signing requires a certificate.
- ⏳ Runtime: the projects target **.NET 10 LTS** (`net10.0-windows`); the installer downloads
  the .NET 10 Desktop Runtime (x64) only when it is missing. .NET 8 is no longer required.
- 🔀 No automatic endpoint fallback is performed during an active session; the setup wizard /
  `test-vpn` try alternative endpoints from `# RobloxVPN endpoint alternatives:` comments.

---

## 🆘 Recovery

```powershell
$cli = 'C:\Program Files\RobloxVPN\Cli\RobloxVpn.Cli.exe'

& $cli disarm            # stop the session, remove isolation, stop the tunnel
& $cli cleanup           # emergency cleanup, no DPAPI needed
& $cli guard-status      # guard phase, filter count, country, owner
& $cli status            # full protection/VPN/guard/environment snapshot

Restart-Service RobloxVpnGuard   # startup recovery runs automatically
```

- 🧯 The legacy `scripts\Set-KillSwitch.ps1` is restore-only: `-Mode Arm` refuses to run. It
  restores host firewall/DNS left by old versions and then calls `RobloxVpn.Cli.exe cleanup`.
- 🔌 If host networking looks blocked, stop `WireGuardTunnel$RobloxVPN` and check that
  `AllowedIPs` is split into `/1` routes, not `/0`.
- ✅ Verify global firewall profiles stay healthy:
  ```powershell
  Get-NetFirewallProfile | Select-Object Name,DefaultOutboundAction   # Allow
  Get-NetFirewallRule -Group 'RobloxVPN' -ErrorAction SilentlyContinue # empty
  ```

More: [docs/TROUBLESHOOTING.md](docs/TROUBLESHOOTING.md).

---

## 📚 Documentation

- 🏗️ [docs/ARCHITECTURE.md](docs/ARCHITECTURE.md) — components, session protocol, WFP details, routing, monitoring.
- 🔐 [docs/SECURITY.md](docs/SECURITY.md) — threat model, guarantees, tradeoffs, residual risks.
- 🎯 [docs/THREAT_MODEL.md](docs/THREAT_MODEL.md) — assets, trust boundaries, in/out-of-scope adversaries, residual risks.
- 🧭 [docs/FINAL_VERIFICATION.md](docs/FINAL_VERIFICATION.md) — explicit PASS / FAIL / NOT TESTED matrix for P0/P1/P2.
- 🧾 [docs/SECURITY_AUDIT.md](docs/SECURITY_AUDIT.md) — maintainer code review: WFP, guard, VPN, updater, packaging.
- 🚨 [docs/VULNERABILITY_REPORT.md](docs/VULNERABILITY_REPORT.md) — hardening status (FIXED / PARTIALLY FIXED / UNRESOLVED) and evidence.
- 🧪 [docs/NO_LEAK_TESTING.md](docs/NO_LEAK_TESTING.md) — packet-capture "Proof of No Leak" suite and scenarios.
- 🔏 [docs/UPDATE_SIGNING.md](docs/UPDATE_SIGNING.md) — Ed25519 update signatures, pinned key and rotation.
- 🏗️ [docs/REPRODUCIBLE_BUILDS.md](docs/REPRODUCIBLE_BUILDS.md) — toolchain, lock files, signed release provenance, reproducibility limits.
- 🕵️ [docs/EXTERNAL_SECURITY_REVIEW.md](docs/EXTERNAL_SECURITY_REVIEW.md) — review scope/brief (not yet requested).
- ✅ [docs/VERIFYING_RELEASES.md](docs/VERIFYING_RELEASES.md) — verify a download with SHA-256 / build from source.
- ⚙️ [docs/SETUP.md](docs/SETUP.md) — rebuild, manual deploy, WireGuard config preparation, verification.
- 📦 [docs/DISTRIBUTION.md](docs/DISTRIBUTION.md) — installer, wizard, packaging, distribution safety.
- 🔄 [docs/UPDATES.md](docs/UPDATES.md) — automatic GitHub update channel and publishing.
- 📖 [docs/USER_GUIDE.md](docs/USER_GUIDE.md) — end-user guide (Arabic).
- 🧪 [docs/TESTING.md](docs/TESTING.md) — how to run tests, expectations, open items.
- 🧰 [docs/TROUBLESHOOTING.md](docs/TROUBLESHOOTING.md) — health checks, recovery, common failures.
- 🧠 [docs/RESEARCH_AND_DECISIONS.md](docs/RESEARCH_AND_DECISIONS.md) — design research and rejected approaches.
- 📜 [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md) — third-party components and licenses.

---

## 🤝 Contributing

Issues and pull requests are welcome. Please:

- 🚫 never commit VPN configs (`.conf`), `settings.json`, DPAPI secrets, logs, installer
  binaries, `bin/`, `obj/`, `stage/`, `dist/`, or machine-specific test evidence;
- 🧪 keep changes to the isolation/guard code covered by the tests in `tests/` and update the
  relevant docs;
- 🔒 report security problems privately through GitHub's **Security** → **Report a
  vulnerability** advisory flow rather than a public issue.

---

## 📄 License

MIT — see [LICENSE](LICENSE). Third-party components are listed in
[THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md).

> ⚖️ **Not affiliated with, endorsed by, or sponsored by Roblox Corporation.** "Roblox" is a
> trademark of Roblox Corporation. Use of Roblox is governed by the Roblox Terms of Use,
> and use of any VPN provider is governed by that provider's terms.

---

## 🌍 نبذة بالعربية

**Roblox VPN** مشروع مفتوح المصدر (رخصة MIT) يشغّل Roblox الرسمي داخل حساب Windows محلي
منفصل اسمه `RobloxEnv`، ويؤمّن اتصاله عبر نفق WireGuard مع عزل شبكي على مستوى الحساب
باستخدام Windows Filtering Platform (WFP). يتكوّن من مشغّل WinForms، واجهة CLI، خدمة حارس
`RobloxVpnGuard`، ومتصفح داخلي اختياري (WebView2).

- ⬇️ **التحميل:** كل الإصدارات على نفس صفحة المشروع:
  <https://github.com/hep9/RobloxVPN/releases/latest>
- 📦 **الكود المصدري + الإصدارات + قناة التحديث في مستودع واحد** — لا يوجد مستودع تحميل منفصل.
- 🛡️ الحماية تعمل فقط أثناء جلسة نشطة: حساب `RobloxEnv` يكون معطّلاً في الخمول، وخدمة النفق
  `Manual` ولا تبدأ مع الإقلاع، وفلاتر WFP تُزال تلقائياً عند الإغلاق أو الفشل.
- 🌐 إنترنت المضيف وشبكته المحلية لا يُحجبان بقفل جدار حماية عام. أثناء الجلسة يمر إنترنت
  الجهاز عبر النفق (بسبب مسارات WireGuard النصفية) ويمر DNS عبر النفق فقط.
- 🔑 لا يحتوي المشروع أو المثبّت أي مفاتيح VPN أو أسرار؛ كل مستخدم يستورد إعداد WireGuard
  الخاص به، ويُخزَّن محلياً بصلاحيات SYSTEM/Administrators.
- 🛠️ للبناء من المصدر: `dotnet build src\RobloxVPN.sln -c Release` بعد تثبيت .NET 10 SDK.
- 📚 تفاصيل أكثر في مجلد [docs](docs/). المشروع غير تابع لشركة Roblox Corporation.
- 🔒 **الأمان والتحقق:** راجع [docs/SECURITY.md](docs/SECURITY.md) (نموذج التهديد والحدود)،
  و[docs/SECURITY_AUDIT.md](docs/SECURITY_AUDIT.md) (مراجعة الكود والتحصينات)،
  و[docs/VERIFYING_RELEASES.md](docs/VERIFYING_RELEASES.md) (التحقق من بصمة الملف أو البناء من المصدر).
