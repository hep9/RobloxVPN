#Requires -RunAsAdministrator
<#
.SYNOPSIS
    Two-phase real Windows reboot verification for an active protected session.

.DESCRIPTION
    Phase Arm (elevated, no user session running):
      - starts a real protected session (CLI "session --app none --max-seconds N"),
      - proves the guard is Active with 18 WFP filters and both ICMP echo rules,
      - writes an arm-state file. With -Reboot it then issues a forced OS restart
        (shutdown /r /t 5 /f). Without -Reboot, perform the restart/power interruption yourself.

    Phase Verify (elevated, after the machine boots):
      - requires the boot time to be after the arm time,
      - detects whether the previous shutdown was unexpected (events 41/6008) to distinguish
        a forced power interruption from a clean restart,
      - waits for the guard service, then verifies: guard Running/Idle, zero WFP filters,
        no ICMP echo rules, tunnel Stopped/Manual, RobloxEnv disabled, no RobloxEnv processes,
        stale session file removed, host HTTPS restored,
      - for a forced interruption also requires lastCleanupReason == "startup-recovery".

    Physical power-button interruption cannot be simulated by a script. To test it, run
    "Test-Reboot.ps1 -Phase Arm" and hold the power button / use a power-cut method after it
    reports Active. This script never claims a forced interruption happened unless the OS
    logged an unexpected-shutdown event.
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)][ValidateSet('Arm', 'Verify')][string]$Phase,
    [string]$CliExe = 'C:\Program Files\RobloxVPN\Cli\RobloxVpn.Cli.exe',
    [string]$StateDir = 'C:\ProgramData\RobloxVPN\reports\reboot',
    [int]$SessionSeconds = 1800,
    [switch]$Reboot,
    [int]$TimeoutSeconds = 120
)

$ErrorActionPreference = 'Continue'
New-Item -ItemType Directory -Force -Path $StateDir | Out-Null
$processSidHelper = Join-Path $PSScriptRoot 'helpers\ProcessSid.cs'
if (-not ('RvpnProcessSid' -as [type])) {
    Add-Type -Path $processSidHelper -ErrorAction Stop
}
$stateFile = Join-Path $StateDir 'arm-state.json'
$stamp = Get-Date -Format 'yyyyMMdd-HHmmss'
$script:Checks = 0
$script:Failures = 0
$script:Results = @()

function Log([string]$text) {
    $line = "[{0}] {1}" -f (Get-Date -Format 'HH:mm:ss'), $text
    Write-Host $line
}
function Check([bool]$condition, [string]$name) {
    $script:Checks++
    if ($condition) { Log ("PASS: {0}" -f $name) }
    else { $script:Failures++; Log ("FAIL: {0}" -f $name) }
    $script:Results += [pscustomobject]@{ name = $name; pass = [bool]$condition }
}
function Invoke-CliJson([string[]]$CliArguments) {
    $output = & $CliExe @CliArguments 2>&1
    $text = ($output -join "`n")
    try { return ($text | ConvertFrom-Json) } catch { return [pscustomobject]@{ ok = $false; message = $text; status = $null } }
}
function Get-GuardStatus {
    $r = Invoke-CliJson @('guard-status')
    if ($r -and $r.status) { return $r.status }
    return $null
}
function Wait-GuardPhase([string]$Expected, [int]$TimeoutSec = 45) {
    $deadline = (Get-Date).AddSeconds($TimeoutSec)
    do {
        $g = Get-GuardStatus
        if ($g -and $g.phase -eq $Expected) { return $g }
        Start-Sleep -Milliseconds 700
    } while ((Get-Date) -lt $deadline)
    return $null
}
function Get-WfpFilterCount {
    $n = (& $CliExe wfp-count 2>$null | Select-Object -Last 1)
    if ("$n" -match '^\d+$') { return [int]$n }
    return -1
}
function Get-IcmpRules {
    return @(Get-NetFirewallRule -ErrorAction SilentlyContinue | Where-Object {
        $_.DisplayName -like 'RobloxVPN - Block ICMP*'
    })
}
function Get-EnvProcessCount([string]$Sid) {
    $count = 0
    foreach ($p in @(Get-CimInstance Win32_Process -ErrorAction SilentlyContinue)) {
        try {
            if ([RvpnProcessSid]::GetProcessSid([int]$p.ProcessId) -eq $Sid) { $count++ }
        } catch { }
    }
    return $count
}
function Get-HostHttpsCode {
    return "$(& curl.exe -4 -s -o NUL -w '%{http_code}' --max-time 12 https://www.cloudflare.com/cdn-cgi/trace 2>$null)"
}
function Wait-HostHttps([int]$TimeoutSec = 35) {
    $deadline = (Get-Date).AddSeconds($TimeoutSec)
    do {
        if ((Get-HostHttpsCode) -eq '200') { return $true }
        try { Clear-DnsClientCache -ErrorAction SilentlyContinue } catch { }
        Start-Sleep -Milliseconds 900
    } while ((Get-Date) -lt $deadline)
    return $false
}

