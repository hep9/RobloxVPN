# 🔏 UPDATE_SIGNING — Ed25519 manifests, key pinning and rotation

Update manifests are authenticated with **Ed25519** signatures in addition to the installer
SHA-256. SHA-256 only proves that a downloaded file matches the manifest; the signature proves
the manifest came from the holder of the pinned signing key. Both checks are required by the
updater.

## Pinned key (current)

| Field | Value |
|---|---|
| `keyId` | `rvpn-26b7af5c` |
| Public key (raw Ed25519, hex) | `efca4d988271c6e11e890b5eaf93ec287a88f51ddb029310adcf6e3c9b6360a7` |
| Key validity | 2026-12-29 → 2028-12-29 (UTC) |
| Manifest max lifetime | 400 days (published manifests use 180 days) |
| Pin location | `src/RobloxVpn.Core/UpdateSignature.cs` → `UpdateManifestSigner.PinnedKeys` |

The **private key is never in this repository, in release assets, or in CI artifacts**. On the
maintainer machine it is kept outside the repo (PKCS#8 PEM, unencrypted file protected by the
user profile ACL) at `%LOCALAPPDATA%\RobloxVPN-Signing\update-signing-key-2026.pem`.
Back it up securely; if it is lost, no further updates can be signed until a rotation release
is shipped.

## Signed manifest fields

```json
{
  "schema": 1,
  "product": "RobloxVPN",
  "channel": "stable",
  "version": "2.5.9",
  "url": "https://github.com/hep9/RobloxVPN/releases/download/v2.5.9/RobloxVPN-Setup-2.5.9.exe",
  "sha256": "…64 hex…",
  "size": 8734039,
  "notes": "…",
  "publishedUtc": "2026-12-29T12:01:18Z",
  "minVersion": "2.1.0",
  "keyId": "rvpn-26b7af5c",
  "signedAtUtc": "2026-12-29T13:52:31Z",
  "expiresUtc": "2027-06-27T13:52:31Z",
  "signature": "…base64 Ed25519 signature (64 bytes)…"
}
```

The signature covers a canonical, length-prefixed UTF-8 payload of:
`schema, product, channel, version, url, sha256, size, publishedUtc, minVersion, notes, keyId,
signedAtUtc, expiresUtc` (see `UpdateManifestSigner.BuildPayload`). The `signature` field
itself is excluded.

## Verification rules (client)

A manifest is rejected when:

- it is missing `keyId`, `signedAtUtc`, `expiresUtc` or `signature` (unsigned);
- `keyId` is unknown, revoked, or outside the key's validity window;
- the Ed25519 signature does not verify over the canonical payload;
- the validity window is longer than 400 days or `expiresUtc <= signedAtUtc`;
- `signedAtUtc` is more than 5 minutes in the future;
- the manifest has expired;
- the manifest version is lower than the installed app version (downgrade rejected) or the
  installed app is below `minVersion`.

The updater still verifies the installer's **size and SHA-256** before running it, and the
update helper re-verifies the SHA-256 immediately before running the silent installer.
Legacy installs that predate signature support ignore the extra JSON fields; the signed
manifest is backward compatible with them.

## Signing a manifest

```powershell
# Built CLI (requires the .NET 10 SDK/runtime)
$cli = 'src\RobloxVpn.Cli\bin\Release\net10.0-windows\RobloxVpn.Cli.dll'
$key = Join-Path $env:LOCALAPPDATA 'RobloxVPN-Signing\update-signing-key-2026.pem'

dotnet $cli sign-manifest feed\update-stable.json --key $key --key-id rvpn-26b7af5c --days 180
dotnet $cli verify-manifest feed\update-stable.json
```

`sign-manifest` rewrites the manifest JSON with `keyId`, `signedAtUtc`, `expiresUtc` and
`signature`, and verifies the result before exiting.

`build\publish-github.ps1` signs the freshly built manifest automatically:

```powershell
$env:ROBLOX_VPN_SIGNING_KEY = Join-Path $env:LOCALAPPDATA 'RobloxVPN-Signing\update-signing-key-2026.pem'
# or pass -SigningKeyFile <pem outside repo> -SigningKeyId rvpn-26b7af5c
powershell -NoProfile -ExecutionPolicy Bypass -File .\build\publish-github.ps1 -Version <x.y.z> -Channel release
```

The publishing script refuses to run without a signing key and refuses a key located inside
the repository. `build\package.ps1` alone produces an **unsigned** local manifest; only the
publish path signs it.

## Key rotation

The client trusts every key listed in `PinnedKeys` (by `keyId`) unless it is revoked or outside
its validity window. Rotation is deliberately a multi-step, overlap procedure:

1. 🔑 **Generate a new Ed25519 key pair offline** (e.g. `openssl genpkey -algorithm ED25519`)
   outside the repository and store it securely. Derive its 32-byte raw public key and a new
   `keyId` (e.g. `rvpn-<first 8 hex of SHA-256(raw public key)>`).
2. 📦 **Add the new public key** to `UpdateManifestSigner.PinnedKeys` with `NotBeforeUtc`/
   `NotAfterUtc` (do **not** remove the old key yet). Ship this client build to users and
   wait until the supported user base runs a build that trusts both keys.
3. 🖊️ **Switch signing** to the new key (`-SigningKeyId <new id>` / `--key-id <new id>`) while
   the old key still verifies. Publish a release signed with the new key. Old clients that
   only know the old key will reject it — that is why step 2 must be widely deployed first.
4. 🚫 **Revoke the old key** in a later client build (`Revoked = true`) and stop using it.
   A manifest signed with the revoked key is then rejected.
5. 🧹 **Remove the old private key** from the signing machine only after no supported client
   trusts it and it can no longer be used.

The tests in `tests/security` exercise overlap acceptance and revoked-key rejection
(`ed25519: rotation accepts old and new key while both trusted`, `revoked key rejected`).

## If the private key is compromised

1. Immediately remove/stop using the compromised key; generate a new key pair.
2. Ship a rotation release trusting the new key and revoking the old key. Until users install
   it, clients that trust only the old key remain at risk; publish a security advisory.
3. Invalidate the current feed or replace it with a manifest signed by the new key once the
   client build is out.

## What the signature does NOT cover

- GitHub repository/account compromise before signing: whoever holds the private key can sign
  a manifest for any installer. The private key is therefore the root of trust; protect it.
- The installer is not code-signed (no Authenticode publisher identity yet); the signature
  authenticates the manifest, and the installer is bound to it through the SHA-256 + size.
- Third-party sources such as the `.NET` / VC++ runtimes and Roblox installer are verified
  separately (pinned hashes / Authenticode signer checks).
