#Requires -RunAsAdministrator
<#
.SYNOPSIS
    Creates/updates the WireGuard tunnel service for the RobloxVPN config.

.DESCRIPTION
    WireGuard for Windows creates "WireGuardTunnel$<name>" from a .conf file. The guard owns
    starting this service; it must remain Manual and stopped when idle. This script is used
    by the setup assistant after importing a config, and can be used for repair.

    wireguard.exe is a GUI-subsystem executable, so PowerShell's "&" operator returns before
    it finishes. This script uses Start-Process -Wait and polls for the service.
#>
[CmdletBinding()]
param(
    [string]$ConfigPath = 'C:\ProgramData\RobloxVPN\config\RobloxVPN.conf',
    [string]$TunnelName = 'RobloxVPN',
    [string]$WireGuardExe = 'C:\Program Files\WireGuard\wireguard.exe'
)

$ErrorActionPreference = 'Stop'

if (-not (Test-Path -LiteralPath $ConfigPath)) {
    [Console]::Error.WriteLine("WireGuard config not found: $ConfigPath")
    exit 1
}
if (-not (Test-Path -LiteralPath $WireGuardExe)) {
    [Console]::Error.WriteLine("WireGuard for Windows is not installed: $WireGuardExe")
    exit 1
}

function Invoke-WireGuard([string[]]$Arguments) {
    $p = Start-Process -FilePath $WireGuardExe -ArgumentList $Arguments -Wait -PassThru -WindowStyle Hidden
    return $p.ExitCode
}

$serviceName = "WireGuardTunnel`$$TunnelName"
$existing = Get-Service -Name $serviceName -ErrorAction SilentlyContinue
if ($existing) {
    try { Stop-Service -Name $serviceName -Force -ErrorAction SilentlyContinue } catch { }
    $qc = (& sc.exe qc $serviceName 2>&1) -join "`n"
    if ($qc -notmatch [regex]::Escape($ConfigPath)) {
        Write-Output "Existing tunnel service points at a different config; recreating it..."
        $null = Invoke-WireGuard @('/uninstalltunnelservice', $TunnelName)
        Start-Sleep -Milliseconds 800
        $existing = $null
    }
}

if (-not $existing) {
    Write-Output "Installing tunnel service '$serviceName' for $ConfigPath ..."
    $code = Invoke-WireGuard @('/installtunnelservice', $ConfigPath)
    if ($code -ne 0) {
        [Console]::Error.WriteLine("WireGuard failed to install the tunnel service (exit $code).")
        exit 1
    }
    for ($i = 0; $i -lt 30 -and -not $existing; $i++) {
        Start-Sleep -Milliseconds 400
        $existing = Get-Service -Name $serviceName -ErrorAction SilentlyContinue
    }
}

if (-not $existing) {
    [Console]::Error.WriteLine("The tunnel service was not created: $serviceName")
    exit 1
}

# Never auto-start the VPN at boot; the guard starts it only inside a protected session.
$null = & sc.exe config $serviceName start= demand 2>&1
try { Stop-Service -Name $serviceName -Force -ErrorAction SilentlyContinue } catch { }
for ($i = 0; $i -lt 30; $i++) {
    $svc = Get-Service -Name $serviceName -ErrorAction SilentlyContinue
    if ($svc -and $svc.Status -eq 'Stopped') { break }
    Start-Sleep -Milliseconds 300
}
$svc = Get-Service -Name $serviceName -ErrorAction SilentlyContinue
if (-not $svc) {
    [Console]::Error.WriteLine("The tunnel service disappeared: $serviceName")
    exit 1
}
$svc | Select-Object Name, Status, StartType | Format-Table -AutoSize
Write-Output "WireGuard tunnel service '$serviceName' is installed (Manual)."
exit 0
