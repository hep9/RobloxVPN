# Reproducible Builds and Release Provenance

This document describes how a RobloxVPN release is built, what is deterministic today, what is
not yet reproducible, and how the signed provenance asset binds a published installer to a source
commit.

## Toolchain

| Component | Version / binding |
|-----------|-------------------|
| Windows | Windows 10/11 x64 (WPF launcher, WFP, Inno Setup) |
| .NET SDK | **10.0.405** — pinned in `global.json` (`rollForward: latestFeature`) |
| .NET runtime | 10.0.16 Desktop Runtime (installer bootstraps the same version) |
| Inno Setup | 6.7.4 — auto-downloaded by `build\package.ps1` only after SHA-256 + Authenticode (Pyrsys B.V.) verification |
| NuGet | top-level versions pinned in `.csproj`; lock files committed (`packages.lock.json` and RID-specific `packages.lock.json.win-x64`) |
| Windows SDK `signtool.exe` | required only for Authenticode signing (10.0.26100.x used during development) |
| Git | required for the source-commit provenance field |

Bundled native prerequisites (`vendor\wireguard\*.msi`, `vendor\webview2\*.exe`, `wgcf.exe`) are
checked against `vendor\SHA256SUMS.txt` / `third_party\SHA256SUMS.txt` and signatures where
applicable.

## Determinism controls in the build

- `Directory.Build.props` sets `Deterministic=true`, `RestorePackagesWithLockFile=true`,
  `EnableSourceLink=true` and (when `CI=true`) `ContinuousIntegrationBuild=true`.
- `src\Directory.Build.props` imports the root props and fixes the local default version to
  `2.4.0` (packaging overrides `Version`).
- `build\package.ps1` publishes with:
  - `-p:Deterministic=true`
  - `-p:ContinuousIntegrationBuild=true`
  - `-p:RestoreLockedMode=true`
  - `-p:NuGetLockFilePath=packages.lock.json.win-x64` (so RID publish restores use the
    committed `win-x64` lock file and never mutate the non-RID lock files)
  - `DebugType=None`, `DebugSymbols=false`
- CI restores with `dotnet restore src\RobloxVPN.sln --locked-mode` and builds with
  `--no-restore`, `CI=true`.
- `AppInfo` strips the `+sourceRevision` suffix from the informational version so update logic is
  not affected by the commit hash.

### Updating dependencies (intentional, reviewed change)

```powershell
# Non-RID (build/test) lock files
dotnet restore src\RobloxVPN.sln --force-evaluate
# RID publish lock files (for each published project; Core is updated transitively)
dotnet restore src\RobloxVpn.Launcher\RobloxVpn.Launcher.csproj -r win-x64 -p:NuGetLockFilePath=packages.lock.json.win-x64 --force-evaluate
dotnet restore src\RobloxVpn.Cli\RobloxVpn.Cli.csproj -r win-x64 -p:NuGetLockFilePath=packages.lock.json.win-x64 --force-evaluate
dotnet restore src\RobloxVpn.Guard\RobloxVpn.Guard.csproj -r win-x64 -p:NuGetLockFilePath=packages.lock.json.win-x64 --force-evaluate
dotnet restore src\RobloxIsoBrowser\RobloxIsoBrowser.csproj -r win-x64 -p:NuGetLockFilePath=packages.lock.json.win-x64 --force-evaluate
```

Commit the lock-file changes together with the reviewed code change.

## Build from a commit

```powershell
git clone https://github.com/hep9/RobloxVPN.git
cd RobloxVPN
git checkout <sourceCommit>
dotnet restore src\RobloxVPN.sln --locked-mode
$env:CI = 'true'
dotnet build src\RobloxVPN.sln -c Release --no-restore
# Package (dev example):
powershell -NoProfile -ExecutionPolicy Bypass -File .\build\package.ps1 -Version 2.6.0-dev -Channel dev
```

