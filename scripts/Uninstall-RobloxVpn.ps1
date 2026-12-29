#Requires -RunAsAdministrator
<#
.SYNOPSIS
    Cleans up Roblox VPN services and data before the installer removes the files.

.DESCRIPTION
    Stops the guard (which cleans up any active session, WFP isolation and the tunnel),
    removes the guard and WireGuard tunnel services, runs emergency CLI cleanup and deletes
    C:\ProgramData\RobloxVPN (settings, WireGuard config, DPAPI secret, logs) unless -KeepData.

    The local account RobloxEnv and the Roblox installation inside it are intentionally kept:
    uninstalling the VPN helper should not delete the user's Roblox data/account. The account
    is left disabled. Host networking was never blocked by Roblox VPN.
#>
[CmdletBinding()]
param(
    [switch]$KeepData,
    [string]$InstallRoot = 'C:\Program Files\RobloxVPN',
    [string]$DataRoot = 'C:\ProgramData\RobloxVPN',
    [string]$TunnelName = 'RobloxVPN'
)

$ErrorActionPreference = 'Continue'
$cli = Join-Path $InstallRoot 'Cli\RobloxVpn.Cli.exe'
$wg = 'C:\Program Files\WireGuard\wireguard.exe'

function Stop-OurService([string]$name) {
    $svc = Get-Service -Name $name -ErrorAction SilentlyContinue
    if ($svc) {
        try { Stop-Service -Name $name -Force -ErrorAction SilentlyContinue } catch { }
    }
}

function Delete-OurService([string]$name) {
    if (Get-Service -Name $name -ErrorAction SilentlyContinue) {
        $null = & sc.exe delete $name 2>&1
    }
}

Write-Output 'Stopping RobloxVpnGuard and the VPN tunnel service...'
Stop-OurService 'RobloxVpnGuard'
# Give the guard time to run its cleanup (it stops environment apps, isolates, tunnel, account).
Start-Sleep -Seconds 2
Stop-OurService "WireGuardTunnel`$$TunnelName"

if (Test-Path -LiteralPath $cli) {
    Write-Output 'Running emergency cleanup (WFP, account, tunnel, legacy firewall state)...'
    try { & $cli cleanup 2>&1 | Out-Null } catch { }
}

if (Test-Path -LiteralPath $wg) {
    Write-Output "Removing WireGuard tunnel service '$TunnelName'..."
    try { & $wg /uninstalltunnelservice $TunnelName 2>&1 | Out-Null } catch { }
    Start-Sleep -Milliseconds 800
}

Delete-OurService 'RobloxVpnGuard'
Delete-OurService "WireGuardTunnel`$$TunnelName"

if (-not $KeepData -and (Test-Path -LiteralPath $DataRoot)) {
    Write-Output "Removing $DataRoot (settings, VPN config, secret, logs)..."
    Remove-Item -LiteralPath $DataRoot -Recurse -Force -ErrorAction SilentlyContinue
}

Write-Output 'Roblox VPN cleanup finished. The RobloxEnv account and its Roblox data were kept (account disabled).'
Write-Output 'Host internet and LAN were never blocked by Roblox VPN.'
exit 0
