# Update feed

These manifests are read by the installed Roblox VPN app to check for updates:

- `update-stable.json` — stable channel (versions without a suffix).
- `update-dev.json` — development channel (versions ending in `-dev`, pre-releases).

The built-in feed base URL is:

```
https://raw.githubusercontent.com/hep9/RobloxVPN/main/feed/
```

Each manifest contains the version, installer asset URL (hosted in this repository's
Releases), size, SHA-256 and release notes. Do not edit these files by hand — they are
written by `build\publish-github.ps1`, which also mirrors them to the legacy
`hep9/RobloxVPN-Releases` repository so older installations keep receiving updates.
