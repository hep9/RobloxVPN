# Third-Party Notices

This project is a Windows application that uses/installs the following components. Some are included in `vendor/`; others are present in the build output or on the machine only as installed by the user's machine.

## Our source code

MIT License — see [LICENSE](LICENSE).

## WireGuard for Windows

- Upstream: https://www.wireguard.com/ and https://git.zx2c4.com/wireguard-windows/
- License: MIT (per upstream "License" section; Copyright (C) 2018-2026 WireGuard LLC).
- Included binary: `vendor/wireguard/wireguard-amd64-1.1.1.msi` (official signed MSI).
- License text:

```
Copyright (C) 2018-2026 WireGuard LLC. All Rights Reserved.

Permission is hereby granted, free of charge, to any person obtaining a copy of
this software and associated documentation files (the "Software"), to deal in
the Software without restriction, including without limitation the rights to
use, copy, modify, merge, publish, distribute, sublicense, and/or sell copies of
the Software, and to permit persons to whom the Software is furnished to do so,
subject to the following conditions:

The above copyright notice and this permission notice shall be included in all
copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY, FITNESS
FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE AUTHORS OR
COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER LIABILITY, WHETHER
IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM, OUT OF OR IN
CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE SOFTWARE.
```

## wgcf

- Upstream: https://github.com/ViRb3/wgcf
- License: MIT (Copyright (c) 2020 ViRb3) — verified via GitHub license API on 2026-12-27.
- Included binary: `vendor/wgcf/wgcf.exe` (Windows amd64 v2.3.1).
- License text:

```
MIT License

Copyright (c) 2020 ViRb3

Permission is hereby granted, free of charge, to any person obtaining a copy
of this software and associated documentation files (the "Software"), to deal
in the Software without restriction, including without limitation the rights
to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
copies of the Software, and to permit persons to whom the Software is
furnished to do so, subject to the following conditions:

The above copyright notice and this permission notice shall be included in all
copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE
SOFTWARE.
```

## .NET 10 / Windows Desktop Runtime

- Upstream: https://github.com/dotnet/runtime and https://dotnet.microsoft.com/
- License: MIT. See https://github.com/dotnet/runtime/blob/main/LICENSE.TXT.
- The installed launcher/CLI/browser are framework-dependent; binaries in `C:\Program Files\RobloxVPN` use the .NET Desktop Runtime present on the machine.

## Microsoft Edge WebView2 SDK / Runtime

