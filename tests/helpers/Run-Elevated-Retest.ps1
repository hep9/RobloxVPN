#Requires -RunAsAdministrator
<#
One-shot elevated orchestrator (launched via UAC by the agent):
  1. installs the freshly built 2.5.12-dev installer silently,
  2. confirms the installed CLI has the new wfp-tamper command,
  3. runs Tamper, DnsExfil and Blackhole scenarios against the installed new build,
  4. arms the real reboot test and registers a SYSTEM scheduled task to run Verify after boot,
  5. schedules a restart in 30 seconds. Hold the physical power button during the countdown
     if a true forced power interruption is wanted; otherwise Windows performs a forced restart.
All logs/evidence are written to C:\Users\Public\RobloxVPN-Retest (readable by the agent).
#>
[CmdletBinding()]
param(
    [string]$Root = 'C:\Users\mh201\OneDrive\Documents\deepseek-harness\default-workspace\roblox-vpn-sandbox',
    [string]$Installer = '',
    [string]$OutRoot = 'C:\Users\Public\RobloxVPN-Retest',
    [switch]$SkipReboot
)

$ErrorActionPreference = 'Continue'
$stamp = Get-Date -Format 'yyyyMMdd-HHmmss'
$runDir = Join-Path $OutRoot ("run-" + $stamp)
New-Item -ItemType Directory -Force -Path $runDir | Out-Null
$log = Join-Path $runDir 'run.log'

function Log([string]$text) {
    $line = "[{0}] {1}" -f (Get-Date -Format 'HH:mm:ss'), $text
    Write-Host $line
    Add-Content -LiteralPath $log -Value $line -Encoding UTF8
}

try {
    # Make the evidence tree readable by the normal user and SYSTEM (needed for the post-boot task).
    & icacls.exe $OutRoot /grant "$($env:USERNAME):(OI)(CI)F" /grant '*S-1-5-18:(OI)(CI)F' /T /C *> $null
}
catch { }