For a stable release `publish-github.ps1` requires a **trusted** Authenticode certificate
(`-CodeSigningPfx` + password, or `-CodeSigningCertThumbprint`) by default and refuses to publish
an installer whose `Get-AuthenticodeSignature` status is not `Valid`. The maintainer can pass
`-AllowUnsignedStable` to explicitly publish an accepted unsigned stable release; its provenance
then records `authenticodeSigned=false`. Pass the same certificate to `package.ps1` when building
manually.

## Signed release provenance

`build\package.ps1` writes `RobloxVPN-Setup-<version>.exe.provenance.json` next to the installer:

```json
{
  "schema": 1,
  "product": "RobloxVPN",
  "version": "...",
  "channel": "release|dev",
  "installer": "RobloxVPN-Setup-<version>.exe",
  "installerSha256": "<sha256 of the signed installer>",
  "installerSize": 0,
  "sourceCommit": "<full git commit built from>",
  "sourceDirty": false,
  "buildStartedUtc": "...",
  "buildFinishedUtc": "...",
  "dotnetSdk": "10.0.405",
  "authenticodeSigned": true,
  "authenticodeSigner": "...",
  "authenticodeThumbprint": "..."
}
```

`build\publish-github.ps1` then:

1. Verifies the provenance installer hash/version matches the build.
2. **Refuses to publish a dirty working tree** (`sourceDirty=true`) unless `-AllowDirtyBuild` is
   passed (intended only for non-stable test publishes).
3. Refuses if `sourceCommit` is not the current `HEAD` — the feed commit is created after the build.
4. Signs the provenance file with the pinned Ed25519 key (PEM or Windows CNG blob) via
   `RobloxVpn.Cli sign-file`, producing `...provenance.json.sig.json` (Ed25519 over
   `RobloxVPN-ReleaseProvenance-v1\n<keyId>\n<sha256>\n`).
5. Uploads the installer, `.sha256`, `.provenance.json` and `.provenance.json.sig.json` as
   release assets.

Verify a downloaded pair:

```powershell
RobloxVpn.Cli.exe verify-file .\RobloxVPN-Setup-<version>.exe.provenance.json --sig .\RobloxVPN-Setup-<version>.exe.provenance.json.sig.json
# or verify feeds and (when published) provenance of all releases:
.\build\verify-release.ps1 -AllReleases
```

`build\verify-release.ps1` checks that the signed provenance (when present) verifies with the
pinned key, that `installerSha256` equals the downloaded installer hash, that the version
matches, and that a stable-channel provenance has `sourceDirty=false`.

> Provenance is metadata at test time; it proves *what the publisher recorded* for a given
> installer hash, signed by the pinned update key. It is not a substitute for a reproducible
> rebuild by an independent party.

## What is NOT reproducible yet

- **Installer bytes**: the Inno Setup compiler embeds timestamps/compression/version resources and
  packs the delivered runtime + native prerequisites. Two builds are not expected to have the same
  SHA-256. No two-build comparison has been performed (status: **NOT TESTED**).
- **Authenticode signatures**: signing (and the RFC3161 timestamp) changes the file bytes by
  design; reproducibility comparisons should be made on the unsigned build or on extracted
  payloads.
- **NuGet/SDK**: lock files pin packages and `global.json` pins the SDK feature band, but the SDK
  is not downloaded/vendored by the repository, and a future `latestFeature` roll-forward could
  pick a different patch. For maximum consistency install the exact SDK 10.0.405.
- **Build environment**: OS patch level, Inno Setup binary (verified at download time), and
  machine timezone/locale can affect the installer. These are recorded only partially in
  provenance (`dotnetSdk`, commit, times).
- **Existing releases**: v2.5.10 and v2.5.11-dev have no provenance asset and their stable assets
  do not have a verified source-commit binding. Their only current proof is the signed manifest
  hash. New provenance applies from the next released build onward.