- SDK package: `Microsoft.Web.WebView2` 1.0.4443.33 (NuGet). License: Microsoft Software License Terms; see https://www.nuget.org/packages/Microsoft.Web.WebView2/1.0.4443.33.
- The WebView2 Runtime is a Microsoft component used at run time. The installer bundles the official
  Evergreen bootstrapper (`vendor/webview2/MicrosoftEdgeWebview2Setup.exe`, obtained from
  https://go.microsoft.com/fwlink/p/?LinkId=2124703) and runs it silently only when the runtime is
  missing on the target PC. The runtime itself is installed from Microsoft's servers; the
  bootstrapper is redistributed unmodified under Microsoft's terms.
- The build copies Microsoft WebView2 SDK assemblies beside `RobloxIsoBrowser.exe`.

## .NET 10 Desktop Runtime and Visual C++ Redistributable (installed by the installer)

- The Roblox VPN installer downloads the official Microsoft installers **only when the target
  machine lacks them**, verifies the SHA-256 of the .NET installer, and runs them silently:
  - .NET 10 Desktop Runtime (x64) 10.0.16 — MIT — https://builds.dotnet.microsoft.com/dotnet/WindowsDesktop/10.0.16/windowsdesktop-runtime-10.0.16-win-x64.exe — SHA-256 `CB64D47D25E65B95D9A33ACACABC8742BF432DB2CC687E0642765566FC3A3FD3`
  - Microsoft Visual C++ 2015-2022 Redistributable (x64) — Microsoft terms — https://aka.ms/vs/17/release/vc_redist.x64.exe
- Neither installer is embedded in the Roblox VPN setup executable; the Roblox VPN setup embeds only
  the WireGuard MSI and the WebView2 bootstrapper listed above.

## Inno Setup

- Used to build the distributable `RobloxVPN-Setup-<version>.exe`: https://jrsoftware.org/isinfo.php
- Inno Setup is Copyright (C) 1997-2026 Jordan Russell / Martijn Laan; its setup runtime is included
  in generated installers under the Inno Setup license (see the Inno Setup license page). It is a
  build tool and is not part of the Roblox VPN source code.

## AudioDeviceCmdlets (audio endpoint diagnostics / dormant selector groundwork)

- Upstream: https://github.com/frgnca/AudioDeviceCmdlets
- Author: Francois Gendron <fg@frgn.ca>
- License: MIT (Copyright (c) 2016-2022 Francois Gendron).
- Vendored files: `third_party/AudioDeviceCmdlets/AudioDeviceCmdlets.psd1`,
  `AudioDeviceCmdlets.dll`, and `LICENSE`.
- Installed at `C:\Program Files\RobloxVPN\Audio\`; used by
  `scripts/EnvironmentAudio.ps1` and the diagnostic CLI `audio-list`.
- Current status: RobloxEnv audio selection is **not wired into starting Roblox** (the user
  chose the Windows default after a per-logon endpoint override did not persist). The module
  is kept for diagnostics and possible future audio work.
- License text is in `third_party/AudioDeviceCmdlets/LICENSE` (MIT).

## Vanara (Windows Filtering Platform P/Invoke)

- Upstream: https://github.com/dahall/Vanara
- License: MIT.
- Used packages: `Vanara.PInvoke.FwpUClnt` 5.0.8 and its transitive dependencies
  (`Vanara.Core`, `Vanara.PInvoke.Cryptography`, `Vanara.PInvoke.Kernel32`,
  `Vanara.PInvoke.Rpc`, `Vanara.PInvoke.Security`, `Vanara.PInvoke.Ws2_32`).
- Used by `RobloxVpn.Core/WfpIsolation.cs` for the per-account WFP isolation.
- License text:

```
MIT License

Permission is hereby granted, free of charge, to any person obtaining a copy of
this software and associated documentation files (the "Software"), to deal in
the Software without restriction, including without limitation the rights to
use, copy, modify, merge, publish, distribute, sublicense, and/or sell copies of
the Software, and to permit persons to whom the Software is furnished to do so,
subject to the following conditions:

The above copyright notice and this permission notice shall be included in all
copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY, FITNESS
FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE AUTHORS OR
COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER LIABILITY, WHETHER
IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM, OUT OF OR IN
CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE SOFTWARE.
```

## Proton VPN

- Service: Proton VPN (https://protonvpn.com/), a proprietary service subject to
  Proton's terms. The official Proton VPN client is not distributed in this project;
  the tunnel uses a user-generated WireGuard configuration. Secret configuration files
  are stored only under `C:\ProgramData\RobloxVPN\config\` with SYSTEM/Administrators ACLs.

## Cloudflare WARP (historical)

- Service: Cloudflare WARP / 1.1.1.1 (https://www.cloudflare.com/warp/).
- Proprietary service subject to Cloudflare's terms (https://www.cloudflare.com/terms/). The official WARP client is not distributed in this project; WARP is consumed via a WireGuard configuration generated with wgcf by the user. Use is at the user's discretion and subject to Cloudflare's terms.
- WARP is no longer the active provider in this installation (its GeoExit egress geolocated near the user's real location). The old config is kept only as a secret backup and is not used.

## Roblox

- Roblox Player and installer are proprietary products of Roblox Corporation, subject to Roblox Terms of Use (https://www.roblox.com/info/terms).
- Not redistributed in this repository. Installed on this machine only via the official signed installer, at the user's direction, inside a local account.

## Researched, not distributed

- **App Sandbox** (https://github.com/jamesstringer90/AppSandbox), MIT. Used only as a research reference; files were removed from this project.
- **PS-SFTA** / SetUserFTA fork for default browser association, MIT. Inspected; rejected because Windows 11 UCPD blocks programmatic default-app writes. Files were removed from this project.
- **wfp-lock** (https://github.com/fmuecke/wfp-lock), GPL-3.0-or-later. Read only as a
  reference for Windows Filtering Platform per-account filter behaviour and the documented
  DNS Client attribution limitation. No source code from it is included or linked in this
  project (which remains MIT). The per-account filters here are independently written
  against the Microsoft WFP API and the Vanara P/Invoke library.
- **Windows Sandbox**, **Hyper-V** — Microsoft features, researched but not part of the solution.
- **Windows Firewall global default-block approach** — retired after the 2026-12-27 host
  outage; it is not used or distributed. See README for the current per-account WFP design.

## Windows

Windows, Windows Firewall, and associated components are Microsoft products; no redistribution. Use of Windows is governed by your Microsoft license.
