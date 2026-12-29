# 🔐 Security Policy

## 📣 Reporting a vulnerability

Please report security issues **privately**:

1. Open the repository's **Security** tab → **Report a vulnerability** (GitHub Private
   Vulnerability Reporting is enabled).
2. Include the affected version/commit, steps to reproduce, impact, and any proof-of-concept.
3. Please do not open a public issue for an exploitable vulnerability until a fix or
   mitigation is available.

You can expect an initial acknowledgement and a good-faith effort to investigate and fix
reported issues. This is a volunteer open-source project; no bug-bounty or response-time
SLA is offered.

## 📚 Security documentation

- 🧭 [docs/SECURITY.md](docs/SECURITY.md) — threat model, guarantees, trust boundaries,
  network endpoints, residual risks and FAQ.
- 🧾 [docs/SECURITY_AUDIT.md](docs/SECURITY_AUDIT.md) — maintainer code review notes
  (WFP, guard, VPN, updater, packaging/PowerShell), findings fixed, and open items.
- 🚨 [docs/VULNERABILITY_REPORT.md](docs/VULNERABILITY_REPORT.md) — P0/P1 hardening status
  (FIXED / PARTIALLY FIXED / UNRESOLVED), fixes, evidence and remaining limitations.
- 🧪 [docs/NO_LEAK_TESTING.md](docs/NO_LEAK_TESTING.md) — packet-capture "Proof of No Leak"
  test suite and what has / has not been verified yet.
- 🔏 [docs/UPDATE_SIGNING.md](docs/UPDATE_SIGNING.md) — Ed25519 update manifest signatures,
  pinned public key and rotation procedure.
- ✅ [docs/VERIFYING_RELEASES.md](docs/VERIFYING_RELEASES.md) — how to verify a downloaded
  installer (SHA-256 / manifest) or build from source.
- 🧪 [docs/TESTING.md](docs/TESTING.md) — how to run the fail-closed and lifecycle tests.

## ⚠️ Honest scope note

Roblox VPN is an account + Windows Filtering Platform (WFP) + WireGuard isolation layer for
the official Roblox client. It is **not a virtual machine**, the guard service runs as
LocalSystem, the installer is not code-signed yet, and the project has **not** had an
independent third-party security audit. See [docs/SECURITY.md](docs/SECURITY.md) before
deploying it on a machine you care about.

Please never include VPN private keys (`RobloxVPN.conf`), `env-password.dpapi`,
`settings.json`, or full machine logs in a public issue or pull request.
