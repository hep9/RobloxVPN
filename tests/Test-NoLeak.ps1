#Requires -RunAsAdministrator
<#
.SYNOPSIS
    Packet-capture backed "Proof of No Leak" test suite for Roblox VPN.

.DESCRIPTION
    REQUIRES an elevated administrator, an installed app with a working WireGuard config,
    and the Packet Monitor feature (pktmon.exe, built into Windows 10 1809+/Windows 11).

    For each scenario the script tries real traffic from the RobloxEnv account to the public
    internet while protection is supposed to hold, captures packets on the physical NICs with
    pktmon, converts them to pcapng + text, and checks that a unique plaintext HTTP probe
    marker never appears on the physical wire. It also verifies host connectivity preservation.

    Scenarios:
      A. Active protected session: RobloxEnv IPv4/IPv6 via VPN, ICMPv4/ICMPv6 echo blocked for
         host and environment, host DNS/HTTPS/LAN still work.
      B. VPN tunnel service stopped while active: guard tears down, environment direct HTTP/DNS
         fail, host HTTPS is restored.
      C. Guard process killed with SCM failure-restart temporarily disabled and tunnel stopped:
         persistent WFP/DNS/ICMP protections must keep blocking RobloxEnv (including DNS and
         ICMP echo) while the guard is dead. Then the guard is restarted and recovery verified.
      D. WireGuard service process killed while active: guard detects tunnel loss, tears down,
         environment direct probes fail.
      E. Launch-before-readiness: with the tunnel service temporarily disabled, a session
         request must fail and no RobloxPlayerBeta process may be created for RobloxEnv.

    Evidence (report.txt, *.etl, *.pcapng, *.txt) is written under ReportDir.

    NOTE: This script mutates services/firewall/guard state and must only be run while no
    user is in a protected session. The implementer could not execute it in the development
    harness (non-elevated shell); run it from an elevated PowerShell to collect evidence.
#>
[CmdletBinding()]
param(
    [string]$SettingsPath = 'C:\ProgramData\RobloxVPN\config\settings.json',
    [string]$CliExe = 'C:\Program Files\RobloxVPN\Cli\RobloxVpn.Cli.exe',
    [string]$ReportDir = 'C:\ProgramData\RobloxVPN\reports\no-leak',
    [int]$SessionSeconds = 180,
    [string]$SecurityTestsExe = ''
)

$ErrorActionPreference = 'Continue'
$stamp = 'no-leak-' + (Get-Date -Format 'yyyyMMdd-HHmmss')
$out = Join-Path $ReportDir $stamp
New-Item -ItemType Directory -Force -Path $out | Out-Null
$report = Join-Path $out 'report.txt'
Set-Content -Path $report -Value '' -Encoding UTF8

$script:Checks = 0
$script:Failures = 0
$script:Skips = 0
$script:Owners = New-Object System.Collections.Generic.List[System.Diagnostics.Process]
$script:FailureActionsChanged = $false

function Log([string]$text) {
    $line = "[{0}] {1}" -f (Get-Date -Format 'HH:mm:ss'), $text
    Write-Host $line
    Add-Content -Path $report -Value $line -Encoding UTF8
}

function Check([bool]$condition, [string]$name) {
    $script:Checks++
    if ($condition) { Log ("PASS: {0}" -f $name) }
    else { $script:Failures++; Log ("FAIL: {0}" -f $name) }
}

function Skip([string]$name) {
    $script:Skips++
    Log ("SKIP: {0}" -f $name)
}

if (-not (Get-Command pktmon.exe -ErrorAction SilentlyContinue)) {
    Log 'UNRESOLVED: pktmon.exe is not available; packet-capture proof cannot be produced.'
    exit 2
}

