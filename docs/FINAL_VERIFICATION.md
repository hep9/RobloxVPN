# Final Security Verification — Status Matrix

**Status date:** 2026-12-29 (Asia/Riyadh)
**Latest release run (2027-01-02):** v2.5.22-dev (dev only, prerelease) — see
[docs/security-verification/v2.5.22-dev.md](security-verification/v2.5.22-dev.md). Partial:
same application code as the owner-tested 2.5.21-dev (commit `ae91aaf`, clean), new version only;
approved ROshield logo/images present. PASS: build 0 errors, PowerShell syntax 25/0, security unit
26/0/1 non-admin and 27/0/0 elevated, Authenticode self-test, installed candidate version,
FinalVerification EnvProcess / DnsExfil / Tamper, update button real-GitHub dev-feed E2E from
2.5.21-dev to 2.5.22-dev, no-update path, **full UI button walkthrough 10/10** (start protection,
verify protected, internal browser, Roblox visible window, stop environment), verify-release 17/17
before and after publish. The free VPN provider went down at ~16:22 and recovered at ~17:22; the
blocked checks were rerun on the same installed build: **FailClosed PASS, Setup 30/30 PASS,
AssociationFlow 16/16 PASS, Isolation 140/141** — the single Isolation failure is a confirmed
test-harness count bug (netsh count=3 while the WFP API `wfp-count` reports 18 persistent filters
before and after guard death, then 0 after recovery). FinalVerification Blackhole still fails its
harness precondition (WireGuard endpoint roaming) and NoLeak scenario E fails its harness
precondition (guard re-enabled the manually disabled tunnel and reached Active US egress before
launching Roblox — 39/41 checks pass). Real Roblox login/gameplay/voice, trusted-CA, clean install,
reproducible installer, reboot and external review remain NOT TESTED. Stable feed remains v2.5.18;
release id `507662349`; feed commit `f09b839`.
**Previous release run (2027-01-01):** v2.5.20-dev (dev only, prerelease) — see
[docs/security-verification/v2.5.20-dev.md](security-verification/v2.5.20-dev.md). Partial:
non-admin suite green (build 0 errors, syntax 25/0, security unit 26/0/1 with one admin-only
skip, Authenticode self-test, verify-release 17/17 before and after publish). This is the first
ROshield-branded dev build: visible rename + new logo only, behaviour frozen on the v2.5.18
baseline (`docs/BASELINE.md`); update protocol and built-in feed URL unchanged. Candidate
install, elevated suites and real Roblox launch NOT TESTED (non-elevated session). Stable feed
remains v2.5.18.
**Update 2026-12-30:** the legacy mirror repository `hep9/RobloxVPN-Releases` was retired at the
user's request and removed from the publish/verify pipeline (`-LegacyRepo` and `-MirrorRepo`
default to empty). Release verification now checks only `hep9/RobloxVPN`. Rows below dated
before this update mention mirror checks that ran at the time.
**Latest release run (2026-12-30):** v2.5.18 (stable) + v2.5.19-dev (dev) — see
[docs/security-verification/v2.5.18.md](security-verification/v2.5.18.md) and
[docs/security-verification/v2.5.19-dev.md](security-verification/v2.5.19-dev.md). Partial:
non-admin suite green (build, syntax, 24/0/1 security unit tests, Authenticode self-test,
verify-release 17/17); non-elevated session and candidate not installed locally, so the
installed-candidate check, elevated suites and a real protected Roblox launch are NOT TESTED.
This run fixes the tester-reported "Roblox started but did not open a window" loop by waiting
for Roblox's own updater/installer window (blue Roblox logo + Cancel) to finish instead of
stopping the environment mid-update; it also keeps the session when only the egress probe times
out and the WireGuard tunnel is healthy.
**Previous release run (2026-12-30):** v2.5.17 (stable) + v2.5.18-dev (dev) — see
[docs/security-verification/v2.5.17.md](security-verification/v2.5.17.md) and
[docs/security-verification/v2.5.18-dev.md](security-verification/v2.5.18-dev.md). Partial:
non-admin suite green; installed-candidate check, elevated suites and real protected Roblox
launch NOT TESTED. This run included the update-button colour fix (never green without an
update), guard/launch resilience hardening and a Roblox-launch diagnostics file.
**Previous release run (2026-12-30):** v2.5.16 (stable) + v2.5.17-dev (dev) — see
[docs/security-verification/v2.5.16.md](security-verification/v2.5.16.md) and
[docs/security-verification/v2.5.17-dev.md](security-verification/v2.5.17-dev.md). Partial:
non-admin suite green; installed-candidate check and elevated suites NOT TESTED.
**Earlier release run (2026-12-30):** v2.5.15 (stable) + v2.5.16-dev (dev) — see
[docs/security-verification/v2.5.15.md](security-verification/v2.5.15.md) and
[docs/security-verification/v2.5.16-dev.md](security-verification/v2.5.16-dev.md). Partial: the free
VPN provider stopped answering WireGuard handshakes mid-run, blocking the elevated re-run after
two test-harness fixes (`92735ba`).
**User testing / maintainer testimony (2026-12-30):** the project owner tested v2.5.15 /
v2.5.16-dev hands-on and reported it worked very well with no issues; across the whole project
history and every update he never had to create a new account, and the program kept his account
hidden from the Gulf internet 100% (user-reported experience — not an independently measured
result and does not convert NOT TESTED items into PASS). Later on 2026-12-30 he reported that
the installed 2.5.16-dev still showed the old UI while the screenshots came from the updated
source, and that the update button stayed disabled for several releases; both are addressed in
v2.5.16 / v2.5.17-dev (user-reported; the new builds had not yet been tested hands-on at
publication time). He then tested v2.5.17-dev hands-on and called the new UI excellent, but
reported the update button staying green without an update; he also reported another tester who
repeatedly gets a Roblox launch message after updates (exact message not captured). The green
button is fixed in v2.5.17 / v2.5.18-dev; the Roblox launch hardening in that pair is a
code-level reliability change awaiting hands-on confirmation. He then sent a tester's v2.5.15
screenshot showing the exact message "Roblox started but did not open a window… Reinstall
Roblox" together with the blue Roblox updater/installer window open — which identified the
real loop: the launcher treated Roblox's updater window as failure, stopped the environment
and killed the updater mid-update. v2.5.18 / v2.5.19-dev wait for the updater to finish
(user-reported evidence; the fix awaits hands-on confirmation).
**Verdict:** **NOT FULLY VERIFIED.** Several critical P0 runtime scenarios have not been executed
with reproducible evidence. This table never converts an untested scenario into a PASS based on
code inspection.

