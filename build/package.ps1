#Requires -Version 5.1
<#
.SYNOPSIS
    Builds the distributable Roblox VPN installer (single RobloxVPN-Setup-<version>.exe).

.DESCRIPTION
    Publishes Launcher/Cli/Guard/Browser as framework-dependent x64 apps (the installer
    downloads .NET 10 Desktop Runtime automatically when missing), stages scripts/audio/
    notices, and compiles packaging\RobloxVPN.iss with Inno Setup 6.7.4 (auto-installed if
    ISCC.exe is not found). WireGuard MSI and the WebView2 bootstrapper come from vendor\.

    Run from anywhere; it resolves paths relative to this script.
#>
[CmdletBinding()]
param(
    [string]$Version = '2.4.0',
    [ValidateSet('release', 'dev')]
    [string]$Channel = 'release',
    [string]$Notes = '',
    [string]$FeedBaseUrl = '',
    [switch]$SkipPublish,
    [switch]$SkipInstaller,
    [string]$InnoCompiler
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$stage = Join-Path $root 'stage'
$app = Join-Path $stage 'app'
$dist = Join-Path $root 'dist'

# A dev build is identified by its pre-release version suffix (for example 2.4.0-dev).
# Stable builds must not carry a suffix. The suffix also selects update-<channel>.json and lets
# the installed app reject updates meant for the other channel.
$displayVersion = $Version.Trim()
if ($Channel -eq 'dev') {
    if ($displayVersion -notmatch '-') { $displayVersion = "$displayVersion-dev" }
}
elseif ($displayVersion -match '-') {
    throw "A release build cannot have a pre-release suffix: $displayVersion"
}
$numericCore = ($displayVersion -split '-')[0]
if ($numericCore -notmatch '^\d+(\.\d+){1,3}$') {
    throw "Invalid numeric version: $displayVersion"
}
$numericParts = $numericCore.Split('.')
while ($numericParts.Count -lt 4) { $numericParts += '0' }
$versionInfoVersion = ($numericParts[0..3] -join '.')
$channelName = if ($Channel -eq 'dev') { 'dev' } else { 'stable' }
$outputDir = Join-Path $dist $(if ($Channel -eq 'dev') { 'dev' } else { 'release' })

function Find-Iscc {
    param([string]$Preferred)
    $candidates = @()
    if ($Preferred) { $candidates += $Preferred }
    $candidates += @(
        'C:\Program Files (x86)\Inno Setup 6\ISCC.exe',
        'C:\Program Files\Inno Setup 6\ISCC.exe'
    )
    $cmd = Get-Command iscc.exe -ErrorAction SilentlyContinue
    if ($cmd) { $candidates += $cmd.Source }
    foreach ($c in $candidates) {
        if ($c -and (Test-Path -LiteralPath $c)) { return $c }
    }
    return $null
}

function Install-InnoIfNeeded {
    param([string]$Preferred)
    $iscc = Find-Iscc -Preferred $Preferred
    if ($iscc) { return $iscc }

    Write-Output 'Inno Setup 6.7.4 not found; downloading and installing it silently...'
    $cache = Join-Path $env:TEMP 'robx-pack-cache'
    New-Item -ItemType Directory -Force -Path $cache | Out-Null
    $setup = Join-Path $cache 'innosetup-6.7.4.exe'
    $url = 'https://github.com/jrsoftware/issrc/releases/download/is-6_7_4/innosetup-6.7.4.exe'
    $sha256 = 'A549929319F9120716677C685535CA4671E4B937B5FDC87E2585F32D8EB30E8C'
    $verify = {
        param([string]$file)
        if (-not (Test-Path -LiteralPath $file)) { return $false }
        if ((Get-FileHash -LiteralPath $file -Algorithm SHA256).Hash -ne $sha256) { return $false }
        $sig = Get-AuthenticodeSignature -LiteralPath $file
        return ($sig.Status -eq 'Valid' -and $sig.SignerCertificate -and
                $sig.SignerCertificate.Subject -match 'Pyrsys B\.V\.')
    }
    if (-not (& $verify $setup)) {
        if (Test-Path -LiteralPath $setup) { Remove-Item -LiteralPath $setup -Force }
        & curl.exe -sSL --max-time 600 $url -o $setup
        if ($LASTEXITCODE -ne 0 -or -not (Test-Path -LiteralPath $setup)) { throw 'Failed to download Inno Setup 6.7.4.' }
    }
    if (-not (& $verify $setup)) {
        Remove-Item -LiteralPath $setup -Force -ErrorAction SilentlyContinue
        throw 'Inno Setup 6.7.4 failed integrity verification (SHA-256 or Authenticode signature mismatch).'
    }
    Write-Output 'Inno Setup 6.7.4 verified (SHA-256 + Authenticode signature).'
    $p = Start-Process -FilePath $setup -ArgumentList '/VERYSILENT', '/SUPPRESSMSGBOXES', '/NORESTART', '/SP-' -Wait -PassThru
    if ($p.ExitCode -ne 0) { throw "Inno Setup install failed with exit code $($p.ExitCode)." }
    $iscc = Find-Iscc -Preferred $Preferred
    if (-not $iscc) { throw 'Inno Setup was installed but ISCC.exe could not be located.' }
    return $iscc
}

$projects = @(
    @{ Name = 'Launcher'; Path = 'src\RobloxVpn.Launcher\RobloxVpn.Launcher.csproj' },
    @{ Name = 'Cli'; Path = 'src\RobloxVpn.Cli\RobloxVpn.Cli.csproj' },
    @{ Name = 'Guard'; Path = 'src\RobloxVpn.Guard\RobloxVpn.Guard.csproj' },
    @{ Name = 'Browser'; Path = 'src\RobloxIsoBrowser\RobloxIsoBrowser.csproj' }
)

if (-not $SkipPublish) {
    Write-Output 'Publishing applications (framework-dependent x64)...'
    if (Test-Path -LiteralPath $app) { Remove-Item -LiteralPath $app -Recurse -Force }
    New-Item -ItemType Directory -Force -Path $app | Out-Null

    foreach ($project in $projects) {
        $out = Join-Path $app $project.Name
        Write-Output "  publish $($project.Name) -> $out"
        & dotnet publish (Join-Path $root $project.Path) -c Release -r win-x64 --self-contained false `
            -o $out -p:DebugType=None -p:DebugSymbols=false -p:Version=$displayVersion --nologo
        if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed for $($project.Name)." }
    }

    Write-Output 'Staging scripts, audio module, notices and user guide...'
    $scriptsOut = Join-Path $app 'scripts'
    New-Item -ItemType Directory -Force -Path $scriptsOut | Out-Null
    Copy-Item (Join-Path $root 'scripts\*.ps1') $scriptsOut -Force
    $audioOut = Join-Path $app 'Audio'
    New-Item -ItemType Directory -Force -Path $audioOut | Out-Null
    Copy-Item (Join-Path $root 'third_party\AudioDeviceCmdlets\AudioDeviceCmdlets.*') $audioOut -Force
    Copy-Item (Join-Path $root 'third_party\AudioDeviceCmdlets\LICENSE') $audioOut -Force
    Copy-Item (Join-Path $root 'LICENSE') $app -Force
    Copy-Item (Join-Path $root 'THIRD_PARTY_NOTICES.md') $app -Force
    $guide = Join-Path $root 'docs\USER_GUIDE.md'
    if (Test-Path -LiteralPath $guide) {
        Copy-Item $guide (Join-Path $app 'USER_GUIDE.md') -Force
    } else {
        Write-Warning 'docs\USER_GUIDE.md not found; the installer will not include a user guide.'
    }
    New-Item -ItemType Directory -Force -Path (Join-Path $app 'cache') | Out-Null

    # Sanity checks: the installer must not ship a broken component folder.
    foreach ($required in @(
        'Launcher\RobloxVpn.Launcher.exe', 'Launcher\RobloxVpn.Launcher.dll', 'Launcher\RobloxVpn.Core.dll',
        'Launcher\RobloxVpn.Launcher.runtimeconfig.json',
        'Cli\RobloxVpn.Cli.exe', 'Guard\RobloxVpn.Guard.exe', 'Browser\RobloxIsoBrowser.exe',
        'scripts\Install-GuardService.ps1', 'scripts\Install-TunnelService.ps1',
        'scripts\Uninstall-RobloxVpn.ps1', 'scripts\Register-EnvironmentBrowser.ps1',
        'scripts\Update-RobloxVpn.ps1'
    )) {
        if (-not (Test-Path -LiteralPath (Join-Path $app $required))) {
            throw "Published output is missing: $required"
        }
    }

    foreach ($prereq in @(
        'vendor\wireguard\wireguard-amd64-1.1.1.msi',
        'vendor\webview2\MicrosoftEdgeWebview2Setup.exe'
    )) {
        if (-not (Test-Path -LiteralPath (Join-Path $root $prereq))) {
            throw "Missing bundled prerequisite: $prereq"
        }
    }
}

if ($SkipInstaller) {
    Write-Output 'Skipping installer compilation (-SkipInstaller).'
    exit 0
}

$iscc = Install-InnoIfNeeded -Preferred $InnoCompiler
New-Item -ItemType Directory -Force -Path $dist | Out-Null
New-Item -ItemType Directory -Force -Path $outputDir | Out-Null
$iss = Join-Path $root 'packaging\RobloxVPN.iss'
# Inno Setup needs a BOM to decode the Arabic custom messages as UTF-8 reliably.
try {
    $issBytes = [System.IO.File]::ReadAllBytes($iss)
    if (-not ($issBytes.Length -ge 3 -and $issBytes[0] -eq 0xEF -and $issBytes[1] -eq 0xBB -and $issBytes[2] -eq 0xBF)) {
        $issText = [System.IO.File]::ReadAllText($iss, [System.Text.Encoding]::UTF8)
        [System.IO.File]::WriteAllText($iss, $issText, (New-Object System.Text.UTF8Encoding($true)))
    }
}
catch {
    Write-Warning "Could not verify the .iss UTF-8 BOM: $($_.Exception.Message)"
}
Write-Output "Compiling installer with $iscc (version $displayVersion, channel $channelName) ..."
& $iscc "/DMyAppVersion=$displayVersion" "/DMyAppVersionInfo=$versionInfoVersion" "/DMyOutputDir=$outputDir" $iss
if ($LASTEXITCODE -ne 0) { throw "Inno Setup compilation failed (ISCC exit code $LASTEXITCODE)." }

$output = Join-Path $outputDir "RobloxVPN-Setup-$displayVersion.exe"
if (-not (Test-Path -LiteralPath $output)) { throw "Installer was not produced: $output" }
$size = [math]::Round((Get-Item -LiteralPath $output).Length / 1MB, 1)
$hash = (Get-FileHash -LiteralPath $output -Algorithm SHA256).Hash
Set-Content -LiteralPath ($output + '.sha256') -Value ("{0}  {1}" -f $hash, (Split-Path -Leaf $output)) -Encoding ASCII

# The update manifest sits next to the installer. Its url is relative, so the pair can be
# copied to any folder, network share, USB drive or HTTPS host without edits.
$manifestName = if ($Channel -eq 'dev') { 'update-dev.json' } else { 'update-stable.json' }
$manifestNotes = if ([string]::IsNullOrWhiteSpace($Notes)) { "Roblox VPN $displayVersion" } else { $Notes }
$installerUrl = (Split-Path -Leaf $output)
if (-not [string]::IsNullOrWhiteSpace($FeedBaseUrl)) {
    $installerUrl = $FeedBaseUrl.TrimEnd('/') + '/' + $installerUrl
}
$manifest = [ordered]@{
    schema         = 1
    product        = 'RobloxVPN'
    channel        = $channelName
    version        = $displayVersion
    url            = $installerUrl
    sha256         = $hash.ToLowerInvariant()
    size           = (Get-Item -LiteralPath $output).Length
    publishedUtc   = (Get-Date).ToUniversalTime().ToString('yyyy-MM-ddTHH:mm:ssZ')
    minVersion     = '2.1.0'
    notes          = $manifestNotes
} | ConvertTo-Json
$manifestPath = Join-Path $outputDir $manifestName
Set-Content -LiteralPath $manifestPath -Value $manifest -Encoding UTF8

Write-Output ''
Write-Output "Channel: $channelName"
Write-Output "Installer: $output"
Write-Output "Size: $size MB"
Write-Output "SHA256: $hash"
Write-Output "Checksum file: $output.sha256"
Write-Output "Update manifest: $manifestPath"
exit 0
