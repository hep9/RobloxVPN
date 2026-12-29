# RobloxVPN Threat Model

**Last updated:** 2026-12-29. This document describes what RobloxVPN is designed to protect
against, the assumptions it relies on, and what is explicitly **out of scope**. Verification status
for each control is tracked in [FINAL_VERIFICATION.md](FINAL_VERIFICATION.md); per-finding status is
in [VULNERABILITY_REPORT.md](VULNERABILITY_REPORT.md).

## 1. What the product does

RobloxVPN runs the official Roblox player inside a dedicated, normally disabled local Windows
account (`RobloxEnv`) and, only for the duration of an explicit session, isolates that account's
network access with Windows Filtering Platform (WFP) filters while a WireGuard tunnel is up.
Internet egress for `RobloxEnv` is allowed only through the tunnel interface; DNS is allowed only
through the tunnel; ICMP echo is blocked machine-wide for the duration of the session. When the
session ends, fails or the guard dies, the system tears down fail-closed: the account is disabled
and every process owned by its SID is swept **before** persistent filters/ICMP rules are removed
and the tunnel is stopped. The host account's internet/LAN is never globally blocked.

## 2. Assets to protect

| Asset | Why it matters |
|-------|----------------|
| Host account data (browser sessions, files, credentials, DSH agent, other apps) | `RobloxEnv` must not be able to reach host user data or use the host's network identity |
| Host IP address / location / LAN | Should not be exposed by Roblox or by anything running under `RobloxEnv` |
| Integrity of the isolation (WFP filters, ICMP rules, account state, tunnel binding) | A failure here is a direct leak path |
| Update channel and signing keys | Compromised updates would be remote code execution for every installation |
| Installer and release artifacts | Must come from reviewed source and be tamper-evident |
| Session/secret files (`RobloxVPN.conf`, DPAPI environment password, settings, state/IPC) | Secrets and integrity of guard/owner communication |

## 3. Trust boundaries and assumptions

1. **The machine's administrator is trusted.** A local administrator or kernel-mode malware can
   disable WFP, the guard service, the tunnel, or rewrite firewall rules. RobloxVPN is an isolation
   mechanism for the `RobloxEnv` account, **not a virtual machine** and not a defense against an
   elevated host attacker.
2. **Windows and the WireGuard driver/service are trusted components.** WFP, the WireGuard
   tunnel service, and Windows Firewall (MpsSvc) must behave correctly and be kept updated.
3. **The VPN provider is trusted for exit privacy.** RobloxVPN verifies tunnel/handshake/probe
   health and refuses a config with `AllowedIPs = /0` (it uses split `/1` routes), but it cannot
   make the provider honest or ensure a particular country's egress beyond its own probe.
4. **The installed Roblox client is trusted** to be the official signed binary launched by the
   orchestrator; Roblox's own code then runs with the same isolation as any other `RobloxEnv`
   process.
5. **The update signing private key is held only by the operator**, outside the repository, and on
   the developer machine protected by a non-exportable CNG key (TPM-backed where available).
6. **Public GitHub and the pinned public key** are trusted for update authenticity. The
   `PinnedKeys` table in source is the root of trust; rotation requires shipping a client that
   trusts the new key before revoking the old one.

## 4. Adversaries and threats in scope

### A. Untrusted code running as `RobloxEnv` (game content, Roblox client, arbitrary exe)

The main adversary: any process the `RobloxEnv` account can start (including `cmd.exe`,
`powershell.exe`, `curl.exe`, or a copy of an executable under a random name) is treated as
potentially malicious.

- **Threat:** direct TCP/UDP/ICMP/DNS egress outside the tunnel, LAN access, IPv6 bypass.
- **Control:** per-account WFP ALE filters (permit tunnel only; block off-tunnel; loopback
  only), machine-wide DNS port 53 filters (tunnel-only; persistent), ICMPv4/v6 echo blocks.
- **Threat:** surviving after the session stops and gaining direct internet once filters are gone.
- **Control:** account is disabled at activation/teardown; every process owned by the
  `RobloxEnv` SID is swept (not just known Roblox image names) and filters are removed only after
  zero SID-owned processes remain; late-spawned processes re-apply isolation. Idle sweeps repeat.
- **Threat:** exhausting or racing the guard (spawn during teardown, owner death).
- **Control:** heartbeat/owner liveness, guard monitor, startup recovery, fail-closed cleanup.

### B. Guard crash / service stop / tamper

- **Threat:** killing the guard (or TSCM failure actions disabled) removes isolation.
- **Control:** all 18 WFP filters and both ICMP rules are persistent; they survive guard death;
  startup recovery/CLI cleanup only removes them after disabling the account and confirming no
  `RobloxEnv` processes. After boot, the guard (automatic/delayed) recovers stale state.
- **Threat:** tampering with a filter/rule while a session is active (delete, or re-add with same
  key as Permit, change rule name/action/profile).
- **Control:** guard's 5-second monitor verifies filter existence **and** expected action, weight,
  layer, persistent flag and condition keys via WFP; ICMP rules are verified by COM properties
  (enabled/outbound/block/protocol/type/all profiles). Any mismatch deactivates fail-closed.
  Tamper scenarios are automated in `tests/Test-FinalVerification.ps1` (status: NOT TESTED until
  elevated run).

### C. Tunnel / network failures

