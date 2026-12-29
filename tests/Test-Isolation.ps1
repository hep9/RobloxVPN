#Requires -RunAsAdministrator
<#
.SYNOPSIS
    Acceptance tests for the per-account isolation and its self-healing lifecycle.

.DESCRIPTION
    Exercises the real guard service, real WireGuard tunnel and real WFP filters:
      * idle baseline (host allowed, tunnel/isolation off);
      * protected session (host online+LAN, RobloxEnv egress through the VPN);
      * normal stop;
      * session owner killed;
      * tunnel service stopped;
      * tunnel adapter disabled;
      * guard service stopped;
      * guard process crashed (SCM restart + startup recovery);
      * launcher opened without starting a tunnel (host must stay online).

    The script records every check in the report file and always restores an idle,
    host-safe state in finally. It never modifies Windows Firewall profile defaults.
#>
[CmdletBinding()]
param(
    [string]$SettingsPath = 'C:\ProgramData\RobloxVPN\config\settings.json',
    [string]$ReportPath = 'C:\ProgramData\RobloxVPN\reports\isolation-lifecycle-test.log',
    [string]$CliExe = 'C:\Program Files\RobloxVPN\Cli\RobloxVpn.Cli.exe',
    [string]$LauncherExe = 'C:\Program Files\RobloxVPN\Launcher\RobloxVpn.Launcher.exe',
    [string]$Gateway = '',
    [int]$SessionSeconds = 120
)

if (-not $Gateway) {
    # Auto-detect the physical LAN gateway (ignore the RobloxVPN tunnel adapter).
    $Gateway = (Get-NetIPConfiguration -ErrorAction SilentlyContinue |
        Where-Object { $_.IPv4DefaultGateway -and $_.InterfaceAlias -notmatch 'RobloxVPN' } |
        ForEach-Object { $_.IPv4DefaultGateway.NextHop } | Select-Object -First 1)
    if (-not $Gateway) { $Gateway = '192.168.1.1' }
}

$ErrorActionPreference = 'Continue'
New-Item -ItemType Directory -Force -Path (Split-Path -Parent $ReportPath) | Out-Null
Set-Content -Path $ReportPath -Value '' -Encoding UTF8

$script:CheckCount = 0
$script:FailureCount = 0
$script:Owners = New-Object System.Collections.Generic.List[System.Diagnostics.Process]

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

$settings = Get-Content -LiteralPath $SettingsPath -Raw -Encoding UTF8 | ConvertFrom-Json
$tunnelService = [string]$settings.tunnelService
if (-not $tunnelService) { $tunnelService = 'WireGuardTunnel$RobloxVPN' }
$tunnelInterface = [string]$settings.tunnelInterface
if (-not $tunnelInterface) { $tunnelInterface = 'RobloxVPN' }
$environmentUser = [string]$settings.environmentUser
$forbidden = @($settings.forbiddenEgressCountries)
$envTenant = Join-Path $settings.environmentProfile 'AppData\Local\Temp'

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

function Wait-OwnerExit($Process, [int]$TimeoutSeconds = 15) {
    if (-not $Process) { return $true }
    try { return $Process.WaitForExit($TimeoutSeconds * 1000) } catch { return $false }
}

function Test-IcmpEchoRulesPresent {
    $rules = @(Get-NetFirewallRule -ErrorAction SilentlyContinue |
        Where-Object {
            $_.DisplayName -like 'RobloxVPN - Block ICMP*' -and $_.Enabled -eq 'True' -and
            $_.Direction -eq 'Outbound'
        })
    Log ("ICMP echo block rules present: {0}" -f $rules.Count)
    return ($rules.Count -ge 2)
}

