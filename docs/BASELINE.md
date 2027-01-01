# Baseline — v2.5.18 (frozen reference release)

Status as of 2027-01-01 (Asia/Riyadh). This file records the owner's decision about
which release is the reference and what may not change.

## The reference release

- Stable **v2.5.18** (GitHub release `504258877`, `releases/latest`), built from source
  commit `7683f44008592b8c9208805623f60383f5a20efc` with `sourceDirty=false`.
- The dev prerelease **v2.5.19-dev** was built from the same source commit.
- 2026-12-30 20:16 handoff: verified on that build — build 0 errors, PowerShell syntax 25/0,
  security unit tests non-admin pass=24 fail=0 skip=1, Authenticode self-test PASS,
  `verify-release` PASS (17 checks). Elevated / real-Roblox items remained NOT TESTED, as
  recorded in `docs/security-verification/v2.5.18.md`.

## Owner directive (2026-12-31 / 2027-01-01, Riyadh)

The owner reports that v2.5.18 was tried by many people, that users do not complain about
it, and that every flow works easily. He designated it as the **universal / ideal baseline**:
the Roblox launch flow, the VPN, the guard, every button and the overall behaviour are
approved exactly as they are. His instruction: do not harm the program; keep the same idea
while doing the later security and rename updates.

This is owner-reported / maintainer testimony, not an independent measurement. The automated
results above are those recorded for the exact build; they are not changed by this directive.

## What is frozen

These behaviours of v2.5.18 are the reference and must not change in later edits:

1. Roblox launch flow: waiting for Roblox updater/installer processes, retry/relaunch rules,
   single-instance handling, diagnostics on final failure.
2. Guard, VPN tunnel and WFP isolation: fail-closed DNS/ICMP rules, tunnel health probes,
   per-account filters, SID sweep, cleanup/teardown/recovery/idle behaviour, exit-country
   policy (default forbidden egress: `SA, AE, KW, QA, BH, OM, YE, IQ, IR`).
3. Every UI flow and button: start protection, start Roblox, stop/idle, update button
   (neutral colour, badge when an update exists), settings/setup wizard, support dialog,
   audio settings.
4. Installer / upgrade / self-update flow, channel selection (stable vs dev), signed
   manifest validation, SHA-256 checks, downgrade/rollback protection.

A later change may add hardening only if it leaves the behaviour above intact; anything that
would alter it needs an explicit new instruction from the owner.

## Rebrand: ROshield

- **User-facing name: ROshield** (reads as "Roblox Shield"). Used in window titles, messages,
  installer display name, shortcuts where the display name is generated from the installer,
  README and GitHub About.
- **Compatibility identifiers intentionally keep the old name** so that existing installs of
  v2.5.18 upgrade in place and keep their data:
  - install directory `C:\Program Files\RobloxVPN`, data directory `C:\ProgramData\RobloxVPN`;
  - Windows service `RobloxVpnGuard`, tunnel/service `WireGuardTunnel$RobloxVPN`;
  - installer AppId `{{B6C8B7E2-7D0A-4A3E-9B7F-6A1C5D2E4F80}}`;
  - executable and project/assembly names (`RobloxVpn.*`, `RobloxIsoBrowser.exe`);
  - WFP/ICMP rule names, mutex names, registry keys, config file name `RobloxVPN.conf`;
  - update protocol: manifest product `RobloxVPN`, signature payload domains
    (`RobloxVPN-UpdateManifest-v1`, `RobloxVPN-ReleaseProvenance-v1`, `RobloxVPN-CNG-Key-v1`);
  - installer `VersionInfoProductName` carries a compatibility marker containing
    `Roblox VPN` so the helper script already installed by v2.5.18 accepts a ROshield
    installer during the first in-place update.
- **GitHub repository rename is deferred to release time.** Installed v2.5.18 copies fetch the
  feed from `https://raw.githubusercontent.com/hep9/RobloxVPN/main/feed/`. Renaming the repo
  before a ROshield release could break that URL for existing users, so the repository keeps
  its name until the rebrand is released; the About text is updated to describe ROshield.
- Release feed files (`feed/*.json`) are only changed by the release process. No release,
  tag, feed update, or installer upload happens without an explicit release instruction.

## Compatibility checks (added 2027-01-01)

- The security unit suite now includes `update service: installer product name accepts
  ROshield and legacy Roblox VPN` and `branding: protocol ids and feed URL stay compatible
  with 2.5.18` (`tests/security/Program.cs`). They fail if the display rebrand changes the
  manifest product id, the pinned signature domains, the built-in feed URL, the installer
  compatibility marker, the install directory, or removes the updater's SHA-256 check.
- With the two tests added the non-admin suite reports **pass=26 fail=0 skip=1**.
- Cross-version check: code built from the frozen 2.5.18 source (`7683f44`) was run against
  the locally packaged `ROshield-Setup-2.5.20-dev.exe` and a manifest signed with the
  production key `rvpn-26b7af5c`. The old `UpdateService.InspectInstaller` returned
  `Ok=True Version=2.5.20-dev`, and the old `UpdateService.CheckAsync` returned
  `Ok=True UpdateAvailable=True`. The old update-helper product-name rule
  (`ProductName -like '*Roblox VPN*'`) also accepts the new installer's compatibility marker.
- Read-only `build\verify-release.ps1` against the currently published feed: PASS (17 checks,
  0 failures, 0 notes).

## Logo / icon rule (owner decisions, 2027-01-01)

- Earlier on 2027-01-01 the owner rejected the yellow-character/hexagon logo introduced in
  v2.5.20-dev ("مرة سيئة، ما عجبني") and the original icon was restored (commits `d2ec563`,
  `33b8cf0`).
- **Later the same day the owner approved a new logo** and sent it as 128/256/512/1024 PNG:
  a warm-yellow smiling square face with navy outline, inside a cream rounded square, on a
  slightly rotated purple rounded square. At the owner's instruction the previous
  "do not change the icon" rule is cancelled for this approved logo:
  `docs/assets/roshield-logo-{128,256,512,1024}.png`, the multi-size `app.ico`
  (16–256 px) derived from the 1024 PNG, and the README logo image all use it now. The same
  logo is also the icon of the internal browser / CLI / guard executables, the sidebar brand
  badge in the launcher, and (after a Windows icon-cache refresh) the taskbar/desktop icon.
- Any later logo change still needs an explicit instruction from the owner. The rejected
  hexagon-character logo must not be used.