try {
    $isAdmin = (New-Object Security.Principal.WindowsPrincipal([Security.Principal.WindowsIdentity]::GetCurrent())).IsInRole(
        [Security.Principal.WindowsBuiltInRole]::Administrator)
    Log ("Elevated={0} user={1}" -f $isAdmin, [Security.Principal.WindowsIdentity]::GetCurrent().Name)
    if (-not $isAdmin) { throw 'This script must run elevated.' }

    if ([string]::IsNullOrWhiteSpace($Installer)) {
        $Installer = Join-Path $Root 'dist\dev\RobloxVPN-Setup-2.5.12-dev.exe'
    }
    if (-not (Test-Path -LiteralPath $Installer)) { throw "Installer not found: $Installer" }
    Log ("Installer: {0} ({1} bytes, SHA256 {2})" -f $Installer, (Get-Item -LiteralPath $Installer).Length,
        (Get-FileHash -LiteralPath $Installer -Algorithm SHA256).Hash)

    Log '=== 1. Installing 2.5.12-dev silently ==='
    $install = Start-Process -FilePath $Installer -ArgumentList @('/VERYSILENT', '/SUPPRESSMSGBOXES', '/NORESTART', '/SP-') -Wait -PassThru
    Log ("Installer exit code: {0}" -f $install.ExitCode)

    $cli = Join-Path $env:ProgramFiles 'RobloxVPN\Cli\RobloxVpn.Cli.exe'
    if (-not (Test-Path -LiteralPath $cli)) { throw "Installed CLI not found: $cli" }
    $versionText = (& $cli version 2>&1) -join "`n"
    Log ('Installed CLI version: ' + $versionText)
    $helpText = (& $cli help 2>&1) -join "`n"
    if ($helpText -notmatch 'Usage:\s*wfp-tamper' -and $helpText -notmatch 'wfp-tamper <0\.\.17>') {
        Log 'WARNING: installed CLI still does not advertise wfp-tamper.'
    } else {
        Log 'Installed CLI advertises wfp-tamper.'
    }

    Start-Sleep -Seconds 3
    try {
        $guard = Get-Service -Name 'RobloxVpnGuard' -ErrorAction SilentlyContinue
        Log ("Guard service: {0}" -f $(if ($guard) { $guard.Status } else { 'not found' }))
        if ($guard -and $guard.Status -ne 'Running') { Start-Service -Name 'RobloxVpnGuard' -ErrorAction SilentlyContinue }
    } catch { Log ('Guard check/start: ' + $_.Exception.Message) }
    & $cli disarm *> $null
    Start-Sleep -Seconds 3

    Log '=== 2. Running remaining P0 scenarios against the installed new build ==='
    $finalTest = Join-Path $Root 'tests\Test-FinalVerification.ps1'
    $finalReportDir = Join-Path $runDir 'final'
    foreach ($scenario in @('Tamper', 'DnsExfil', 'Blackhole')) {
        $scLog = Join-Path $runDir ("scenario-" + $scenario + ".log")
        Log ("--- scenario {0} starting ---" -f $scenario)
        & powershell.exe -NoProfile -ExecutionPolicy Bypass -File $finalTest -Scenario $scenario `
            -ReportDir $finalReportDir -SessionSeconds 240 *> $scLog
        $code = $LASTEXITCODE
        Log ("scenario {0} exit code {1}" -f $scenario, $code)
        try {
            $tail = @(Get-Content -LiteralPath $scLog -Tail 8 -ErrorAction SilentlyContinue)
            foreach ($line in $tail) { Log ('  ' + $line) }
        } catch { }
    }
    try {
        Copy-Item -LiteralPath 'C:\ProgramData\RobloxVPN\logs\app.log' -Destination (Join-Path $runDir 'app.log') -Force -ErrorAction SilentlyContinue
    } catch { }

    if ($SkipReboot) {
        Log 'SkipReboot specified; stopping before Arm/reboot.'
        exit 0
    }

    Log '=== 3. Arming real reboot verification ==='
    $rebootDir = Join-Path $runDir 'reboot'
    New-Item -ItemType Directory -Force -Path $rebootDir | Out-Null
    & icacls.exe $runDir /grant "$($env:USERNAME):(OI)(CI)F" /grant '*S-1-5-18:(OI)(CI)F' /T /C *> $null
    $armLog = Join-Path $runDir 'arm.log'
    & powershell.exe -NoProfile -ExecutionPolicy Bypass -File (Join-Path $Root 'tests\Test-Reboot.ps1') `
        -Phase Arm -StateDir $rebootDir -SessionSeconds 1800 *> $armLog
    $armCode = $LASTEXITCODE
    Log ("Arm exit code {0}" -f $armCode)
    try { foreach ($line in @(Get-Content -LiteralPath $armLog -Tail 10)) { Log ('  ' + $line) } } catch { }
    if ($armCode -ne 0) { Log 'Arm failed; not scheduling a reboot.'; exit 1 }

    Log '=== 4. Registering post-boot Verify task (SYSTEM, AtStartup) ==='
    $scriptsDir = Join-Path $runDir 'scripts'
    New-Item -ItemType Directory -Force -Path (Join-Path $scriptsDir 'helpers') | Out-Null
    Copy-Item -LiteralPath (Join-Path $Root 'tests\Test-Reboot.ps1') -Destination (Join-Path $scriptsDir 'Test-Reboot.ps1') -Force
    Copy-Item -LiteralPath (Join-Path $Root 'tests\helpers\ProcessSid.cs') -Destination (Join-Path $scriptsDir 'helpers\ProcessSid.cs') -Force
    Copy-Item -LiteralPath (Join-Path $Root 'tests\helpers\reboot-verify-wrapper.ps1') -Destination (Join-Path $scriptsDir 'reboot-verify-wrapper.ps1') -Force
    $taskName = 'RobloxVPN-RebootVerify'
    $argument = "-NoProfile -ExecutionPolicy Bypass -File `"$scriptsDir\reboot-verify-wrapper.ps1`" -ScriptDir `"$scriptsDir`" -StateDir `"$rebootDir`" -CliExe `"$cli`" -TaskName $taskName"
    $action = New-ScheduledTaskAction -Execute 'powershell.exe' -Argument $argument
    $trigger = New-ScheduledTaskTrigger -AtStartup
    $principal = New-ScheduledTaskPrincipal -UserId 'NT AUTHORITY\SYSTEM' -LogonType ServiceAccount -RunLevel Highest
    $settings = New-ScheduledTaskSettingsSet -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries -ExecutionTimeLimit (New-TimeSpan -Minutes 10)
    Register-ScheduledTask -TaskName $taskName -Action $action -Trigger $trigger -Principal $principal -Settings $settings -Force | Out-Null
    Log ("Scheduled task {0} registered." -f $taskName)

    $notice = @"
RobloxVPN reboot verification armed at $(Get-Date -Format 'yyyy-MM-dd HH:mm:ss').
Evidence: $runDir
After the reboot a SYSTEM task runs Verify automatically and writes:
  $rebootDir\verify-autorun.log
  $rebootDir\verify-*.json
Reboot is scheduled in 30 seconds. To test a TRUE forced power interruption, hold the
physical power button during the countdown; otherwise Windows performs a forced restart.
"@
    Set-Content -LiteralPath (Join-Path $OutRoot 'REBOOT-SCHEDULED.txt') -Value $notice -Encoding UTF8
    Log '=== 5. Scheduling restart in 30 seconds (hold power button for a hard power cut) ==='
    & shutdown.exe /r /t 30 /f /c 'RobloxVPN reboot verification: hold the power button now for the forced power-cut test' | Out-Null
    Log ("shutdown exit code {0}" -f $LASTEXITCODE)
    Log 'Done. The machine will restart in 30 seconds.'
}
catch {
    Log ('FATAL: ' + $_.Exception.Message)
    exit 1
}