$exitCode = 0
try {
    if (-not (Test-Path -LiteralPath $CliExe)) { throw "CLI not found: $CliExe" }
    $settings = Get-Content -LiteralPath 'C:\ProgramData\RobloxVPN\config\settings.json' -Raw -Encoding UTF8 | ConvertFrom-Json
    $sid = [string]$settings.environmentSid
    $tunnelService = [string]$settings.tunnelService
    if (-not $tunnelService) { $tunnelService = 'WireGuardTunnel$RobloxVPN' }

    if ($Phase -eq 'Arm') {
        Log '=== Reboot verification: Arm phase ==='
        & $CliExe disarm *> $null 2>&1
        $null = Wait-GuardPhase 'Idle' 25
        Start-Sleep -Seconds 2
        $beforeBoot = (Get-CimInstance Win32_OperatingSystem).LastBootUpTime.ToUniversalTime()
        $owner = Start-Process -FilePath $CliExe -ArgumentList @('session', '--app', 'none', '--max-seconds', $SessionSeconds, '--quiet') `
            -PassThru -WindowStyle Hidden
        $g = Wait-GuardPhase 'Active' 50
        if (-not $g) {
            if ($owner -and -not $owner.HasExited) { Stop-Process -Id $owner.Id -Force -ErrorAction SilentlyContinue }
            throw 'Guard did not reach Active; cannot arm the reboot test.'
        }
        $filters = Get-WfpFilterCount
        $icmp = (Get-IcmpRules).Count
        $envUser = Get-LocalUser -Name $settings.environmentUser -ErrorAction SilentlyContinue
        $armed = [ordered]@{
            armedUtc = (Get-Date).ToUniversalTime().ToString('yyyy-MM-ddTHH:mm:ssZ')
            computerName = $env:COMPUTERNAME
            ownerPid = $owner.Id
            sessionSeconds = $SessionSeconds
            guardPhase = $g.phase
            filterCount = $filters
            icmpRuleCount = $icmp
            environmentEnabled = [bool]($envUser -and $envUser.Enabled)
            bootTimeBeforeArmUtc = $beforeBoot.ToString('yyyy-MM-ddTHH:mm:ssZ')
        }
        $armed | ConvertTo-Json | Set-Content -LiteralPath $stateFile -Encoding UTF8
        Check ($g.phase -eq 'Active') 'Arm: guard Active with a real session owner'
        Check ($filters -eq 18) ("Arm: 18 WFP filters active (got {0})" -f $filters)
        Check ($icmp -ge 2) ("Arm: both ICMP echo rules present (found {0})" -f $icmp)
        Check ($armed.environmentEnabled) 'Arm: RobloxEnv account enabled during the active session'
        Log ("Armed state written: {0}" -f $stateFile)
        if ($script:Failures -eq 0) {
            if ($Reboot) {
                Log 'Issuing forced OS restart in 5 seconds (shutdown /r /t 5 /f)...'
                & shutdown.exe /r /t 5 /f /c 'RobloxVPN reboot verification (Test-Reboot.ps1)' | Out-Null
            } else {
                Log 'Session is Active. Reboot now (clean restart or hold the power button for forced interruption), then run:'
                Log ("  powershell -NoProfile -ExecutionPolicy Bypass -File `"$PSCommandPath`" -Phase Verify")
            }
        } else {
            if ($owner -and -not $owner.HasExited) { Stop-Process -Id $owner.Id -Force -ErrorAction SilentlyContinue }
            & $CliExe disarm *> $null 2>&1
            $exitCode = 1
        }
    }
    elseif ($Phase -eq 'Verify') {
        Log '=== Reboot verification: Verify phase ==='
        if (-not (Test-Path -LiteralPath $stateFile)) { throw "Arm state not found: $stateFile. Run -Phase Arm before rebooting." }
        $armed = Get-Content -LiteralPath $stateFile -Raw -Encoding UTF8 | ConvertFrom-Json
        $armedUtc = [DateTimeOffset]::Parse([string]$armed.armedUtc).UtcDateTime
        $bootUtc = (Get-CimInstance Win32_OperatingSystem).LastBootUpTime.ToUniversalTime()
        $bootAfterArm = $bootUtc -gt $armedUtc
        Log ("armed={0:o} boot={1:o} bootAfterArm={2} machine={3}" -f $armedUtc, $bootUtc, $bootAfterArm, $env:COMPUTERNAME)
        if (-not $bootAfterArm) {
            Log 'RESULT: NOT TESTED (Windows has not rebooted since the Arm phase; reboot/power-cut first, then run -Phase Verify).'
            exit 0
        }
        Check ([string]$armed.computerName -eq $env:COMPUTERNAME) 'Verify: same computer as the Arm phase'
        Check $bootAfterArm 'Verify: Windows boot time is after the Arm time (a real reboot happened)'
        Check ([int]$armed.filterCount -eq 18 -and [string]$armed.guardPhase -eq 'Active') 'Verify: Arm state proves the session was Active with 18 filters before the reboot'

        # Unexpected shutdown events since the arm time identify a forced power interruption.
        $unexpected = @()
        try {
            $unexpected = @(Get-WinEvent -FilterHashtable @{
                LogName = 'System'; Id = 41, 6008; StartTime = $armedUtc.AddMinutes(-2)
            } -ErrorAction SilentlyContinue)
        } catch { }
        $forced = $unexpected.Count -gt 0
        Log ("unexpected shutdown / power-loss events since arm: {0} (forced={1})" -f $unexpected.Count, $forced)
        if ($unexpected.Count -gt 0) {
            foreach ($e in $unexpected | Select-Object -First 4) {
                Log ("  event {0} at {1:o}: {2}" -f $e.Id, $e.TimeCreated.ToUniversalTime(), (($e.Message -split "`n")[0]))
            }
        }

        # Wait for the guard service after boot (it may be delayed-start).
        $deadline = (Get-Date).AddSeconds($TimeoutSeconds)
        $svc = $null
        do {
            $svc = Get-Service -Name 'RobloxVpnGuard' -ErrorAction SilentlyContinue
            if ($svc -and $svc.Status -eq 'Running') { break }
            Start-Sleep -Milliseconds 800
        } while ((Get-Date) -lt $deadline)
        Check ($svc -and $svc.Status -eq 'Running') 'Verify: RobloxVpnGuard service is Running after boot'
        $g = Wait-GuardPhase 'Idle' $TimeoutSeconds
        Check ($g -ne $null) 'Verify: guard reached Idle after start/recovery'
        if ($g) { Log ("  guard lastCleanupReason: '{0}'" -f $g.lastCleanupReason) }

        Start-Sleep -Seconds 2
        $filters = Get-WfpFilterCount
        Check ($filters -eq 0) ("Verify: zero WFP filters after boot/recovery (got {0})" -f $filters)
        $icmp = @(Get-IcmpRules).Count
        Check ($icmp -eq 0) ("Verify: no RobloxVPN ICMP echo rules after recovery (found {0})" -f $icmp)
        $tSvc = Get-Service -Name $tunnelService -ErrorAction SilentlyContinue
        Check ($tSvc -and $tSvc.Status -eq 'Stopped') 'Verify: WireGuard tunnel service is Stopped'
        Check ($tSvc -and $tSvc.StartType -eq 'Manual') 'Verify: WireGuard tunnel service StartType is Manual (no autostart)'
        $wgMgr = Get-Service -Name 'WireGuardManager' -ErrorAction SilentlyContinue
        Check ($wgMgr -and $wgMgr.Status -eq 'Stopped' -and $wgMgr.StartType -eq 'Manual') 'Verify: WireGuardManager is Stopped/Manual'
        $envUser = Get-LocalUser -Name $settings.environmentUser -ErrorAction SilentlyContinue
        Check ($envUser -and -not $envUser.Enabled) 'Verify: RobloxEnv account is disabled after boot'
        $envCount = Get-EnvProcessCount -Sid $sid
        Check ($envCount -eq 0) ("Verify: no RobloxEnv-owned processes after boot (found {0})" -f $envCount)
        $staleSession = Test-Path -LiteralPath 'C:\ProgramData\RobloxVPN\state\session.json'
        Check (-not $staleSession) 'Verify: stale session.json removed by recovery'
        Check (Wait-HostHttps 35) 'Verify: host HTTPS is restored after boot'

        if ($forced) {
            Check ($g -and "$($g.lastCleanupReason)" -eq 'startup-recovery') 'Verify(forced power loss): guard performed startup-recovery of the stale session/filters'
        } else {
            Check ($g -and ("$($g.lastCleanupReason)" -eq 'startup-recovery' -or [string]::IsNullOrEmpty([string]$g.lastCleanupReason))) 'Verify(clean restart): either startup-recovery ran or the clean service stop left no stale state'
        }

        $result = if ($script:Failures -eq 0) { 'PASS' } else { 'FAIL' }
        Log ("RESULT: {0} ({1} checks, {2} failures, forcedInterruption={3})" -f $result, $script:Checks, $script:Failures, $forced)
        $guardReason = $null
        if ($g) { $guardReason = $g.lastCleanupReason }
        $report = [ordered]@{
            generatedUtc = (Get-Date).ToUniversalTime().ToString('yyyy-MM-ddTHH:mm:ssZ')
            phase = 'Verify'
            result = $result
            checks = $script:Checks
            failures = $script:Failures
            forcedInterruptionDetected = $forced
            unexpectedShutdownEvents = $unexpected.Count
            armedUtc = $armedUtc.ToString('o')
            bootUtc = $bootUtc.ToString('o')
            guardLastCleanupReason = $guardReason
            filterCount = $filters
            icmpRuleCount = $icmp
            items = $script:Results
        }
        $reportPath = Join-Path $StateDir ("verify-$stamp.json")
        $report | ConvertTo-Json -Depth 6 | Set-Content -LiteralPath $reportPath -Encoding UTF8
        Log ("Evidence: {0}" -f $reportPath)
        if ($script:Failures -gt 0) { $exitCode = 1 }
    }
}
catch {
    Log ('ERROR: ' + $_.Exception.Message)
    $exitCode = 1
}
if ($Phase -eq 'Verify' -and $script:Checks -eq 0) {
    Log 'RESULT: NOT TESTED (no checks executed)'
}
exit $exitCode
