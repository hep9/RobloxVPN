#Requires -RunAsAdministrator
<#
.SYNOPSIS
    Installs or updates the RobloxVpnGuard Windows service and disables VPN autostart.

.DESCRIPTION
    The guard is a watchdog and isolation owner. It is configured to start at boot
    (delayed) only so it can clean up a stale armed state. It never starts the VPN or
    arms anything by itself; the tunnel service is set to Manual and is started only
    when a user explicitly starts a protected session.

    This script requires C:\Program Files\RobloxVPN\Guard\RobloxVpn.Guard.exe to already
    be deployed.
#>
[CmdletBinding()]
param(
    [string]$GuardExe = 'C:\Program Files\RobloxVPN\Guard\RobloxVpn.Guard.exe',
    [string]$ServiceName = 'RobloxVpnGuard',
    [string]$TunnelService = 'WireGuardTunnel$RobloxVPN',
    [switch]$SkipStart
)

$ErrorActionPreference = 'Stop'

if (-not (Test-Path -LiteralPath $GuardExe)) {
    [Console]::Error.WriteLine("Guard executable not found: $GuardExe")
    exit 1
}

function Invoke-Sc {
    param([AllowEmptyString()][AllowEmptyCollection()][string[]]$Arguments)
    $output = & sc.exe @Arguments 2>&1
    return @{ Code = $LASTEXITCODE; Output = ($output -join "`n") }
}

Write-Output 'Stopping and removing any existing guard service...'
$existing = Get-Service -Name $ServiceName -ErrorAction SilentlyContinue
if ($existing) {
    try { Stop-Service -Name $ServiceName -Force -ErrorAction SilentlyContinue } catch { }
    Start-Sleep -Milliseconds 500
    $null = Invoke-Sc @('delete', $ServiceName)
    Start-Sleep -Seconds 1
}

Write-Output "Creating service $ServiceName ..."
$binPath = '"' + $GuardExe + '"'
$service = New-Service -Name $ServiceName -BinaryPathName $binPath `
    -DisplayName 'Roblox VPN Guard' `
    -Description 'Owns short-lived RobloxEnv per-account WFP isolation and self-heals stale sessions. Never blocks host networking.' `
    -StartupType Automatic

# delayed-auto + restart on failure.
$null = Invoke-Sc @('config', $ServiceName, 'start=', 'delayed-auto')
$null = Invoke-Sc @('failure', $ServiceName, 'reset=', '86400', 'actions=', 'restart/1000/restart/5000/restart/15000')

# The VPN must never implicitly start at boot.
Write-Output 'Setting tunnel and WireGuardManager to Manual and stopping them...'
foreach ($name in @($TunnelService, 'WireGuardManager')) {
    $svc = Get-Service -Name $name -ErrorAction SilentlyContinue
    if ($svc) {
        $null = Invoke-Sc @('config', $name, 'start=', 'demand')
        try { Stop-Service -Name $name -Force -ErrorAction SilentlyContinue } catch { }
    }
    else {
        # A fresh machine has no tunnel service until WireGuard is installed and a config is
        # imported. The setup assistant creates it afterwards; this is not an error here.
        Write-Output "Service '$name' is not present yet; it will be created after WireGuard/config setup."
    }
}
if (Get-Service -Name $TunnelService -ErrorAction SilentlyContinue) {
    # Disable automatic restart of the tunnel service; the guard is the only component that
    # starts it and it must be able to stop it reliably on cleanup. The empty actions value
    # must be passed through cmd.exe so sc.exe receives the trailing empty argument.
    $clearFailure = & cmd.exe /c "sc.exe failure `"$TunnelService`" reset= 0 actions= `"`"" 2>&1
    if ($LASTEXITCODE -ne 0) {
        Write-Warning ("Could not clear tunnel failure actions (sc exit $LASTEXITCODE): " + ($clearFailure -join ' '))
    }
}

if (-not $SkipStart) {
    Write-Output "Starting $ServiceName ..."
    Start-Service -Name $ServiceName
    (Get-Service -Name $ServiceName) | Select-Object Name, Status, StartType | Format-Table -AutoSize
}

Write-Output 'Guard service installation complete.'
exit 0
