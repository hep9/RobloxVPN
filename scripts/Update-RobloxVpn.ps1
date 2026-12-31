#Requires -Version 5.1
<#
.SYNOPSIS
    Universal in-place updater helper for ROshield (protocol/install name kept for 2.x).

.DESCRIPTION
    Started by the launcher/CLI (or manually) with an installer path. It waits for the
    current application process to exit, verifies the optional SHA-256, runs the normal
    ROshield-Setup installer silently, then opens the updated launcher. The installer keeps
    C:\ProgramData\RobloxVPN, the WireGuard config, the RobloxEnv account and Roblox data.
#>
param(
    [Parameter(Mandatory = $true)][string]$InstallerPath,
    [int]$ParentPid = 0,
    [string]$ExpectedSha256 = '',
    [string]$LauncherPath = '',
    [string]$LogPath = 'C:\ProgramData\RobloxVPN\logs\update.log'
)

$ErrorActionPreference = 'Stop'

function Write-UpdateLog {
    param([string]$Message)
    try {
        $directory = Split-Path -Parent $LogPath
        if ($directory -and -not (Test-Path -LiteralPath $directory)) {
            New-Item -ItemType Directory -Force -Path $directory | Out-Null
        }
        $line = '[{0}] {1}' -f (Get-Date -Format o), $Message
        Add-Content -LiteralPath $LogPath -Value $line -Encoding UTF8
    }
    catch {
        # Logging must never prevent the update.
    }
}

# Only one helper may install at a time. Without this, two launcher instances could start
# two installers, resulting in a failed concurrent install and two relaunched windows.
$updateMutex = New-Object System.Threading.Mutex($false, 'Local\RobloxVPNUpdate')
$mutexAcquired = $false
try {
    $mutexAcquired = $updateMutex.WaitOne(0)
}
catch [System.Threading.AbandonedMutexException] {
    $mutexAcquired = $true
}
if (-not $mutexAcquired) {
    Write-UpdateLog 'Another update helper is already running; exiting.'
    $updateMutex.Dispose()
    exit 0
}

try {
    $InstallerPath = [System.IO.Path]::GetFullPath($InstallerPath)
    Write-UpdateLog "Update helper started. installer=$InstallerPath parentPid=$ParentPid"

    if (-not (Test-Path -LiteralPath $InstallerPath -PathType Leaf)) {
        Write-UpdateLog 'Installer file is missing.'
        exit 2
    }
    if ([System.IO.Path]::GetExtension($InstallerPath) -ne '.exe') {
        Write-UpdateLog 'Installer must be an .exe file.'
        exit 2
    }

    $versionInfo = (Get-Item -LiteralPath $InstallerPath).VersionInfo
    # Accept the ROshield installer and installers from the pre-rename line ("Roblox VPN")
    # so a 2.5.18 installation can upgrade to the rebranded installer in place.
    if (-not $versionInfo.ProductName -or
        (($versionInfo.ProductName -notlike '*ROshield*') -and ($versionInfo.ProductName -notlike '*Roblox VPN*'))) {
        Write-UpdateLog ('Refusing to run a file that is not an ROshield installer: ' + $versionInfo.ProductName)
        exit 3
    }

    $ExpectedSha256 = "$ExpectedSha256".Trim()
    if ($ExpectedSha256 -notmatch '^[0-9A-Fa-f]{64}$') {
        Write-UpdateLog 'A valid SHA-256 checksum is required; update aborted.'
        exit 4
    }
    $actual = (Get-FileHash -LiteralPath $InstallerPath -Algorithm SHA256).Hash
    if ($actual -ne $ExpectedSha256.ToUpperInvariant()) {
        Write-UpdateLog 'SHA-256 mismatch; update aborted.'
        exit 4
    }
    Write-UpdateLog 'SHA-256 verified.'

    if ($ParentPid -gt 0) {
        try {
            Wait-Process -Id $ParentPid -Timeout 120 -ErrorAction SilentlyContinue
        }
        catch {
            # The application may already have exited.
        }
        Start-Sleep -Milliseconds 800
    }

    $arguments = @('/VERYSILENT', '/SUPPRESSMSGBOXES', '/NORESTART', '/SP-')
    $exitCode = -1
    for ($attempt = 1; $attempt -le 2; $attempt++) {
        Write-UpdateLog "Running the installer silently (attempt $attempt)..."
        $process = Start-Process -FilePath $InstallerPath -ArgumentList $arguments -Wait -PassThru
        $exitCode = $process.ExitCode
        Write-UpdateLog "Installer finished with exit code $exitCode."
        if (($exitCode -eq 0) -or ($exitCode -eq 3010) -or ($exitCode -eq 1641)) {
            break
        }
        if ($attempt -lt 2) {
            Write-UpdateLog 'Installer failed; waiting 3 seconds before one retry...'
            Start-Sleep -Seconds 3
        }
    }

    if (-not $LauncherPath) {
        $LauncherPath = Join-Path $env:ProgramFiles 'RobloxVPN\Launcher\RobloxVpn.Launcher.exe'
    }

    if (Test-Path -LiteralPath $LauncherPath -PathType Leaf) {
        try {
            Start-Process -FilePath $LauncherPath -WorkingDirectory (Split-Path -Parent $LauncherPath) | Out-Null
            Write-UpdateLog 'Launcher started after update.'
        }
        catch {
            Write-UpdateLog ('Could not start the launcher: ' + $_.Exception.Message)
        }
    }
    else {
        Write-UpdateLog ('Launcher not found after update: ' + $LauncherPath)
    }

    if (($exitCode -eq 0) -or ($exitCode -eq 3010) -or ($exitCode -eq 1641)) {
        exit 0
    }
    exit 1
}
catch {
    Write-UpdateLog ('Update helper failed: ' + $_.Exception.Message)
    exit 1
}
finally {
    try { $updateMutex.ReleaseMutex() } catch { }
    $updateMutex.Dispose()
}