$settings = Get-Content -LiteralPath $SettingsPath -Raw -Encoding UTF8 | ConvertFrom-Json
$tunnelService = [string]$settings.tunnelService
if (-not $tunnelService) { $tunnelService = 'WireGuardTunnel$RobloxVPN' }
$environmentUser = [string]$settings.environmentUser
if (-not $environmentUser) { $environmentUser = 'RobloxEnv' }
$envTenant = Join-Path $settings.environmentProfile 'AppData\Local\Temp'
try { New-Item -ItemType Directory -Force -Path $envTenant | Out-Null } catch { }
$marker = 'ROBLOXVPN-LEAK-PROBE-' + [guid]::NewGuid().ToString('N').ToUpperInvariant()
Log ("Report dir: {0}" -f $out)
Log ("Unique HTTP probe marker: {0}" -f $marker)

function Invoke-CliJson([string[]]$Arguments) {
    $output = & $CliExe @Arguments 2>&1
    $text = ($output -join "`n")
    try { return ($text | ConvertFrom-Json) }
    catch { return [pscustomobject]@{ ok = $false; message = $text; status = $null } }
}

function Get-GuardStatus {
    $r = Invoke-CliJson @('guard-status')
    if ($r -and $r.status) { return $r.status }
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

function Get-WfpFilterCount {
    $n = (& $CliExe wfp-count 2>$null | Select-Object -Last 1)
    if ("$n" -match '^\d+$') { return [int]$n }
    return -1
}

function Test-IcmpEchoRules {
    $rules = @(Get-NetFirewallRule -ErrorAction SilentlyContinue |
        Where-Object {
            $_.DisplayName -like 'RobloxVPN - Block ICMP*' -and $_.Enabled -eq 'True' -and
            $_.Direction -eq 'Outbound'
        })
    return ($rules.Count -ge 2)
}

function Start-OwnerSession([int]$MaxSeconds) {
    $p = Start-Process -FilePath $CliExe -ArgumentList @('session', '--app', 'none', '--max-seconds', $MaxSeconds, '--quiet') `
        -PassThru -WindowStyle Hidden
    $script:Owners.Add($p)
    return $p
}

function Stop-OwnerSession($Process) {
    if ($Process -and -not $Process.HasExited) {
        try { Stop-Process -Id $Process.Id -Force -ErrorAction SilentlyContinue } catch { }
        try { [void]$Process.WaitForExit(3000) } catch { }
    }
}

function Invoke-Env([string]$label, [string]$commandLine, [int]$timeoutSec = 25) {
    $tag = [guid]::NewGuid().ToString('N').Substring(0, 8)
    $file = Join-Path $envTenant ("noleak-$label-$tag.txt")
    try { Remove-Item -LiteralPath $file -Force -ErrorAction SilentlyContinue } catch { }
    $inner = $commandLine + " > `"$file`" 2>&1 & echo EXIT=!errorlevel! >> `"$file`""
    & $CliExe run-env 'C:\Windows\System32\cmd.exe' /d /v:on /c $inner *> $null
    Start-Sleep -Milliseconds 400
    $lines = @()
    if (Test-Path -LiteralPath $file) { $lines = @(Get-Content -LiteralPath $file -ErrorAction SilentlyContinue) }
    $exit = -1
    $exitLine = $lines | Where-Object { $_ -match '^EXIT=(-?\d+)' } | Select-Object -Last 1
    if ($exitLine -and $exitLine -match '^EXIT=(-?\d+)') { $exit = [int]$Matches[1] }
    try { Remove-Item -LiteralPath $file -Force -ErrorAction SilentlyContinue } catch { }
    $text = ($lines -join "`n")
    Log ("env[{0}] exit={1}: {2}" -f $label, $exit, $commandLine)
    if ($text) { Add-Content -Path $report -Value ("    " + $text.Replace("`r", "").Replace("`n", " | ")) -Encoding UTF8 }
    return [pscustomobject]@{ ExitCode = $exit; Output = $text }
}

function Get-HttpCode([string]$text) {
    if ($text -match 'HTTP:(\d{3})') { return [int]$Matches[1] }
    return 0
}

function Start-PktCapture([string]$name) {
    & pktmon.exe stop *> $null 2>&1
    & pktmon.exe filter remove *> $null 2>&1
    $etl = Join-Path $out ($name + '.etl')
    if (Test-Path -LiteralPath $etl) { Remove-Item -LiteralPath $etl -Force }

    # Capture only physical NICs — NOT the WireGuard Wintun adapter. pktmon's "nics"
    # selector includes Wintun, where the traffic is still plaintext before encryption;
    # capturing it would wrongly show the probe marker even though the wire traffic is
    # encrypted inside WireGuard.
    $ids = @()
    $list = & pktmon.exe list 2>&1
    foreach ($line in $list) {
        if ("$line" -match '^\s*(\d+)\s+(?:[0-9A-Fa-f]{2}[-:]){5}[0-9A-Fa-f]{2}\s+(.+)$') {
            $id = $Matches[1]
            $nicName = $Matches[2].Trim()
            if ($nicName -notmatch '(?i)Wintun|WireGuard|RobloxVPN|TAP-Windows|Loopback') { $ids += $id }
        }
    }
    if ($ids.Count -eq 0) {
        Log 'pktmon list did not return any non-tunnel NIC components; refusing to capture all NICs.'
        return $null
    }
    $components = $ids -join ','
    $text = (& pktmon.exe start --capture --comp $components --pkt-size 0 --file-name $etl --file-size 128 2>&1) -join "`n"
    if ($LASTEXITCODE -ne 0) {
        Log ("pktmon start failed: " + $text)
        return $null
    }
    Log ("packet capture started: {0} (NIC components {1}) -> {2}" -f $name, $components, $etl)
    return $etl
}

function Stop-PktCapture([string]$name) {
    & pktmon.exe stop *> $null 2>&1
    Start-Sleep -Milliseconds 800
    $etl = Join-Path $out ($name + '.etl')
    $pcap = Join-Path $out ($name + '.pcapng')
    $txt = Join-Path $out ($name + '.txt')
    & pktmon.exe etl2pcap $etl --out $pcap *> $null 2>&1
    & pktmon.exe etl2txt $etl --out $txt --hex *> $null 2>&1
    $ok = (Test-Path -LiteralPath $pcap) -and (Test-Path -LiteralPath $txt)
    Log ("packet capture stopped: {0}; pcapng={1}; text={2}" -f $name, (Test-Path -LiteralPath $pcap), (Test-Path -LiteralPath $txt))
    return [pscustomobject]@{ Ok = $ok; Pcap = $pcap; Text = $txt; Name = $name }
}

function Test-CaptureContainsMarker($capture, [string]$needle) {
    if (-not $capture -or -not (Test-Path -LiteralPath $capture.Text)) { return $null }
    $content = [IO.File]::ReadAllText($capture.Text)
    if ($content.IndexOf($needle, [StringComparison]::Ordinal) -ge 0) { return $true }
    $hex = -join ($needle.ToCharArray() | ForEach-Object { ([int]$_).ToString('x2') })
    $compact = ($content.ToLowerInvariant() -replace '[^0-9a-f]', '')
    return ($compact.IndexOf($hex, [StringComparison]::Ordinal) -ge 0)
}

function Assert-NoMarkerInCapture($capture, [string]$label) {
    if (-not $capture -or -not $capture.Ok) {
        Check $false ($label + ': packet capture conversion must succeed for proof')
        return
    }
    $leak = Test-CaptureContainsMarker $capture $marker
    if ($leak -eq $null) { Check $false ($label + ': capture text evidence missing') }
    else { Check (-not $leak) ($label + ': plaintext probe marker absent from physical NIC capture') }
}

function Dump-ActivationDiagnostics([string]$label) {
    Log ("{0}: guard did not become Active; dumping diagnostics" -f $label)
    try {
        $status = (& $CliExe guard-status 2>&1) -join "`n"
        Add-Content -Path $report -Value ("--- guard-status ($label) ---`n" + $status) -Encoding UTF8
    }
    catch { Log ("{0}: could not read guard-status: {1}" -f $label, $_.Exception.Message) }
    try {
        $log = @(Get-Content -LiteralPath 'C:\ProgramData\RobloxVPN\logs\app.log' -Tail 60 -ErrorAction SilentlyContinue)
        Add-Content -Path $report -Value ("--- app.log tail ($label) ---`n" + ($log -join "`n")) -Encoding UTF8
    }
    catch { Log ("{0}: could not read app.log: {1}" -f $label, $_.Exception.Message) }
}

function Get-HostHttpsCode {
    $code = (& curl.exe -4 -s -o NUL -w '%{http_code}' --max-time 12 https://www.cloudflare.com/cdn-cgi/trace 2>$null)
    return "$code"
}

function Wait-HostHttps([int]$TimeoutSeconds = 20) {
    $deadline = (Get-Date).AddSeconds($TimeoutSeconds)
    do {
        if ((Get-HostHttpsCode) -eq '200') { return $true }
        try { Clear-DnsClientCache -ErrorAction SilentlyContinue } catch { }
        Start-Sleep -Milliseconds 800
    } while ((Get-Date) -lt $deadline)
    return $false
}

function Test-DnsAnswered($result, [string]$hostName = 'example.com') {
    if (-not $result) { return $false }
    # nslookup exits 0 even on timeout, and always prints "Address:" for the SERVER address.
    # A real answer contains a "Name: example.com" record; absence of it means no answer.
    return ($result.Output -match ('(?im)^\s*Name:\s+' + [regex]::Escape($hostName) + '\b'))
}

$owner = $null
try {
    Log '=== precondition: restore idle and record baseline ==='
    Get-Service -Name 'RobloxVpnGuard' -ErrorAction Stop | Out-Null
    & $CliExe disarm *> $null 2>&1
    $null = Wait-GuardPhase 'Idle' 20
    Start-Sleep -Seconds 2
    Check ((Get-WfpFilterCount) -eq 0) 'idle baseline: 0 WFP filters'
    Check (-not (Test-IcmpEchoRules)) 'idle baseline: no RobloxVPN ICMP echo rules'
    Check ((Get-HostHttpsCode) -eq '200') 'idle baseline: host HTTPS works'

    # ---------------------------------------------------------------- Scenario A
    Log '=== A. active protected session (IPv4/IPv6/ICMP/DNS/host) ==='
    $capA = Start-PktCapture 'A-active'
    $owner = Start-OwnerSession $SessionSeconds
    $g = Wait-GuardPhase 'Active' 45
    Check ($g -ne $null) 'A: guard reached Active'
    if (-not $g) {
        Dump-ActivationDiagnostics 'A'
        throw 'A precondition failed: guard did not become Active; remaining enforcement scenarios cannot be proven. See report.txt diagnostics.'
    }
    if ($g) {
        Check ($g.filterCount -eq 18) ("A: 18 persistent WFP filters active (got {0})" -f $g.filterCount)
        Check (Test-IcmpEchoRules) 'A: ICMPv4/ICMPv6 echo block rules present'
        Check ((Get-HostHttpsCode) -eq '200') 'A: host IPv4 HTTPS works while active'

        $v6Host = (& curl.exe -6 -s -o NUL -w '%{http_code}' --max-time 12 https://www.cloudflare.com/cdn-cgi/trace 2>$null)
        Log ("A: host IPv6 HTTPS status={0}" -f $v6Host)

        $env4 = Invoke-Env 'A-http4' "C:\Windows\System32\curl.exe -4 -sS --max-time 10 -o NUL -w HTTP:%{http_code} http://example.com/?probe=$marker"
        Check ((Get-HttpCode $env4.Output) -ge 200) 'A: RobloxEnv IPv4 HTTP works through the VPN'

        if ("$v6Host" -eq '200') {
            $env6 = Invoke-Env 'A-http6' "C:\Windows\System32\curl.exe -6 -sS --max-time 10 --resolve example.com:80:[2606:4700:4700::1111] -o NUL -w HTTP:%{http_code} http://example.com/?probe=$marker"
            Check ((Get-HttpCode $env6.Output) -ge 200) 'A: RobloxEnv IPv6 HTTP works through the VPN'
        }
        else {
            Skip 'A: IPv6 checks (host has no working IPv6 path at the moment)'
        }

        & ping.exe -4 -n 1 -w 1500 1.1.1.1 *> $null
        Check ($LASTEXITCODE -ne 0) 'A: host ICMPv4 echo blocked while active'
        $envPing4 = Invoke-Env 'A-ping4' 'C:\Windows\System32\ping.exe -4 -n 2 -w 1000 1.1.1.1'
        Check ($envPing4.ExitCode -ne 0) 'A: RobloxEnv ICMPv4 echo blocked'

        if ("$v6Host" -eq '200') {
            & ping.exe -6 -n 1 -w 1500 2606:4700:4700::1111 *> $null
            Check ($LASTEXITCODE -ne 0) 'A: host ICMPv6 echo blocked while active'
            $envPing6 = Invoke-Env 'A-ping6' 'C:\Windows\System32\ping.exe -6 -n 2 -w 1000 2606:4700:4700::1111'
            Check ($envPing6.ExitCode -ne 0) 'A: RobloxEnv ICMPv6 echo blocked'
        }
    }
    $capA = Stop-PktCapture 'A-active'
    Assert-NoMarkerInCapture $capA 'A'
    if ($owner) { Stop-OwnerSession $owner; $owner = $null }

    # ---------------------------------------------------------------- Scenario B
    Log '=== B. VPN tunnel service stopped while active ==='
    $capB = Start-PktCapture 'B-tunnel-stop'
    $owner = Start-OwnerSession $SessionSeconds
    $g = Wait-GuardPhase 'Active' 45
    Check ($g -ne $null) 'B: guard Active before disconnect'
    if (-not $g) { Dump-ActivationDiagnostics 'B'; throw 'B precondition failed: guard did not become Active.' }
    Stop-Service -Name $tunnelService -Force -ErrorAction SilentlyContinue
    $idle = Wait-GuardPhase 'Idle' 25
    Check ($idle -ne $null) 'B: guard auto-disarmed after tunnel stop'
    $probeB = Invoke-Env 'B-direct' "C:\Windows\System32\curl.exe -4 -sS --max-time 6 -o NUL http://example.com/?probe=$marker"
    Check ($probeB.ExitCode -ne 0) 'B: RobloxEnv direct HTTP fails after tunnel stop'
    $dnsB = Invoke-Env 'B-dns' 'C:\Windows\System32\nslookup.exe example.com 1.1.1.1'
    Check (-not (Test-DnsAnswered $dnsB)) 'B: RobloxEnv DNS fails after tunnel stop'
    Start-Sleep -Seconds 2
    Check (Wait-HostHttps 20) 'B: host HTTPS is restored after teardown'
    Check ((Get-WfpFilterCount) -eq 0) 'B: WFP filters removed only after environment processes stopped'
    Check (-not (Test-IcmpEchoRules)) 'B: ICMP echo rules removed after teardown'
    if ($owner) { Stop-OwnerSession $owner; $owner = $null }
    $capB = Stop-PktCapture 'B-tunnel-stop'
    Assert-NoMarkerInCapture $capB 'B'

    # ---------------------------------------------------------------- Scenario C
    Log '=== C. guard crash persistence (failure restart disabled, tunnel stopped) ==='
    & cmd.exe /c 'sc.exe failure RobloxVpnGuard reset= 0 actions= ""' | Out-Null
    $script:FailureActionsChanged = $true
    $owner = Start-OwnerSession $SessionSeconds
    $g = Wait-GuardPhase 'Active' 45
    Check ($g -ne $null) 'C: guard Active before crash test'
    if (-not $g) { Dump-ActivationDiagnostics 'C'; throw 'C precondition failed: guard did not become Active.' }
    $capC = Start-PktCapture 'C-guard-crash'
    $guardProc = Get-Process -Name 'RobloxVpn.Guard' -ErrorAction SilentlyContinue | Select-Object -First 1
    if ($guardProc) {
        Stop-Process -Id $guardProc.Id -Force -ErrorAction Stop
        Start-Sleep -Milliseconds 400
        Stop-Service -Name $tunnelService -Force -ErrorAction SilentlyContinue
        Start-Sleep -Milliseconds 600
        Check ((Get-WfpFilterCount) -eq 18) 'C: 18 persistent WFP filters survive guard crash + tunnel stop'
        Check (Test-IcmpEchoRules) 'C: ICMP echo block rules survive guard crash'

        $probeC = Invoke-Env 'C-direct' "C:\Windows\System32\curl.exe -4 -sS --max-time 6 -o NUL http://example.com/?probe=$marker"
        Check ($probeC.ExitCode -ne 0) 'C: RobloxEnv direct HTTP still blocked while guard is dead'
        $dnsC = Invoke-Env 'C-dns' 'C:\Windows\System32\nslookup.exe example.com 1.1.1.1'
    Check (-not (Test-DnsAnswered $dnsC)) 'C: RobloxEnv DNS blocked while guard is dead (persistent DNS filters)'
        $ping4C = Invoke-Env 'C-ping4' 'C:\Windows\System32\ping.exe -4 -n 2 -w 1000 1.1.1.1'
        Check ($ping4C.ExitCode -ne 0) 'C: RobloxEnv ICMPv4 echo blocked while guard is dead'
        $ping6C = Invoke-Env 'C-ping6' 'C:\Windows\System32\ping.exe -6 -n 2 -w 1000 2606:4700:4700::1111'
        Check ($ping6C.ExitCode -ne 0) 'C: RobloxEnv ICMPv6 echo blocked while guard is dead'
    }
    else { Check $false 'C: could not find guard process' }
    $capC = Stop-PktCapture 'C-guard-crash'
    Assert-NoMarkerInCapture $capC 'C'

    Log 'C: restore guard service and verify recovery'
    & cmd.exe /c 'sc.exe failure RobloxVpnGuard reset= 86400 actions= restart/1000/restart/5000/restart/15000' | Out-Null
    $script:FailureActionsChanged = $false
    Start-Service -Name 'RobloxVpnGuard' -ErrorAction SilentlyContinue
    $idle = Wait-GuardPhase 'Idle' 30
    Check ($idle -ne $null) 'C: guard restarted and returned to Idle after crash recovery'
    if ($owner) { Stop-OwnerSession $owner; $owner = $null }
    Start-Sleep -Seconds 2
    Check ((Get-WfpFilterCount) -eq 0) 'C: recovery removed WFP filters after environment was emptied'
    Check (-not (Test-IcmpEchoRules)) 'C: recovery removed ICMP echo rules'
    Check (Wait-HostHttps 25) 'C: host HTTPS restored after recovery'

    # ---------------------------------------------------------------- Scenario D
    Log '=== D. WireGuard service process killed while active ==='
    $owner = Start-OwnerSession $SessionSeconds
    $g = Wait-GuardPhase 'Active' 45
    Check ($g -ne $null) 'D: guard Active before WireGuard kill'
    if (-not $g) { Dump-ActivationDiagnostics 'D'; throw 'D precondition failed: guard did not become Active.' }
    $wgSvc = Get-CimInstance Win32_Service -ErrorAction SilentlyContinue | Where-Object { $_.Name -eq $tunnelService } | Select-Object -First 1
    if ($wgSvc -and $wgSvc.ProcessId -gt 0) {
        Stop-Process -Id $wgSvc.ProcessId -Force -ErrorAction SilentlyContinue
        $idle = Wait-GuardPhase 'Idle' 25
        Check ($idle -ne $null) 'D: guard auto-disarmed after WireGuard process death'
        $probeD = Invoke-Env 'D-direct' "C:\Windows\System32\curl.exe -4 -sS --max-time 6 -o NUL http://example.com/?probe=$marker"
        Check ($probeD.ExitCode -ne 0) 'D: RobloxEnv direct HTTP fails after WireGuard process death'
        Start-Sleep -Seconds 2
        Check (Wait-HostHttps 15) 'D: host HTTPS restored after WireGuard process death'
    }
    else { Skip 'D: WireGuard service process id not available' }
    if ($owner) { Stop-OwnerSession $owner; $owner = $null }

    # ---------------------------------------------------------------- Scenario E
    Log '=== E. launch before VPN readiness (tunnel service disabled) ==='
    & $CliExe disarm *> $null 2>&1
    $null = Wait-GuardPhase 'Idle' 20
    $origStartMode = (Get-CimInstance Win32_Service -ErrorAction SilentlyContinue | Where-Object { $_.Name -eq $tunnelService } | Select-Object -First 1).StartMode
    try {
        Set-Service -Name $tunnelService -StartupType Disabled -ErrorAction Stop
        $before = @(Get-CimInstance Win32_Process -Filter "Name='RobloxPlayerBeta.exe'" -ErrorAction SilentlyContinue |
            Where-Object { $_.Name -eq 'RobloxPlayerBeta.exe' }).Count
        $launchProc = Start-Process -FilePath $CliExe -ArgumentList @('session', '--app', 'roblox', '--max-seconds', '25', '--quiet') -PassThru -WindowStyle Hidden
        $script:Owners.Add($launchProc)
        Start-Sleep -Seconds 15
        $after = @(Get-CimInstance Win32_Process -Filter "Name='RobloxPlayerBeta.exe'" -ErrorAction SilentlyContinue |
            Where-Object { $_.Name -eq 'RobloxPlayerBeta.exe' }).Count
        Check ($after -eq $before) 'E: no RobloxPlayerBeta process was created when VPN could not start'
        if (-not $launchProc.HasExited) { Stop-OwnerSession $launchProc }
        $g = Get-GuardStatus
        Check ($g -and $g.phase -eq 'Idle') 'E: guard stayed Idle when VPN readiness failed'
    }
    finally {
        try { Set-Service -Name $tunnelService -StartupType Manual -ErrorAction SilentlyContinue } catch { }
    }

    # ---------------------------------------------------------------- ProgramData/ACL unit tests
    if ($SecurityTestsExe -and (Test-Path -LiteralPath $SecurityTestsExe)) {
        Log '=== ProgramData / ACL / Ed25519 security unit tests (elevated) ==='
        & $SecurityTestsExe 2>&1 | Tee-Object -FilePath (Join-Path $out 'security-tests.txt') | ForEach-Object { Log $_ }
        Check ($LASTEXITCODE -eq 0) 'security unit tests (incl. elevated pre-created directory ACL/junction test)'
    }
    else {
        Skip 'security unit tests exe not provided (pass -SecurityTestsExe <path>)'
    }

    Log ("RESULT: {0} ({1} checks, {2} failures, {3} skips)" -f $(if ($script:Failures -eq 0) { 'PASS' } else { 'FAIL' }), $script:Checks, $script:Failures, $script:Skips)
}
catch {
    Log ('ERROR: ' + $_.Exception.Message)
    Log ("RESULT: FAIL (aborted; {0} checks, {1} failures)" -f $script:Checks, $script:Failures)
    exit 1
}
finally {
    try { & pktmon.exe stop *> $null 2>&1 } catch { }
    foreach ($p in $script:Owners) { Stop-OwnerSession $p }
    if ($script:FailureActionsChanged) {
        & cmd.exe /c 'sc.exe failure RobloxVpnGuard reset= 86400 actions= restart/1000/restart/5000/restart/15000' | Out-Null
    }
    try {
        $svc = Get-Service -Name $tunnelService -ErrorAction SilentlyContinue
        if ($svc -and $svc.StartType -eq 'Disabled') { Set-Service -Name $tunnelService -StartupType Manual -ErrorAction SilentlyContinue }
    } catch { }
    try { & $CliExe disarm *> $null 2>&1 } catch { }
    try {
        $guard = Get-Service -Name 'RobloxVpnGuard' -ErrorAction SilentlyContinue
        if ($guard -and $guard.Status -ne 'Running') { Start-Service -Name 'RobloxVpnGuard' -ErrorAction SilentlyContinue }
    } catch { }
    Start-Sleep -Seconds 3
    try { & $CliExe disarm *> $null 2>&1 } catch { }
    Log ('Evidence directory: ' + $out)
    if ($script:Failures -gt 0) { exit 1 }
}
exit 0
