#Requires -RunAsAdministrator
<#
.SYNOPSIS
    Exercises the guided default-browser flow's non-interactive parts (v2.1).

.DESCRIPTION
    assoc-begin stops the guard, enables RobloxEnv with a temporary keyboard-friendly
    password, writes the DPAPI secret, and registers the internal browser ProgId in that
    account's HKCU. This test checks that intermediate state, then calls assoc-end which
    rotates the password back to a strong secret, disables the account and restarts the
    guard. Finally verify-assoc runs a short protected session and checks the association.

    The interactive Windows step (switch user -> Settings -> Default apps) is NOT performed
    and must be verified by a human on a clean machine.
#>
[CmdletBinding()]
param(
    [string]$CliExe = 'C:\Program Files\RobloxVPN\Cli\RobloxVpn.Cli.exe',
    [string]$ReportPath = 'C:\ProgramData\RobloxVPN\reports\association-flow-test.log'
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

function Invoke-CliJson([string[]]$Arguments) {
    $out = & $CliExe @Arguments 2>$null
    $code = $LASTEXITCODE
    $text = (($out | Out-String).Trim())
    try { $j = $text | ConvertFrom-Json } catch { $j = $null }
    return @{ Code = $code; Json = $j; Text = $text }
}

function Get-GuardStatus {
    $r = Invoke-CliJson @('guard-status')
    if ($r.Json -and $r.Json.status) { return $r.Json.status }
    return $null
}

function Wait-GuardPhase([string]$Phase, [int]$TimeoutSeconds = 45) {
    $deadline = (Get-Date).AddSeconds($TimeoutSeconds)
    do {
        $g = Get-GuardStatus
        if ($g -and $g.phase -eq $Phase) { return $g }
        Start-Sleep -Milliseconds 500
    } while ((Get-Date) -lt $deadline)
    return $null
}

$g = Get-GuardStatus
if (-not $g) { Log 'guard-status failed'; exit 1 }
if ($g.phase -ne 'Idle') {
    Log "A protected session is active (phase $($g.phase)). Stop Roblox/browser and rerun."
    exit 2
}

$beginOk = $false
try {
    Log '=== assoc-begin ==='
    $begin = Invoke-CliJson @('assoc-begin')
    $beginOk = ($begin.Code -eq 0 -and $begin.Json -and $begin.Json.ok -eq $true)
    Check $beginOk 'assoc-begin ok'
    Check ($begin.Json.temporaryPassword -and $begin.Json.temporaryPassword.Length -ge 8) 'temporary password returned (value not logged)'

    $guardSvc = Get-Service -Name 'RobloxVpnGuard' -ErrorAction SilentlyContinue
    Check ($guardSvc -and $guardSvc.Status -eq 'Stopped') 'guard stopped during guided step'
    $envUser = Get-LocalUser -Name 'RobloxEnv' -ErrorAction SilentlyContinue
    Check ($envUser -and $envUser.Enabled) 'RobloxEnv enabled during guided step'
    $secret = Invoke-CliJson @('setup-info')
    Check ($secret.Json.secretReadable -eq $true) 'DPAPI secret readable during guided step'

    # The registration script writes HKCU of RobloxEnv. Wait for the temporary logon's profile
    # to unload, then inspect the offline hive under a temporary key (read-only check).
    $hive = 'C:\Users\RobloxEnv\NTUSER.DAT'
    $loaded = $false
    try {
        if (Test-Path -LiteralPath $hive) {
            for ($attempt = 0; $attempt -lt 25 -and -not $loaded; $attempt++) {
                $load = & reg.exe load 'HKU\RobloxVpnAssocCheck' $hive 2>&1
                $loaded = ($LASTEXITCODE -eq 0)
                if (-not $loaded) { Start-Sleep -Milliseconds 800 }
            }
            if ($loaded) {
                $q = & reg.exe query 'HKU\RobloxVpnAssocCheck\Software\Classes\RobloxIsoBrowser' 2>&1
                Check ($LASTEXITCODE -eq 0) 'RobloxIsoBrowser ProgId registered in RobloxEnv HKCU'
                Check (($q -join "`n") -match 'Roblox Isolated Browser') 'ProgId display name present'
            }
            else { Check $false 'could not load RobloxEnv hive for verification (profile still in use)' }
        }
        else { Check $false 'RobloxEnv NTUSER.DAT not found' }
    }
    finally {
        if ($loaded) { $null = & reg.exe unload 'HKU\RobloxVpnAssocCheck' 2>&1 }
    }
}
finally {
    Log '=== assoc-end (restore) ==='
    $end = Invoke-CliJson @('assoc-end')
    Check ($end.Code -eq 0 -and $end.Json -and $end.Json.ok -eq $true) ('assoc-end ok: ' + $end.Json.message)
    $running = Wait-GuardPhase 'Idle' 45
    Check ($null -ne $running) 'guard running and Idle after restore'
    $envUser = Get-LocalUser -Name 'RobloxEnv' -ErrorAction SilentlyContinue
    Check ($envUser -and -not $envUser.Enabled) 'RobloxEnv disabled after restore'
    $info = Invoke-CliJson @('setup-info')
    Check ($info.Json.secretReadable -eq $true) 'DPAPI secret readable after rotation'
}

Log '=== verify association in a short protected session ==='
$verify = Invoke-CliJson @('verify-assoc')
Check ($verify.Code -eq 0 -and $verify.Json.ok -eq $true) ('verify-assoc ok: ' + $verify.Json.message)

Log '=== final idle state ==='
$g = Wait-GuardPhase 'Idle' 30
Check ($null -ne $g) 'guard Idle at end'
Check ($g -and $g.filterCount -eq 0) 'no WFP filters at end'
$tunnel = Get-Service -Name 'WireGuardTunnel$RobloxVPN' -ErrorAction SilentlyContinue
Check ($tunnel -and $tunnel.Status -eq 'Stopped') 'tunnel stopped at end'
$envUser = Get-LocalUser -Name 'RobloxEnv' -ErrorAction SilentlyContinue
Check ($envUser -and -not $envUser.Enabled) 'RobloxEnv disabled at end'

Log ("RESULT: {0} - {1} checks, {2} failures" -f $(if ($script:FailureCount -eq 0) { 'PASS' } else { 'FAIL' }), $script:CheckCount, $script:FailureCount)
if ($script:FailureCount -eq 0) { exit 0 } else { exit 1 }