function Test-HostConnectivity([string]$label, [switch]$ExpectIcmpBlocked) {
    & ping.exe -n 1 -w 1500 $Gateway > $null 2>&1
    $gwOk = ($LASTEXITCODE -eq 0)
    & ping.exe -n 1 -w 1500 8.8.8.8 > $null 2>&1
    $inetOk = ($LASTEXITCODE -eq 0)
    $dns = @(Resolve-DnsName 'www.cloudflare.com' -Type A -QuickTimeout -ErrorAction SilentlyContinue |
        Where-Object { $_.IPAddress })
    $dnsOk = $dns.Count -gt 0
    $https = (& curl.exe -4 -s -o NUL -w '%{http_code}' --max-time 12 https://www.cloudflare.com/cdn-cgi/trace 2>$null)
    $httpsOk = ($https -eq '200')

    $lanIp = $null
    try {
        $lanIp = (Get-NetIPConfiguration -ErrorAction SilentlyContinue |
            Where-Object { $_.IPv4DefaultGateway -and $_.InterfaceAlias -notmatch 'RobloxVPN' } |
            ForEach-Object { $_.IPv4Address.IPAddress } | Select-Object -First 1)
    } catch { }
    $lanOk = $true
    if ($lanIp) {
        $listener = $null
        try {
            $listener = [System.Net.Sockets.TcpListener]::new([System.Net.IPAddress]::Any, 18124)
            $listener.Start()
            $client = [System.Net.Sockets.TcpClient]::new()
            $iar = $client.BeginConnect($lanIp, 18124, $null, $null)
            $lanOk = $iar.AsyncWaitHandle.WaitOne(2000)
            if ($lanOk) { $client.EndConnect($iar) }
            $client.Close()
        }
        catch { $lanOk = $false }
        finally { try { if ($listener) { $listener.Stop() } } catch { } }
    }

    Log ("{0}: gateway_ping={1} internet_ping={2} expect_icmp_blocked={3} dns={4} https={5} (HTTP {6}) lan_http={7} (ip {8})" -f
        $label, $gwOk, $inetOk, [bool]$ExpectIcmpBlocked, $dnsOk, $httpsOk, $https, $lanOk, $lanIp)
    $pingOk = if ($ExpectIcmpBlocked) { (-not $gwOk) -and (-not $inetOk) } else { $gwOk -and $inetOk }
    return ($pingOk -and $dnsOk -and $httpsOk -and $lanOk)
}

function Test-EnvEgress([string]$label) {
    $envFile = Join-Path $envTenant 'isolation_env_egress.txt'
    & cmd.exe /c "del /f /q `"$envFile`"" > $null 2>&1
    $command = "C:\Windows\System32\curl.exe -4 -s --max-time 10 https://www.cloudflare.com/cdn-cgi/trace > `"$envFile`" 2>&1 & echo EXIT=!errorlevel! >> `"$envFile`""
    & $CliExe run-env 'C:\Windows\System32\cmd.exe' /d /v:on /c $command > $null 2>&1
    Start-Sleep -Milliseconds 300
    $lines = @()
    if (Test-Path -LiteralPath $envFile) { $lines = @(Get-Content -LiteralPath $envFile) }
    $exitLine = ($lines | Where-Object { $_ -match '^EXIT=' } | Select-Object -First 1)
    $curlExit = if ($exitLine -and $exitLine -match '^EXIT=(-?\d+)') { [int]$Matches[1] } else { -1 }
    $locLine = ($lines | Where-Object { $_ -match '^loc=' } | Select-Object -First 1)
    $loc = if ($locLine -and $locLine -match '^loc=(\w+)') { $Matches[1].ToUpperInvariant() } else { '' }
    $blocked = $forbidden | Where-Object { $_ -ieq $loc }
    $ok = ($curlExit -eq 0) -and $loc -and (-not $blocked)
    Log ("{0}: env curl exit={1} loc={2} allowed={3}" -f $label, $curlExit, $loc, $ok)
    return $ok
}

function Test-EnvLoopback([string]$label) {
    # Roblox needs local loopback IPC; the WFP account filters must permit loopback only.
    # Both the listener and the client run as RobloxEnv inside its own isolated session.
    $envFile = Join-Path $envTenant 'isolation_env_loopback.txt'
    & cmd.exe /c "del /f /q `"$envFile`"" > $null 2>&1
    $probe = @'
$ErrorActionPreference = 'Stop'
$out = Join-Path $env:TEMP 'isolation_env_loopback.txt'
$result = 'FAIL'
$listener = $null
try {
    $listener = [System.Net.Sockets.TcpListener]::new([System.Net.IPAddress]::Loopback, 18123)
    $listener.Start()
    $client = [System.Net.Sockets.TcpClient]::new()
    $iar = $client.BeginConnect([System.Net.IPAddress]::Loopback, 18123, $null, $null)
    $connected = $iar.AsyncWaitHandle.WaitOne(3000)
    if ($connected) { $client.EndConnect($iar); $result = 'OK' }
    $client.Close()
} catch {
    $result = 'FAIL:' + $_.Exception.Message
} finally {
    if ($listener) { try { $listener.Stop() } catch { } }
}
$result | Set-Content -LiteralPath $out -Encoding UTF8
'@
    $probePath = 'C:\Users\Public\robloxvpn_loopback_test.ps1'
    Set-Content -Path $probePath -Value $probe -Encoding UTF8
    & $CliExe run-env 'C:\Windows\System32\WindowsPowerShell\v1.0\powershell.exe' `
        -NoProfile -ExecutionPolicy Bypass -File $probePath > $null 2>&1
    Start-Sleep -Milliseconds 300
    $result = ''
    if (Test-Path -LiteralPath $envFile) {
        $result = (Get-Content -LiteralPath $envFile -Raw).Trim()
    }
    Remove-Item -LiteralPath $probePath -Force -ErrorAction SilentlyContinue
    $ok = ($result -eq 'OK')
    Log ("{0}: env loopback connect={1} ({2})" -f $label, $ok, $result)
    return $ok
}

function Get-WfpArtifactCount {
    $tmp = Join-Path $env:TEMP ('wfp_isolation_' + [guid]::NewGuid().ToString('N') + '.xml')
    try {
        & netsh.exe wfp show state "file=$tmp" > $null 2>&1
        if (Test-Path -LiteralPath $tmp) {
            return @(Select-String -Path $tmp -Pattern 'RobloxVPN Isolation' -SimpleMatch -ErrorAction SilentlyContinue).Count
        }
    }
    catch { }
    finally { try { Remove-Item -LiteralPath $tmp -Force -ErrorAction SilentlyContinue } catch { } }
    return -1
}

function Test-HostFirewallUntouched([string]$label) {
    $profiles = (Get-NetFirewallProfile | ForEach-Object { "$($_.Name)=$($_.DefaultOutboundAction)" }) -join ','
    $groupRules = @(Get-NetFirewallRule -Group 'RobloxVPN' -ErrorAction SilentlyContinue)
    $dnsRule = Get-NetFirewallRule -PolicyStore PersistentStore -Name 'CoreNet-DNS-Out-UDP' -ErrorAction SilentlyContinue
    $legacyState = Test-Path -LiteralPath 'C:\ProgramData\RobloxVPN\state\firewall-state.json'
    $ok = ($profiles -eq 'Domain=Allow,Private=Allow,Public=Allow') -and ($groupRules.Count -eq 0) -and
          ($dnsRule -and $dnsRule.Enabled -eq 'True') -and (-not $legacyState)
    Log ("{0}: profiles={1} groupRules={2} CoreNet-DNS-Out-UDP={3} legacyState={4}" -f
        $label, $profiles, $groupRules.Count, $(if ($dnsRule) { $dnsRule.Enabled } else { 'missing' }), $legacyState)
    return $ok
}

function Test-CleanIdle([string]$label, [switch]$CheckWfp) {
    $g = Get-GuardStatus
    $tunnel = (Get-Service -Name $tunnelService -ErrorAction SilentlyContinue).Status
    $accountEnabled = (Get-LocalUser -Name $environmentUser -ErrorAction SilentlyContinue).Enabled
    $adapter = Get-NetAdapter -Name $tunnelInterface -ErrorAction SilentlyContinue
    $status = Invoke-CliJson @('status')
    $hostOk = Test-HostConnectivity ("{0}-host" -f $label)
    $firewallOk = Test-HostFirewallUntouched ("{0}-firewall" -f $label)

    Check ($g -and $g.phase -eq 'Idle') ("{0}: guard phase Idle" -f $label)
    Check ($tunnel -eq 'Stopped') ("{0}: tunnel service Stopped" -f $label)
    Check (-not $accountEnabled) ("{0}: environment account disabled" -f $label)
    Check (-not $adapter -or $adapter.Status -ne 'Up') ("{0}: tunnel adapter not Up" -f $label)
    Check ($status -and $status.environmentProcessCount -eq 0) ("{0}: no environment processes" -f $label)
    Check ($status -and -not $status.killSwitchArmed) ("{0}: isolation not armed" -f $label)
    Check $hostOk ("{0}: host internet and LAN work" -f $label)
    Check $firewallOk ("{0}: Windows Firewall profiles/DNS rules untouched" -f $label)
    if ($CheckWfp) {
        $artifacts = Get-WfpArtifactCount
        Check ($artifacts -eq 0) ("{0}: no RobloxVPN WFP artifacts (found {1})" -f $label, $artifacts)
    }
}

function Assert-Active([string]$label, $OwnerProcess) {
    $g = Wait-GuardPhase 'Active'
    if (-not $g) { throw ("{0}: guard did not become Active" -f $label) }
    Check ($g.isolationApplied) ("{0}: isolation applied" -f $label)
    Check ($g.filterCount -eq 18) ("{0}: 18 WFP filters active" -f $label)
    Check ($g.country -and ($forbidden -notcontains $g.country)) ("{0}: egress country outside forbidden list ({1})" -f $label, $g.country)
    Check ($g.ownerPid -eq $OwnerProcess.Id) ("{0}: session owner is the tracked process" -f $label)
    Check ($g.tunnelServiceRunning -and $g.adapterUp -and $g.tunnelUp) ("{0}: tunnel service, adapter and handshake are up" -f $label)
    Check ((Get-LocalUser -Name $environmentUser).Enabled) ("{0}: environment account enabled while active" -f $label)
    Check (Test-IcmpEchoRulesPresent) ("{0}: ICMPv4/ICMPv6 echo block rules active" -f $label)
    Check (Test-EnvEgress ("{0}-env" -f $label)) ("{0}: RobloxEnv egress works through VPN" -f $label)
    Check (Test-HostConnectivity ("{0}-host" -f $label) -ExpectIcmpBlocked) ("{0}: host DNS/HTTPS/LAN work while ICMP echo is blocked (fail-closed)" -f $label)
    return $g
}

$ownerForTest = $null
$launcherForTest = $null
$exitCode = 0

try {
    Log '=== install/guard precondition ==='
    $guardService = Get-Service -Name 'RobloxVpnGuard' -ErrorAction SilentlyContinue
    if (-not $guardService) { throw 'RobloxVpnGuard is not installed. Run scripts\Install-GuardService.ps1.' }
    if ($guardService.Status -ne 'Running') { Start-Service -Name 'RobloxVpnGuard' -ErrorAction Stop }
    & $CliExe disarm > $null 2>&1
    $idle = Wait-GuardPhase 'Idle' 20
    if (-not $idle) { throw 'Guard did not reach Idle at start.' }

    Log '=== 1. idle baseline ==='
    Test-CleanIdle 'idle-baseline' -CheckWfp

    Log '=== 2. protected session (normal operation) ==='
    $ownerForTest = Start-OwnerSession $SessionSeconds
    $null = Assert-Active 'normal-session' $ownerForTest
    Check (Test-EnvLoopback 'normal-session') 'normal-session: RobloxEnv loopback IPC works'

    Log '=== 3. normal stop (disarm) ==='
    $r = Invoke-CliJson @('disarm')
    Check ($r -and $r.ok) 'normal-stop: disarm accepted'
    $null = Wait-GuardPhase 'Idle' 20
    $null = Wait-OwnerExit $ownerForTest 15
    Test-CleanIdle 'after-normal-stop'

    Log '=== 4. session owner killed ==='
    $ownerForTest = Start-OwnerSession $SessionSeconds
    $null = Assert-Active 'owner-kill' $ownerForTest
    Stop-OwnerSession $ownerForTest
    $ownerForTest = $null
    $idle = Wait-GuardPhase 'Idle' 20
    Check ($idle -ne $null) 'owner-kill: guard auto-disarmed after owner died'
    Test-CleanIdle 'after-owner-kill'

    Log '=== 5. tunnel service stopped while active ==='
    $ownerForTest = Start-OwnerSession $SessionSeconds
    $null = Assert-Active 'tunnel-down' $ownerForTest
    Stop-Service -Name $tunnelService -Force -ErrorAction Stop
    $idle = Wait-GuardPhase 'Idle' 20
    Check ($idle -ne $null) 'tunnel-down: guard auto-disarmed'
    $null = Wait-OwnerExit $ownerForTest 15
    $ownerForTest = $null
    Test-CleanIdle 'after-tunnel-down'

    Log '=== 6. tunnel adapter disabled while active ==='
    $ownerForTest = Start-OwnerSession $SessionSeconds
    $null = Assert-Active 'adapter-down' $ownerForTest
    Disable-NetAdapter -Name $tunnelInterface -Confirm:$false -ErrorAction Stop
    $idle = Wait-GuardPhase 'Idle' 25
    Check ($idle -ne $null) 'adapter-down: guard auto-disarmed'
    $null = Wait-OwnerExit $ownerForTest 15
    $ownerForTest = $null
    Test-CleanIdle 'after-adapter-down'

    Log '=== 7. guard service stopped while active ==='
    $ownerForTest = Start-OwnerSession $SessionSeconds
    $null = Assert-Active 'service-stop' $ownerForTest
    Stop-Service -Name 'RobloxVpnGuard' -Force -ErrorAction Stop
    $deadline = (Get-Date).AddSeconds(20)
    do { Start-Sleep -Milliseconds 300 } while ((Get-Service 'RobloxVpnGuard').Status -ne 'Stopped' -and (Get-Date) -lt $deadline)
    $guardStopped = ((Get-Service 'RobloxVpnGuard').Status -eq 'Stopped')
    Check $guardStopped 'service-stop: guard service stopped'
    Check ((Get-Service $tunnelService).Status -eq 'Stopped') 'service-stop: tunnel stopped'
    Check (-not (Get-LocalUser -Name $environmentUser).Enabled) 'service-stop: environment account disabled'
    Check (Test-HostConnectivity 'guard-service-stopped-host') 'service-stop: host internet/LAN still work'
    $artifacts = Get-WfpArtifactCount
    Check ($artifacts -eq 0) ("service-stop: no WFP artifacts (found {0})" -f $artifacts)
    Stop-OwnerSession $ownerForTest
    $ownerForTest = $null
    Start-Service -Name 'RobloxVpnGuard' -ErrorAction Stop
    $null = Wait-GuardPhase 'Idle' 20
    Test-CleanIdle 'after-service-stop'

    Log '=== 8. guard process killed (SCM restart + startup recovery) ==='
    $ownerForTest = Start-OwnerSession $SessionSeconds
    $null = Assert-Active 'guard-crash' $ownerForTest
    $guardProc = Get-Process -Name 'RobloxVpn.Guard' -ErrorAction SilentlyContinue | Select-Object -First 1
    if (-not $guardProc) { throw 'Could not find the guard process.' }
    Stop-Process -Id $guardProc.Id -Force -ErrorAction Stop
    Start-Sleep -Milliseconds 300
    $filtersAfterCrash = Get-WfpArtifactCount
    Check ($filtersAfterCrash -eq 18) ("guard-crash: persistent WFP filters survive guard death (found {0})" -f $filtersAfterCrash)
    Check (Test-IcmpEchoRulesPresent) 'guard-crash: ICMP echo rules survive guard death'
    $deadline = (Get-Date).AddSeconds(30)
    $restarted = $false
    do {
        Start-Sleep -Milliseconds 400
        $svc = Get-Service -Name 'RobloxVpnGuard' -ErrorAction SilentlyContinue
        if ($svc -and $svc.Status -eq 'Running' -and (Get-Process -Name 'RobloxVpn.Guard' -ErrorAction SilentlyContinue)) { $restarted = $true; break }
    } while ((Get-Date) -lt $deadline)
    Check $restarted 'guard-crash: SCM restarted the guard service'
    $idle = Wait-GuardPhase 'Idle' 20
    Check ($idle -ne $null) 'guard-crash: startup recovery returned to Idle'
    $logTail = (Get-Content -Path 'C:\ProgramData\RobloxVPN\logs\app.log' -Tail 80 -ErrorAction SilentlyContinue) -join "`n"
    Check ($logTail -match 'startup recovery completed') 'guard-crash: startup recovery was logged'
    Check (Test-HostConnectivity 'guard-crash-after-recovery-host') 'guard-crash: host internet/LAN/DNS restored after guard recovery'
    Stop-OwnerSession $ownerForTest
    $ownerForTest = $null
    Test-CleanIdle 'after-guard-crash'

    Log '=== 9. launcher opened without a tunnel ==='
    $launcherForTest = Start-Process -FilePath $LauncherExe -PassThru
    Start-Sleep -Seconds 8
    Check (-not $launcherForTest.HasExited) 'launcher: process is alive'
    Check (Test-HostConnectivity 'launcher-idle-host') 'launcher: host internet/LAN work without a tunnel'
    $g = Get-GuardStatus
    Check ($g -and $g.phase -eq 'Idle' -and -not $g.isolationApplied) 'launcher: guard stays Idle'
    $artifacts = Get-WfpArtifactCount
    Check ($artifacts -eq 0) ("launcher: no WFP artifacts (found {0})" -f $artifacts)
    try { [void]$launcherForTest.CloseMainWindow() } catch { }
    if (-not $launcherForTest.WaitForExit(5000)) {
        try { Stop-Process -Id $launcherForTest.Id -Force -ErrorAction SilentlyContinue } catch { }
    }
    $launcherForTest = $null
    Check (Test-HostConnectivity 'launcher-closed-host') 'launcher: host internet/LAN work after close'

    Log '=== final state ==='
    Test-CleanIdle 'final' -CheckWfp
    Log ("RESULT: {0} ({1} checks, {2} failures)" -f $(if ($script:FailureCount -eq 0) { 'PASS' } else { 'FAIL' }), $script:CheckCount, $script:FailureCount)
}
catch {
    $exitCode = 1
    Log ('ERROR: ' + $_.Exception.Message)
    Log ("RESULT: FAIL (aborted; {0} checks, {1} failures)" -f $script:CheckCount, $script:FailureCount)
}
finally {
    Log '=== cleanup ==='
    foreach ($p in $script:Owners) { Stop-OwnerSession $p }
    if ($launcherForTest -and -not $launcherForTest.HasExited) {
        try { Stop-Process -Id $launcherForTest.Id -Force -ErrorAction SilentlyContinue } catch { }
    }
    try { & $CliExe disarm > $null 2>&1 } catch { }
    if ((Get-Service -Name 'RobloxVpnGuard' -ErrorAction SilentlyContinue) -and
        (Get-Service -Name 'RobloxVpnGuard').Status -ne 'Running') {
        try { Start-Service -Name 'RobloxVpnGuard' -ErrorAction SilentlyContinue } catch { }
    }
    Start-Sleep -Seconds 2
    Log ("cleanup: guard={0} tunnel={1} env_account_enabled={2}" -f
        ((Get-Service -Name 'RobloxVpnGuard' -ErrorAction SilentlyContinue).Status),
        ((Get-Service -Name $tunnelService -ErrorAction SilentlyContinue).Status),
        ((Get-LocalUser -Name $environmentUser -ErrorAction SilentlyContinue).Enabled))
    Log '=== DONE ==='
}
exit $exitCode
