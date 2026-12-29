# ✅ VERIFYING_RELEASES — check what you download

The currently published Roblox VPN installers are **not Authenticode code-signed yet**, so
Windows SmartScreen may warn. Do not rely on the warning alone: verify the file's SHA-256
against the signed manifest, or build from source. `build\package.ps1` now supports
Authenticode signing (`-CodeSigningPfx` / `-CodeSigningCertThumbprint`). Stable publishing is
refused by default without a valid signature, but the maintainer can explicitly publish an
unsigned stable release with `-AllowUnsignedStable` (as done for the releases before a CA-issued
certificate is available). Unsigned installers are bound to their signed Ed25519 manifest,
SHA-256 and signed provenance only; SmartScreen will warn.

## 1. ⬇️ Download from the official place

- Latest stable: <https://github.com/hep9/RobloxVPN/releases/latest>
- All releases (stable + dev pre-releases): <https://github.com/hep9/RobloxVPN/releases>
- The source is in the same repository: <https://github.com/hep9/RobloxVPN>

Only install a file named `RobloxVPN-Setup-<version>.exe` that you downloaded from this
GitHub repository's Releases page. The release page also has a `.sha256` asset.

## 2. 🔢 Verify the SHA-256

On Windows PowerShell:

```powershell
$file = '.\RobloxVPN-Setup-2.5.9.exe'   # the installer you downloaded
(Get-FileHash -LiteralPath $file -Algorithm SHA256).Hash
Get-Content "$file.sha256"
```

The hash printed by `Get-FileHash` must match the hash in the `.sha256` file **and** the
`sha256` value in the channel manifest on GitHub:

- Stable: <https://raw.githubusercontent.com/hep9/RobloxVPN/main/feed/update-stable.json>
- Dev: <https://raw.githubusercontent.com/hep9/RobloxVPN/main/feed/update-dev.json>

The manifest also contains the exact expected file size and the download URL. Always use the
live manifest for the version you are installing. Manifests are Ed25519-signed with the pinned
key `rvpn-26b7af5c`; the built CLI can verify one:

```powershell
dotnet RobloxVpn.Cli.dll verify-manifest .\update-stable.json
```

Newer releases also publish `.provenance.json` + `.provenance.json.sig.json` assets recording
the source commit and clean/dirty state that produced the installer hash. The full feed/release
verification script is read-only:

```powershell
.\build\verify-release.ps1            # current signed stable + dev feeds/assets
.\build\verify-release.ps1 -AllReleases   # also hash-check every published installer
```

If `Get-FileHash` does not match, **do not run the file** — delete it and download again
from the official Releases page.

## 3. 🔏 Verify the signature of the built-in prerequisites (optional, advanced)

The bundled prerequisites are signed by their vendors:

```powershell
Get-AuthenticodeSignature .\vendor\wireguard\wireguard-amd64-1.1.1.msi   # WireGuard LLC
Get-AuthenticodeSignature .\vendor\webview2\MicrosoftEdgeWebview2Setup.exe # Microsoft Corporation
```

`vendor/SHA256SUMS.txt` and `third_party/SHA256SUMS.txt` list the hashes of the binaries
included in the repository.

## 4. 🛠️ Build from source instead

If you do not want to trust a prebuilt installer, build it yourself with the .NET 10 SDK:

```powershell
git clone https://github.com/hep9/RobloxVPN.git
cd RobloxVPN
dotnet build src\RobloxVPN.sln -c Release

# Optional: build your own installer (downloads Inno Setup 6.7.4, hash+signature verified)
powershell -NoProfile -ExecutionPolicy Bypass -File .\build\package.ps1 -Version 2.5.10-dev -Channel dev
```

The solution targets `net10.0-windows` and uses the MIT-licensed dependencies listed in
`THIRD_PARTY_NOTICES.md`. The installer built locally is written to `dist\dev\` or
`dist\release\` with its own `.sha256`.

## 5. ❓ What a hash can and cannot prove

- ✅ **Integrity:** the file is the exact file described by the manifest; a corrupted or
  swapped download is rejected by the app's updater (size + SHA-256 checked before running).
- ✅ **Update helper:** the helper script checks the SHA-256 again immediately before
  silently running the installer.
- ⚠️ **Identity:** a SHA-256 in an unsigned manifest shows agreement with the GitHub-hosted
  manifest, not a cryptographic statement by a code-signing certificate. If the GitHub
  repository/account is compromised, both could change. Code signing of the installer is on
  the project roadmap.
- 🧾 **Source:** the repository contains the full source and build scripts; comparing the
  signed provenance asset (source commit, dirty flag, installer hash) with a source checkout is
  encouraged. Reproducibility limits are documented in `docs/REPRODUCIBLE_BUILDS.md`.
