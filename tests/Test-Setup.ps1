#Requires -RunAsAdministrator
<#
.SYNOPSIS
    Acceptance checks for the distributable/setup features added in v2.1.

.DESCRIPTION
    Exercises the installed SetupService helpers through the CLI without changing the VPN
    config: setup-info (snapshot), setup-apply (idempotent provisioning), vpn-normalize
    (config normalization preview), download-roblox (official installer download) and
    verify-assoc (short protected session + association probe). It refuses to run while a
    protected session exists and always leaves the guard idle in finally.

    Does NOT test: account creation on a clean PC, .NET/VC++/WireGuard/WebView2 installer
    prerequisites, Roblox installation itself, or the interactive default-browser step
    (see tests\Test-AssociationFlow.ps1 for the non-interactive parts of that flow).
#>
[CmdletBinding()]
param(
    [string]$CliExe = 'C:\Program Files\RobloxVPN\Cli\RobloxVpn.Cli.exe',
    [string]$SettingsPath = 'C:\ProgramData\RobloxVPN\config\settings.json',
    [string]$ConfigPath = 'C:\ProgramData\RobloxVPN\config\RobloxVPN.conf',
    [string]$ReportPath = 'C:\ProgramData\RobloxVPN\reports\setup-distribution-test.log'
)

$ErrorActionPreference = 'Continue'
New-Item -ItemType Directory -Force -Path (Split-Path -Parent $ReportPath) | Out-Null
Set-Content -Path $ReportPath -Value '' -Encoding UTF8

$script:CheckCount = 0
$script:FailureCount = 0

function Log([string]$text) {
    $line = "[{0}] {1}" -f (Get-Date -Format 'HH:mm:ss'), $text
    Write-Host $line
    Add-Content -Path $ReportPath -Value $line -Encoding UTF8
}

function Check([bool]$condition, [string]$name) {
    $script:CheckCount++
    if ($condition) { Log ("PASS: {0}" -f $name) }
    else { $script:FailureCount++; Log ("FAIL: {0}" -f $name) }
}

function Invoke-Cli([string[]]$Arguments) {
    $out = & $CliExe @Arguments 2>$null
    $code = $LASTEXITCODE
    return @{ Code = $code; Text = (($out | Out-String).Trim()) }
}

function Invoke-CliJson([string[]]$Arguments) {
    $r = Invoke-Cli $Arguments
    try { $j = $r.Text | ConvertFrom-Json } catch { $j = $null }
    return @{ Code = $r.Code; Json = $j; Text = $r.Text }
}

function Get-GuardStatus {
    $r = Invoke-CliJson @('guard-status')
    if ($r.Json -and $r.Json.status) { return $r.Json.status }
    return $null
}

function Assert-IdleState([string]$label) {
    $g = Get-GuardStatus
    Check ($g -and $g.phase -eq 'Idle') ("{0}: guard phase Idle" -f $label)
    Check ($g -and -not $g.isolationApplied) ("{0}: isolation not applied" -f $label)
    Check ($g -and $g.filterCount -eq 0) ("{0}: zero WFP filters" -f $label)
    $tunnel = Get-Service -Name 'WireGuardTunnel$RobloxVPN' -ErrorAction SilentlyContinue
    Check ($tunnel -and $tunnel.Status -eq 'Stopped') ("{0}: tunnel service stopped" -f $label)
    $guardSvc = Get-Service -Name 'RobloxVpnGuard' -ErrorAction SilentlyContinue
    Check ($guardSvc -and $guardSvc.Status -eq 'Running') ("{0}: guard service running" -f $label)
    $envUser = Get-LocalUser -Name 'RobloxEnv' -ErrorAction SilentlyContinue
    Check ($envUser -and -not $envUser.Enabled) ("{0}: RobloxEnv disabled" -f $label)
    $procs = @(Get-Process -ErrorAction SilentlyContinue | Where-Object {
        $_.ProcessName -match '^(RobloxPlayerBeta|RobloxIsoBrowser|RobloxPlayerInstaller|RobloxPlayerLauncher)$' })
    Check ($procs.Count -eq 0) ("{0}: no environment app processes" -f $label)
}

if (-not (Test-Path -LiteralPath $CliExe)) { Log "CLI not found: $CliExe"; exit 1 }
if (-not (Test-Path -LiteralPath $SettingsPath)) { Log "settings not found: $SettingsPath"; exit 1 }

$g = Get-GuardStatus
if ($g -and $g.phase -ne 'Idle') {
    Log "A protected session is active (phase $($g.phase)). Stop Roblox/browser and rerun."
    exit 2
}

