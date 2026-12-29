# External Security Review — Request Brief

**Status: NOT REQUESTED / NOT PERFORMED (as of 2026-12-29).** This brief is ready to send to an
independent reviewer; no review has taken place and no claims of independent verification are made.

## Target

- Repository: https://github.com/hep9/RobloxVPN (MIT), branch `main`
- Product: RobloxVPN for Windows x64 — WireGuard tunnel + per-account Windows Filtering Platform
  (WFP) isolation for a dedicated `RobloxEnv` local account, plus a guarded session lifecycle.
- Binaries: GitHub Releases `v2.5.10` (stable) and `v2.5.11-dev` (dev). Both are currently
  **Authenticode-unsigned**; they are bound to their update manifests by SHA-256 and Ed25519.
- Report a vulnerability privately via GitHub **Security → Report a vulnerability**
  (`SECURITY.md`), not a public issue.

## Scope of review requested

1. **Isolation logic** (`src/RobloxVpn.Core/WfpIsolation.cs`, `IcmpEchoBlocker.cs`,
   `GuardService.cs`, `NativeMethods.cs` / `EnvironmentProcessManager`):
   - per-account WFP filter correctness (IPv4/IPv6, TCP/UDP, loopback, DNS port 53 tunnel-only),
   - guard crash/restart, startup recovery, owner loss, tunnel/handshake/probe failure,
   - teardown ordering: disable account → SID sweep → only then remove filters/rules/stop tunnel,
   - tamper detection (`IsApplied` identity check; ICMP firewall COM verification),
   - race conditions (process spawn during teardown, owner heartbeat, stale IPC).
2. **Account and secret handling** (`EnvironmentAccount.cs`, `SecretStore.cs`, `AppSettings.cs`,
   `SecureFileSystem.cs`): DPAPI secret, ACL/owner/reparse handling of `C:\ProgramData\RobloxVPN`,
   handle-identity checks, IPC file validation.
3. **Update and supply chain** (`UpdateService.cs`, `UpdateSignature.cs`, `SigningKeyStore.cs`,
   `build/publish-github.ps1`, `build/package.ps1`): Ed25519 manifest verification and key
   rotation/revocation, CNG/TPM key sealing, Authenticode signing integration, provenance signing,
   release-verification tooling.
4. **Installer and first-run** (`SetupService.cs`, `packaging/RobloxVPN.iss`): pre-created
   ProgramData, privileged file operations, prerequisite verification, uninstall behaviour.
5. **Documentation accuracy**: threat model (`docs/THREAT_MODEL.md`) and verification matrix
   (`docs/FINAL_VERIFICATION.md`) must not overstate what was tested.

## Out of scope

- Local administrator/kernel compromise, physical access, TPM hardware attacks.
- Roblox account/game security, VPN provider logging/collusion.
- Third-party components (WireGuard, .NET, WebView2, Roblox) beyond how they are invoked/verified.

## Materials provided

- Source at the commit under review (tag/commit recorded by the requester).
- `docs/THREAT_MODEL.md`, `docs/SECURITY.md`, `docs/SECURITY_AUDIT.md`,
  `docs/VULNERABILITY_REPORT.md`, `docs/FINAL_VERIFICATION.md`,
  `docs/NO_LEAK_TESTING.md`, `docs/TESTING.md`, `docs/UPDATE_SIGNING.md`,
  `docs/REPRODUCIBLE_BUILDS.md`.
- Test suites: `tests/security` (unit tests), `tests/Test-NoLeak.ps1` (elevated packet-capture
  suite), `tests/Test-FinalVerification.ps1` (remaining P0 scenarios), `tests/Test-Reboot.ps1`
  (two-phase reboot), `tests/Test-Isolation.ps1`, `tests/Test-FailClosed.ps1`,
  `tests/Test-Setup.ps1`, `tests/Test-AssociationFlow.ps1`.
- Signed update manifests and `build/verify-release.ps1` (verifies feeds, hashes, and signed
  provenance when present).

## Known gaps the reviewer should see

See `docs/FINAL_VERIFICATION.md` for the full matrix. At the time of writing, these critical
scenarios are **NOT TESTED**: real reboot / forced power interruption, real remote-server
blackhole, custom executable under `RobloxEnv` SID sweep, direct UDP/TCP DNS exfiltration with the
guard dead, WFP/firewall tamper end-to-end, clean-machine install with attacker-precreated
ProgramData, real Roblox login/gameplay/voice chat, trusted production Authenticode signature,
retirement of the plaintext Ed25519 PEM, bit-reproducible installer, signed provenance on
published assets, external review itself, and publication of sanitized captures/reports.

## Requested deliverables from the reviewer

- Findings with severity, affected file/lines, reproduction steps and a suggested fix.
- Confirmation of which controls were verified dynamically vs. by code inspection.
- A short statement on residual risks and any blocking issue for a stable release.