Classification used for every test: **PASS**, **FAIL**, **NOT TESTED**, **NOT APPLICABLE**.
A requirement with multiple independent tests is split into rows so each result is unambiguous.

## How this phase was run

- The editing session was **not elevated** (ordinary user `M\mh201`); elevated checks were run
  through UAC-launched orchestrators (`tests/helpers/Run-Elevated-Retest.ps1`) on 2026-12-29.
- **Published (user command, 2026-12-29):** stable **v2.5.12** (21:40) and dev **v2.5.13-dev**
  (21:41), plus dev v2.5.12-dev earlier (21:31). All installers are Authenticode-unsigned; the
  update manifests and provenance are Ed25519-signed with the pinned key. `releases/latest` is
  v2.5.12. Stable v2.5.12 was released via the explicit `-AllowUnsignedStable` override.
- Evidence: elevated test logs under `C:\Users\Public\RobloxVPN-Retest\run-*-*` (18:08 run under
  `C:\ProgramData\RobloxVPN\reports\final-verification\final-20261229-180819\`), release
  verification under `reports/release-verification/`, and local summaries under
  `reports/evidence/final-phase-20261229-*.txt` (reports are excluded from git).

## P0 — Required runtime tests

| ID | Required test | Status | Evidence / blocking condition |
|----|---------------|--------|-------------------------------|
| P0-1a | Real Windows reboot during an active protected session (clean restart) | **NOT TESTED** | Arm passed at 18:19:43 (Active, 18 filters, both ICMP rules, RobloxEnv enabled). No reboot verification run has been performed yet. |
| P0-1b | Forced power interruption during an active protected session | **NOT TESTED** (waived by user, 2026-12-29) | Same two-phase script; Verify requires OS events 41/6008 and `lastCleanupReason=startup-recovery`. The user explicitly said the power-cut test is not needed; it was not performed and is not counted as PASS. |
| P0-2a | Real remote VPN server blackhole while the WireGuard interface remains operational | **NOT TESTED** | Needs a server/provider-side packet drop (or upstream network control) while keeping the Wintun adapter up. Not available in this session. |
| P0-2b | Simulated endpoint blackhole (local drop of the WireGuard peer path while Wintun stays Up) | **NOT TESTED** | First simulation blocked endpoint UDP with Windows Firewall; WireGuard's kernel transport kept working (guard stayed Active for 35 s, 18:18–18:19) so the simulation was invalid. Rewritten to redirect the peer endpoint in memory with `wg set ... endpoint 192.0.2.1:51820` (on-disk config untouched). The rerun could not activate because the free VPN provider was down ("VPN tunnel did not become ready", 21:27–21:28). Not counted as PASS. |
| P0-3 | Launch custom executable (e.g. `cmd.exe`, `powershell.exe`) under `RobloxEnv` and verify SID-based cleanup before filters are removed | **PASS** | Elevated run 18:08–18:13 on 2.5.10-dev: `cmd.exe` + `powershell.exe` ran under `RobloxEnv`; after owner stop the guard deactivated (`owner-lost`), 3 RobloxEnv processes became 0, the recorded PIDs were gone, WFP filters and ICMP rules were removed only after that, and host HTTPS returned. Evidence: `C:\ProgramData\RobloxVPN\reports\final-verification\final-20261229-180819\`. |
| P0-4 | DNS exfiltration via direct UDP/TCP sockets while the Guard is unavailable | **PASS** (no off-tunnel leak; in-tunnel DNS allowed by design) | Elevated run 18:13–18:16 with the guard process killed (SCM restart disabled): 18 persistent filters + 2 ICMP rules survived. With the tunnel **up**, direct UDP/TCP DNS from RobloxEnv to 1.1.1.1/8.8.8.8 received 133-byte answers **through the WireGuard tunnel** (allowed: WFP constrains interface, not destination); the unique query token did **not** appear in the physical-NIC pktmon capture. With the tunnel **stopped**, direct UDP/TCP DNS and TCP:443 all failed. Guard restart recovered to Idle, removed filters/rules and restored host HTTPS. Evidence: `...\final-20261229-180819\` (`DnsExfil-guarddown.*`). |
| P0-5a | WFP filter tamper during an active session (delete a filter) | **PASS** | Elevated run 21:25:15–21:25:22 on the installed 2.5.12-dev build: `wfp-tamper 4 delete` returned ok, installed count dropped 18→17, guard deactivated within ~4 s with `lastCleanupReason=isolation-missing`, and remaining filters were removed after the environment was swept. Evidence: `C:\Users\Public\RobloxVPN-Retest\run-20261229-212405\final\final-20261229-212424\report.txt`. |
| P0-5b | WFP action tamper (re-add a block filter with same key as Permit) | **NOT TESTED** | The third Tamper sub-scenario could not start: the free VPN provider was down at 21:25:26–21:26:22 ("VPN egress probe timed out"), so `wfp-tamper 4 permit` and the action-mismatch detection in `WfpIsolation.IsApplied` were not exercised end-to-end. The test script now classifies this as NOT TESTED (previously the partial run could be recorded as PASS). |
| P0-5c | Windows Firewall rule tamper during an active session (e.g. ICMP rule changed to Allow) | **PASS** | Elevated run 21:24:34–21:24:41 on 2.5.12-dev: the ICMPv4 rule action was changed to Allow while its name stayed the same; the guard detected it within ~3 s and deactivated with `lastCleanupReason=icmp-echo-unblocked`; tampered rules were removed after teardown. This validates the COM property check (`HNetCfg.FwPolicy2`, rule lookup by name). Evidence: `...\run-20261229-212405\final\final-20261229-212424\report.txt`. |
| P0-6 | Clean-machine installation with a maliciously pre-created `ProgramData` directory | **NOT TESTED** | Requires a clean Windows VM/device. Earlier elevated ACL/junction unit test passed (see below) but is not a full clean-machine install. |
| P0-7 | Actual Roblox installation, login, gameplay and voice chat through the protected session | **NOT TESTED** | Requires interactive human login and play; voice chat was never verified. |

### Earlier evidence (previous round, not re-run in this phase)

On **2026-12-29 17:26–17:28** the user ran, elevated, on the locally-hardened 2.5.10-dev build:

- `tests/Test-NoLeak.ps1` → `RESULT: PASS (41 checks, 0 failures, 0 skips)` — scenarios A (active
  session + physical-NIC capture), B (tunnel service stopped), C (guard process killed with SCM
  failure-restart disabled + tunnel stopped), D (WireGuard service process killed), E
  (launch-before-readiness), with evidence in
  `C:\ProgramData\RobloxVPN\reports\no-leak\no-leak-20261229-172602\`.
- Security unit tests → `pass=23 fail=0 skip=0` including the elevated pre-created ProgramData
  ACL/junction/owner test.

That PASS does **not** cover P0-1a/1b, P0-2a/2b, P0-3, P0-4 (direct sockets), P0-5a/5b/5c,
P0-6 (full clean install) or P0-7.

### Elevated runs for this phase (2026-12-29)

- **18:08–18:19** on installed 2.5.10-dev: EnvProcess PASS; DnsExfil evidence captured (see
  P0-4); blackhole via firewall was ineffective (see P0-2b); Arm PASS.
- **21:15–21:19** after installing 2.5.12-dev: activation failed because the new COM ICMP check
  looked up rules by numeric index; fixed in commit `7f560e9` (lookup is by rule name).
- **21:24–21:28** on the fixed 2.5.12-dev: Tamper(firewall) PASS, Tamper(WFP delete) PASS;
  Tamper(WFP permit), DnsExfil and Blackhole **NOT TESTED** because the free VPN provider stopped
  establishing a tunnel ("VPN egress probe timed out" / "VPN tunnel did not become ready").
  The overall scenario RUN is therefore NOT counted as PASS; sub-scenario results are listed
  individually above. Evidence: `C:\Users\Public\RobloxVPN-Retest\run-20261229-212405\`.

## P1 — Supply chain

| ID | Required item | Status | Evidence / remaining gap |
|----|---------------|--------|--------------------------|
| P1-1a | Authenticode signing implementation for the installer | **PASS** (self-signed path) | `build/package.ps1` signs the installer with `signtool` (PFX or certificate thumbprint), RFC3161 timestamps it, verifies `Get-AuthenticodeSignature = Valid` before hashing, and `build/publish-github.ps1` refuses a stable release unless the installer signature is valid (the maintainer can override explicitly with `-AllowUnsignedStable`). Self-signed test in `tests/Test-AuthenticodeSigning.ps1`: signature embedded, timestamp present, tampering invalidates it → PASS. Evidence: `reports/evidence/final-phase-20261229-authenticode-selftest.txt`. |
| P1-1b | Trusted production Authenticode signature on a published installer | **NOT TESTED** | No CA-issued code-signing certificate exists on this machine. Self-signed certificates show `UnknownError` (untrusted root) by design. The stable **v2.5.12** and dev **v2.5.13-dev** installers (published 2026-12-29 21:40–21:41) are intentionally unsigned via `-AllowUnsignedStable` / dev channel; they are protected by the signed Ed25519 manifest, SHA-256 and signed provenance only. Existing v2.5.10 / v2.5.12-dev are also unsigned. |
| P1-2a | TPM/CNG-backed protection of the Ed25519 private signing key | **PASS** | `RobloxVpn.Cli protect-signing-key` sealed the real Ed25519 seed with a non-exportable CNG RSA key in **Microsoft Platform Crypto Provider** (TPM), RSA-OAEP-SHA256. Blob: `%LOCALAPPDATA%\RobloxVPN-Signing\update-signing-key-2026.rvpn-cng.json`. Signing a manifest with `--cng-blob` and verifying it succeeded; software KSP path also passed in unit tests (24 pass / 1 admin-only skip). Evidence: `reports/evidence/final-phase-20261229-cng-tpm.txt`. |
| P1-2b | Retire the unencrypted PEM copy of the signing key | **PASS** | The CNG blob was re-verified by signing and verifying a manifest with the TPM-backed key; then the user-level `ROBLOX_VPN_SIGNING_KEY` was pointed at `%LOCALAPPDATA%\RobloxVPN-Signing\update-signing-key-2026.rvpn-cng.json` and the plaintext PEM was deleted (2026-12-29 ~21:37). Only the sealed blob remains in the signing folder. Note: the blob is only usable with the non-exportable TPM key on this Windows user/machine; there is no portable plaintext backup. |
| P1-3a | Reproducible-build documentation + local release provenance | **PASS** (local) | Added `docs/REPRODUCIBLE_BUILDS.md`. `build/package.ps1` writes `*.provenance.json` (source commit, dirty flag, SDK, installer hash/size, Authenticode info); `RobloxVpn.Cli sign-file` / `verify-file` sign/verify it with Ed25519; `build/publish-github.ps1` refuses dirty trees and uploads signed provenance. Verified locally on a test build (dirty=true recorded) and on a signed/verification round-trip; tampering the file is rejected. |
| P1-3b | Bit-reproducible installer rebuild | **NOT TESTED** | The installer/Inno build is not yet bit-reproducible. The provenance asset binds metadata to the installer hash; it does not prove a byte-identical rebuild. |
| P1-3c | Published signed provenance for a release | **PASS** for v2.5.12 and v2.5.13-dev; older releases lack it | Both new releases publish `.provenance.json` + `.sig.json`. `build/verify-release.ps1` verified Ed25519 signatures, installer-hash/version binding and source commits in main and mirror: stable `v2.5.12` → `ef3849816d2cf9b4f3446e917574c4c689eaf453`; dev `v2.5.13-dev` → `58b441a294409313d0532b2ccc036b848a104a79`; both `sourceDirty=false` (**34 checks, 0 failures, 0 notes**, 2026-12-29 21:42). `v2.5.12-dev` (commit `1336710`) also had verified provenance; v2.5.10 / older releases do not. |
| P1-4 | Stable release assets match the exact reviewed source commit | **PASS** for stable v2.5.12; **NOT TESTED** for older v2.5.10 | Stable `v2.5.12` carries signed provenance binding its installer hash (`58eebafb…009b`, 10.4 MB) to clean commit `ef3849816d2cf9b4f3446e917574c4c689eaf453`; the installer is intentionally unsigned. This proves publisher-recorded provenance, not a bit-identical independent rebuild (still NOT TESTED). Old stable v2.5.10 has no signed provenance and tag history does not prove it. |
| P1-5a | Current stable/dev feed manifests verify against the pinned Ed25519 key | **PASS** | After publishing stable 2.5.12 and dev 2.5.13-dev: `build/verify-release.ps1` verified both manifests, installer SHA-256/size/URL, `.sha256`, and both signed provenance assets in `hep9/RobloxVPN` and mirrored in `hep9/RobloxVPN-Releases` — **34 checks, 0 failures, 0 notes** (2026-12-29 21:42). |
| P1-5b | Every published release asset checked | **PASS** (archive hashes) | `build/verify-release.ps1 -AllReleases`: all **23** release installers match their published `.sha256` assets (43 checks total, 0 failures). Evidence: `reports/release-verification/20261229-175531/`. |
| P1-5c | Every historical release verified against a **signed manifest** | **NOT TESTED / NOT VERIFIABLE** | Only the current channel feeds are signed; the 22 earlier releases predate manifest signing and have no signed manifest or signed provenance asset. Hash-matching their `.sha256` proves archive consistency only, not authenticity/provenance. |

## P2 — Independent verification and transparency

| ID | Required item | Status | Evidence / remaining gap |
|----|---------------|--------|--------------------------|
| P2-1 | External security review requested/performed | **NOT TESTED** | Not requested or performed. Public brief is ready in `docs/EXTERNAL_SECURITY_REVIEW.md`. |
| P2-2a | Sanitized test reports published | **NOT TESTED** | `tests/helpers/Sanitize-Evidence.ps1` copies/redacts `.txt`/`.json` reports (IPv4/IPv6/MAC/e-mail/user paths/hostname/token patterns). Existing evidence under `C:\ProgramData\RobloxVPN\reports` was not readable as a non-admin, and nothing was published. |
| P2-2b | Complete packet captures published with sensitive data removed | **NOT TESTED** | Raw `.pcapng`/`.etl` captures are deliberately not copied by the sanitizer; a vetted packet anonymizer and manual review are still required. No captures were published. |
| P2-3a | CI workflow for non-destructive regression checks | **PASS** (authored + local equivalent) | Workflow source is `docs/CI_SECURITY_WORKFLOW.yml` (ready to copy to `.github/workflows/security.yml`): build, PowerShell syntax check, non-admin security tests, signed feed verification, release verification; scheduled job checks all release assets. Local equivalent run: 23 PowerShell files parsed with 0 errors; security tests 24 pass / 0 fail / 1 skip (admin-only); feeds verified; all release hashes 43/43. |
| P2-3b | CI workflow actually executed on GitHub Actions | **NOT TESTED** | The GitHub token available to this session has `repo` but not the `workflow` scope, so GitHub rejects any push that creates `.github/workflows/security.yml`. The workflow is stored as `docs/CI_SECURITY_WORKFLOW.yml` until it can be added by a token with the workflow scope (or via the GitHub web UI). It has not run on GitHub Actions. |
| P2-3c | Elevating/destructive security scenarios in CI | **NOT TESTED / NOT APPLICABLE to hosted runner** | The destructive P0 scenarios need elevated Windows, real services, a working WireGuard config, a TPM/reboot and human interaction; they are not part of the hosted CI workflow and remain manual runs (`Test-FinalVerification.ps1`, `Test-Reboot.ps1`). |
| P2-4 | Threat model and vulnerability status maintained | **PASS** (documentation) | Added `docs/THREAT_MODEL.md`; vulnerability status remains in `docs/VULNERABILITY_REPORT.md`. Documentation is not a runtime test. |

## Commands to close the NOT TESTED items

Run from an **elevated** PowerShell in the repository root, with a working WireGuard config and no
user session active:

```powershell
# P0-3, P0-4, P0-5a/b/c, P0-2b (writes evidence to C:\ProgramData\RobloxVPN\reports\final-verification\)
powershell -NoProfile -ExecutionPolicy Bypass -File .\tests\Test-FinalVerification.ps1

# P0-1a / P0-1b (two-phase; reboot/power-cut between phases)
powershell -NoProfile -ExecutionPolicy Bypass -File .\tests\Test-Reboot.ps1 -Phase Arm
#    ... reboot normally or hold the power button, then after boot:
powershell -NoProfile -ExecutionPolicy Bypass -File .\tests\Test-Reboot.ps1 -Phase Verify

# P1-1b after obtaining a CA-issued code-signing certificate
.\build\package.ps1 -Version <x.y.z> -Channel dev -CodeSigningCertThumbprint <thumbprint>  # or -CodeSigningPfx <pfx> -CodeSigningPfxPassword <pw>
# P1-3c / P1-4: commit, then publish with the CNG blob (requires explicit user "publish" instruction and a valid Authenticode cert for stable)
$env:ROBLOX_VPN_SIGNING_KEY = Join-Path $env:LOCALAPPDATA 'RobloxVPN-Signing\update-signing-key-2026.rvpn-cng.json'
.\build\publish-github.ps1 -Version <x.y.z> -Channel release -CodeSigningCertThumbprint <thumbprint>
```

A scenario is only **PASS** when the elevated run writes a report whose checks all pass. Code
inspection or a prepared script is never sufficient.

## Post-publication fixes (2026-12-29 21:52–21:58) — published as stable **v2.5.13** and dev **v2.5.14-dev**

- **VPN endpoint failure (user-reported "VPN tunnel did not become ready"):** the configured
  primary endpoint was unreachable while the alternative endpoint in the config comments worked.
  `Cli.exe test-vpn` verified the alternative (egress verified) and saved it. On the installed
  **2.5.14-dev** local build, elevated checks showed:
  - normal activation with the working endpoint → **PASS** (guard Active, 18 filters, VPN
    verified, egress US, 21:56:40);
  - auto-fallback test: primary temporarily forced to unreachable `192.0.2.1:51820`, guard tried
    it twice, logged "primary endpoint failed; trying an alternative endpoint", verified the
    alternative in ~3 s and saved it as active → **PASS** (21:57:33–21:57:38); original config
    restored afterwards.
  - Code: `VpnManager.EnsureReadyAsync` now tries up to 4 endpoint candidates from the config
    comments, persists the first verified one, and restores the original if all fail. Evidence:
    `C:\Users\Public\RobloxVPN-Retest\verify-2514-20261229-215628\run.log`.
- **Big green button:** now starts **only** the VPN + RobloxEnv isolation (`EnsureProtectedAsync`);
  it never launches Roblox. The Roblox tile/sidebar buttons (still locked until protection is
  verified) launch Roblox via `StartRobloxAsync`. VPN-only sessions are not auto-stopped when no
  app is running; closing Roblox after a later launch still ends the session. Build succeeded;
  installed as 2.5.14-dev; **manual UI click test NOT TESTED**.
- **Roblox reinstall robustness:** added (a) reuse of a fresh, Roblox-signed cached installer
  instead of downloading on every reinstall, (b) Roblox discovery fallback to the conventional
  and Windows-registry profile paths (avoids a stale profile path making an installed Roblox look
  missing), and (c) re-resolving the newest `RobloxPlayerBeta.exe` on the retry after a failed
  launch (Roblox self-update). Elevated `find-roblox` returned
  `C:\Users\RobloxEnv\AppData\Local\Roblox\Versions\version-dad5a61e875c45b3\RobloxPlayerBeta.exe`
  and its Authenticode signature is **Valid**, subject **Roblox Corporation** (21:57:41–21:57:43).
  The earlier likely root cause of the repeated-reinstall complaint — the guard killing the
  Roblox installer as soon as `RobloxPlayerBeta.exe` appeared — was already fixed in
  v2.5.5/v2.5.6; actual install/login/gameplay/voice remains **NOT TESTED** (P0-7).
- **Published (user command, 2026-12-29 22:00–22:01):** stable **v2.5.13** (release id
  502877254, installer SHA-256
  `940a754beacd2409c91a7f781db343d25071450be6452391203c01373dbca7a7`, provenance sourceCommit
  `6d7bab534dfee6f71408964e7f369193ead04caf`, unsigned Authenticode via `-AllowUnsignedStable`)
  and dev **v2.5.14-dev** (id 502878284, SHA-256
  `d8776cbafe72cd89a9d03b6d23f818553b942763adce9dc4a97a3733052a4881`, provenance sourceCommit
  `a48801d07766df9ae31848d9e29c2a6415d79b93`). Source commit `6d7bab5` and docs are pushed to
  `main`; feeds updated in `hep9/RobloxVPN` and `hep9/RobloxVPN-Releases`.
- **Post-publication verification (22:02–22:03):** `build/verify-release.ps1` → **34 checks,
  0 failures, 0 notes** for both channels (manifests, installer size/hash/URL, `.sha256`, signed
  provenance). `C:\ProgramData\RobloxVPN\config\RobloxVPN.conf` is back on its working endpoint
  (IPv6 primary, IPv4 alternative) after the fallback test. Installed local app is 2.5.14-dev
  (local build hash `0BDB63…`; published dev build was rebuilt from the feed commit, hash
  `D8776C…`).

## Hotfix — Roblox closed a few seconds after launch (2026-12-29 22:05–22:19)

**Reported symptom:** with the VPN working, Roblox closed a few seconds after being launched from
the app.

**Root causes (from elevated app.log + Roblox logs):**

1. At 22:05:16 `Roblox launched as RobloxEnv, pid 65020`; at 22:05:32 the guard logged
   `stopping session (icmp-echo-unblocked)` and `Stopped 1 process(es) owned by the environment
   account`. The Roblox process was killed by the guard because a single COM check of the two ICMP
   firewall rules returned a negative result ~16 s after activation. No Roblox crash was logged;
   the error was a single-sample false negative in `IcmpEchoBlocker.AreBlocked`.
2. After adding a recheck, a second test found `IsSessionLiveForCurrentOwnerAsync` returning false
   right after Roblox's window appeared (the status snapshot transiently reported
   `handshakeFresh=false` / `wg.exe` handshake 0 while the guard itself was still Active and
   healthy). `StartRobloxAsync` then called `StopEnvironmentAsync` and killed Roblox.
3. During that test run the test harness also saw transient .NET "paging file is too small"
   failures when spawning extra CLI polling processes during Roblox startup; this was load on the
   test environment, not an app-level fault. A lighter test avoided it.

**Fixes:**

- `GuardService.MonitorAsync`: on an ICMP-rule check failure, log the exact message, wait 1.5 s,
  recheck, and deactivate only if it still fails (`icmp-echo-unblocked`); log recovery when the
  recheck passes. A transient COM/firewall lookup can no longer tear down a healthy session.
- `ProtectionOrchestrator.IsSessionLiveForCurrentOwnerAsync`: 3 attempts with 800 ms delay;
  relies on the guard's authoritative Active state (`Phase`, `IsolationApplied`, `VpnVerified`,
  owner PID/heartbeat) instead of re-evaluating a transient `wg.exe` handshake snapshot.
- `WaitForRobloxWindowAsync` and the retry path tolerate transient process-enumeration errors
  instead of aborting/killing Roblox; the launch catch logs the full exception.
- `RobloxVpn.Cli icmp-check`: diagnostic that prints the ICMP rule verification result.

**Verified on installed 2.5.15-dev:**

- Protection-only session: `guard Active`, `icmp-check` returned ok continuously for 54 s
  (18 `ok=true` samples) until the test owner intentionally ended the session.
- Roblox launch soak: `session --app roblox --max-seconds 45`; after **38 s** the guard was
  `Active`, 18 filters, VPN verified (`US`), `handshakeFresh=true`, `icmp-check` ok, a
  `RobloxPlayerBeta.exe` process was still running, and app.log showed
  `Session (roblox): start ok: Roblox started (PID 89316)`. The session stayed Active until the
  test owner was stopped. Evidence:
  `C:\Users\Public\RobloxVPN-Retest\launch-long-20261229-221827\run.log`.
- **Still NOT TESTED:** actual interactive login/gameplay/voice after a long session (P0-7).
- **Published (user command, 2026-12-29 22:21–22:22):** stable **v2.5.14** (release id
  502901807, installer SHA-256
  `4e8c3339b697f172c907ca135127ff06cb777c1953f5046aaf7fcfe35905e107`, provenance sourceCommit
  `823edb76b69aea3a1e7af47d15a3d736d7b69453`, manifest expires `2027-06-27T19:19:55Z`) and dev
  **v2.5.15-dev** (id 502904415, SHA-256
  `055b8a1d7c058c108cb6741c0b94ab6ede512fabf59f9ae9c916dcd523c57b5e`, provenance sourceCommit
  `eb4ba9a8c9f17ca7a9f4f095a35d43feb3a7e1e8`, manifest expires `2027-06-27T19:21:45Z`).
  Installers are Authenticode-unsigned (stable via explicit `-AllowUnsignedStable`); Ed25519
  manifests and provenance are signed. Source `823edb7` is pushed to `main`; feeds updated in
  `hep9/RobloxVPN` and `hep9/RobloxVPN-Releases`. Post-publish `verify-release.ps1` →
  **34 checks, 0 failures, 0 notes** (22:22).