try {
    Log '=== Setup snapshot (setup-info) ==='
    $info = Invoke-CliJson @('setup-info')
    Check ($info.Code -eq 0 -and $info.Json) 'setup-info returns JSON'
    Check ($info.Json.settingsPresent -eq $true) 'settings present'
    Check ($info.Json.accountExists -eq $true) 'RobloxEnv account exists'
    Check ($info.Json.secretReadable -eq $true) 'DPAPI environment secret readable by this admin'
    Check ($info.Json.guardInstalled -eq $true -and $info.Json.guardRunning -eq $true) 'guard service installed and running'
    Check ($info.Json.wireGuardInstalled -eq $true) 'WireGuard installed'
    Check ($info.Json.vpnConfigPresent -eq $true -and $info.Json.vpnConfigValid -eq $true) 'VPN config present and valid'
    Check ($info.Json.tunnelServiceInstalled -eq $true) 'tunnel service installed'
    Check ($info.Json.robloxInstalled -eq $true) 'official Roblox installed for RobloxEnv'
    Check ($info.Json.browserInstalled -eq $true) 'internal browser installed'
    Check ($info.Json.readyToPlay -eq $true) 'snapshot readyToPlay'

    Log '=== Idempotent provisioning (setup-apply) ==='
    $apply = Invoke-CliJson @('setup-apply')
    Check ($apply.Code -eq 0 -and $apply.Json.ok -eq $true) ('setup-apply ok: ' + $apply.Json.message)

    Log '=== WireGuard config normalization preview (vpn-normalize) ==='
    $norm = Invoke-CliJson @('vpn-normalize', $ConfigPath)
    $allowed = if ($norm.Json) { [string]$norm.Json.normalized } else { '' }
    Check ($norm.Code -eq 0 -and $norm.Json.ok -eq $true) 'vpn-normalize ok'
    Check ($allowed -match 'AllowedIPs\s*=\s*0\.0\.0\.0/1,\s*128\.0\.0\.0/1,\s*::/1,\s*8000::/1') 'normalized AllowedIPs is split'
    Check ($allowed -notmatch 'AllowedIPs\s*=\s*[^\r\n]*0\.0\.0\.0/0') 'normalized AllowedIPs has no literal /0'
    Check ($norm.Json.endpoints.Count -ge 1) ('endpoint candidates: ' + ($norm.Json.endpoints -join ', '))
    Check ([string]$norm.Json.primaryEndpoint -match ':\d+$') 'primary endpoint reported'

    Log '=== Roblox installer download (download-roblox) ==='
    $dl = Invoke-Cli @('download-roblox')
    $installerPath = (($dl.Text -split "`r?`n") | Where-Object { $_ -match 'RobloxPlayerInstaller\.exe' } | Select-Object -Last 1)
    Check ($dl.Code -eq 0 -and $installerPath -and (Test-Path -LiteralPath $installerPath)) 'RobloxPlayerInstaller.exe downloaded to cache'
    if ($installerPath -and (Test-Path -LiteralPath $installerPath)) {
        $bytes = [System.IO.File]::ReadAllBytes($installerPath)
        Check ($bytes.Length -gt 500000 -and $bytes[0] -eq 0x4D -and $bytes[1] -eq 0x5A) 'downloaded file is a PE and large enough'
    }

    Log '=== Short protected session + association probe (verify-assoc) ==='
    $assoc = Invoke-CliJson @('verify-assoc')
    Check ($assoc.Code -eq 0 -and $assoc.Json.ok -eq $true) ('verify-assoc ok: ' + $assoc.Json.message)

    Log '=== Host connectivity ==='
    $https = (& curl.exe -4 -s -o NUL -w '%{http_code}' --max-time 12 https://www.cloudflare.com/cdn-cgi/trace 2>$null)
    Check ($https -eq '200') ('host HTTPS direct after tests (HTTP ' + $https + ')')
    $profiles = Get-NetFirewallProfile
    Check (@($profiles | Where-Object { $_.DefaultOutboundAction -ne 'Allow' }).Count -eq 0) 'Windows Firewall profiles remain Allow'
    $rules = Get-NetFirewallRule -Group 'RobloxVPN' -ErrorAction SilentlyContinue
    Check (@($rules).Count -eq 0) 'no legacy RobloxVPN firewall rules'
}
finally {
    Log '=== Final idle state ==='
    try { & $CliExe disarm 2>$null | Out-Null } catch { }
    Start-Sleep -Seconds 2
    Assert-IdleState 'final'
}

Log ("RESULT: {0} - {1} checks, {2} failures" -f $(if ($script:FailureCount -eq 0) { 'PASS' } else { 'FAIL' }), $script:CheckCount, $script:FailureCount)
if ($script:FailureCount -eq 0) { exit 0 } else { exit 1 }