- **Threat:** WireGuard service stops, adapter goes down, handshake expires, probe fails, or the
  remote server silently blackholes traffic while the interface stays Up.
- **Control:** monitor checks service/adapter/LUID/handshake and runs egress probes (2 consecutive
  failures deactivate); on any failure the environment is torn down fail-closed. Blackhole
  behaviour is tested via a local firewall drop of the endpoint (`-Scenario Blackhole`, NOT TESTED
  in the recorded run) and must also be tested against a real remote blackhole (NOT TESTED).

### D. Update and supply chain

- **Threat:** malicious update manifest/feed or compromised release account.
- **Control:** manifests are Ed25519-signed over all signed fields; the public key is pinned in
  source with validity window/rotation/revocation; unsigned, tampered, downgrade, future-signed,
  expired, overlong-lifetime and unknown/revoked-key manifests are rejected (unit tests PASS).
  Downloads require SHA-256 from the signed manifest; the installer is checked before running.
- **Threat:** stolen Ed25519 private key from the developer machine.
- **Control:** private key stays outside the repo; can be sealed with a non-exportable CNG RSA key
  (TPM-backed on this machine) and used only through `--cng-blob`; Authenticode certificate
  separate. The original plaintext PEM still exists until the operator removes it (NOT TESTED).
- **Threat:** installer tampered in transit or fake installer delivered to users.
- **Control:** SHA-256 manifest + Ed25519 + planned Authenticode signing of the installer. The
  signing implementation is tested with a self-signed cert; a trusted production certificate has
  not been used (NOT TESTED) and the published installers are currently unsigned.
- **Threat:** build not matching reviewed source.
- **Control (new, not yet exercised on a published release):** `reports/...provenance.json` records
  source commit/dirty flag/toolchain/installer hash; publish signs it with Ed25519, refuses a dirty
  tree, and uploads it as a release asset; `build/verify-release.ps1` can verify it. The installer is
  not yet bit-reproducible, so this is provenance, not a reproducible-build proof.

### E. Local filesystem attacks before installation / at runtime

- **Threat:** attacker pre-creates `C:\ProgramData\RobloxVPN` (permissive ACL, junction/symlink)
  and plants/tampers files (settings, config, state, IPC responses).
- **Control:** `SecureFileSystem.EnsureSecureDirectory` rejects reparse points (root/ancestors/
  children), takes ownership for Administrators and replaces DACLs with SYSTEM + Administrators
  FullControl; atomic writes via random temp + ACL + replace; handle identity validated with
  `GetFinalPathNameByHandleW` on reads (`OpenReadExact`) to detect TOCTOU/junction swaps. Elevated
  unit tests cover pre-created ACL/junction/owner; full clean-machine installation with
  pre-created ProgramData has NOT been tested.

### F. Local non-admin attacker / other standard users

They cannot modify ProgramData ACL-protected files or WFP/firewall state (requires
administrator), and `RobloxEnv` is disabled outside sessions. This boundary assumes Windows ACLs
and service permissions are intact; a local admin is trusted (see §3).

## 5. Explicitly out of scope

- Local administrator/kernel compromise, malicious drivers, debugger/physical access, DMA attacks.
- TPM/hardware attacks against the CNG key, or platform firmware compromise.
- Roblox account compromise, in-game scams/cheats, or Roblox's own server-side security.
- VPN provider logging/collusion, ISP-level traffic analysis that deanonymizes the user, or
  correlation attacks outside the tunnel.
- Third-party antivirus/EDR interference with WFP/tunnel/guard; forced uninstall by an admin.
- Protecting the host while an administrator deliberately disables protections (e.g. `sc stop
  RobloxVpnGuard`, `netsh`/PowerShell firewall edits) — by design this fails closed for `RobloxEnv`
  only until an administrator restores/cleans up.
- Voice chat audio quality/device conflicts (availability, not network isolation).
- Offline/physical theft of the unencrypted PEM backup if the operator keeps one.

## 6. Residual risks / open verification items

See the matrix in [FINAL_VERIFICATION.md](FINAL_VERIFICATION.md). As of 2026-12-29 the most
important unverified items are:

1. Real reboot and forced power interruption recovery (P0-1) — **NOT TESTED**.
2. Real remote-server blackhole while the interface stays up (P0-2a) — **NOT TESTED**.
3. Custom executable under `RobloxEnv` + SID sweep (P0-3) — **NOT TESTED**.
4. Direct UDP/TCP DNS exfiltration with guard dead (P0-4) — **NOT TESTED**.
5. WFP/firewall tamper detection end-to-end (P0-5) — **NOT TESTED**.
6. Clean-machine install with attacker-precreated ProgramData (P0-6) — **NOT TESTED**.
7. Real Roblox install/login/gameplay/voice-chat through the protected session (P0-7) — **NOT TESTED**.
8. Trusted production Authenticode certificate and signed release (P1-1b) — **NOT TESTED**.
9. Retirement of the plaintext Ed25519 PEM (P1-2b) — **NOT TESTED**.
10. Bit-reproducible installer and per-release signed provenance for existing assets (P1-3b/c, P1-4) — **NOT TESTED**.
11. External security review and publication of sanitized captures/reports (P2-1, P2-2) — **NOT TESTED**.

Code inspection or a prepared test script is never reported as a PASS for any of these.
