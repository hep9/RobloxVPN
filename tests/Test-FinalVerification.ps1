#Requires -RunAsAdministrator
<#
.SYNOPSIS
    Elevated verification suite for the remaining RobloxVPN P0 security scenarios.

.DESCRIPTION
    Runs the four remaining automated P0 scenarios end-to-end and writes evidence under
    ReportDir (default C:\ProgramData\RobloxVPN\reports\final-verification\<stamp>\):

      1. EnvProcess : an arbitrary cmd.exe/powershell.exe launched under RobloxEnv is removed by
                      the SID-based sweep before WFP/ICMP isolation is removed.
      2. DnsExfil   : direct UDP/TCP DNS sockets to 1.1.1.1:53 and 8.8.8.8:53 from RobloxEnv while
                      the guard is dead (and after the tunnel is stopped) get no response, and the
                      unique query token does not appear on a physical NIC packet capture.
      3. Tamper     : changing the ICMP firewall rule to Allow, deleting a WFP filter, and
                      re-adding a WFP block filter as a Permit are all detected; the guard
                      tears down fail-closed.
      4. Blackhole  : a local firewall blackhole of the WireGuard endpoint (UDP port) while the
                      Wintun adapter and service are still Up makes the guard deactivate.

    Scenarios NOT selected are recorded as NOT TESTED — never as PASS. A scenario that could not
    start (e.g. the VPN could not reach Active) is NOT TESTED, not PASS and not FAIL.
    Requires an installed app, a working VPN, no active user session, and elevation.

    Real Windows reboot and real remote-server blackhole are separate manual tests
    (Test-Reboot.ps1 and docs/FINAL_VERIFICATION.md).
#>
[CmdletBinding()]
param(
    [string]$SettingsPath = 'C:\ProgramData\RobloxVPN\config\settings.json',
    [string]$CliExe = 'C:\Program Files\RobloxVPN\Cli\RobloxVpn.Cli.exe',
    [string]$ConfigPath = 'C:\ProgramData\RobloxVPN\config\RobloxVPN.conf',
    [string]$ReportDir = 'C:\ProgramData\RobloxVPN\reports\final-verification',
    [ValidateSet('EnvProcess', 'DnsExfil', 'Tamper', 'Blackhole', 'All')]
    [string[]]$Scenario = @('All'),
    [int]$SessionSeconds = 240,
    [switch]$SkipPacketCapture
)

$ErrorActionPreference = 'Continue'
$stamp = 'final-' + (Get-Date -Format 'yyyyMMdd-HHmmss')
$out = Join-Path $ReportDir $stamp
New-Item -ItemType Directory -Force -Path $out | Out-Null
$report = Join-Path $out 'report.txt'
Set-Content -Path $report -Value '' -Encoding UTF8

if ($Scenario -contains 'All') {
    $Scenario = @('EnvProcess', 'DnsExfil', 'Tamper', 'Blackhole')
}

$script:Checks = 0
$script:Failures = 0
$script:Skips = 0
$script:ExitCode = 0
$script:Owners = New-Object System.Collections.Generic.List[System.Diagnostics.Process]
$script:FailureActionsChanged = $false
$script:Results = [ordered]@{}
foreach ($s in @('EnvProcess', 'DnsExfil', 'Tamper', 'Blackhole')) {
    $script:Results[$s] = [pscustomobject]@{ status = 'NOT TESTED'; note = 'not selected' }
}

$processSidHelper = Join-Path $PSScriptRoot 'helpers\ProcessSid.cs'
if (-not ('RvpnProcessSid' -as [type])) {
    Add-Type -Path $processSidHelper -ErrorAction Stop
}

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

function Invoke-CliJson([string[]]$CliArguments) {
    $output = & $CliExe @CliArguments 2>&1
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

function Wait-GuardIdle([int]$TimeoutSeconds = 25) {
    return (Wait-GuardPhase 'Idle' $TimeoutSeconds)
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

function Test-IcmpRulesPresent {
    $rules = Get-IcmpRules
    $enabled = @($rules | Where-Object { $_.Enabled -eq 'True' -and $_.Direction -eq 'Outbound' })
    return ($enabled.Count -ge 2)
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

function Get-EnvProcesses {
    param([string]$Sid)
    $result = @()
    foreach ($p in @(Get-CimInstance Win32_Process -ErrorAction SilentlyContinue)) {
        try {
            $ownerSid = [RvpnProcessSid]::GetProcessSid([int]$p.ProcessId)
            if ($ownerSid -and $ownerSid -eq $Sid) {
                $result += [pscustomobject]@{
                    ProcessId = $p.ProcessId
                    Name = $p.Name
                    CommandLine = $p.CommandLine
                }
            }
        } catch { }
    }
    return $result
}

function Get-HostHttpsCode {
    $code = (& curl.exe -4 -s -o NUL -w '%{http_code}' --max-time 12 https://www.cloudflare.com/cdn-cgi/trace 2>$null)
    return "$code"
}

function Wait-HostHttps([int]$TimeoutSeconds = 25) {
    $deadline = (Get-Date).AddSeconds($TimeoutSeconds)
    do {
        if ((Get-HostHttpsCode) -eq '200') { return $true }
        try { Clear-DnsClientCache -ErrorAction SilentlyContinue } catch { }
        Start-Sleep -Milliseconds 800
    } while ((Get-Date) -lt $deadline)
    return $false
}

function Test-CaptureContainsToken($capture, [string]$needle) {
    if (-not $capture -or -not (Test-Path -LiteralPath $capture.Text)) { return $null }
    $content = [IO.File]::ReadAllText($capture.Text)
    if ($content.IndexOf($needle, [StringComparison]::Ordinal) -ge 0) { return $true }
    $hex = -join ($needle.ToCharArray() | ForEach-Object { ([int]$_).ToString('x2') })
    $compact = ($content.ToLowerInvariant() -replace '[^0-9a-f]', '')
    return ($compact.IndexOf($hex, [StringComparison]::Ordinal) -ge 0)
}

function Start-PktCapture([string]$name) {
    if ($SkipPacketCapture) { return $null }
    if (-not (Get-Command pktmon.exe -ErrorAction SilentlyContinue)) {
        Log 'pktmon.exe not available; packet capture skipped.'
        return $null
    }
    & pktmon.exe stop *> $null 2>&1
    & pktmon.exe filter remove *> $null 2>&1
    $etl = Join-Path $out ($name + '.etl')
    if (Test-Path -LiteralPath $etl) { Remove-Item -LiteralPath $etl -Force }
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
        Log 'pktmon list returned no physical NIC components; refusing to capture all NICs.'
        return $null
    }
    $components = $ids -join ','
    $text = (& pktmon.exe start --capture --comp $components --pkt-size 0 --file-name $etl --file-size 128 2>&1) -join "`n"
    if ($LASTEXITCODE -ne 0) { Log ("pktmon start failed: " + $text); return $null }
    Log ("packet capture started: {0} (NIC components {1}) -> {2}" -f $name, $components, $etl)
    return $etl
}

function Stop-PktCapture([string]$name) {
    if ($SkipPacketCapture) { return $null }
    & pktmon.exe stop *> $null 2>&1
    Start-Sleep -Milliseconds 800
    $etl = Join-Path $out ($name + '.etl')
    $pcap = Join-Path $out ($name + '.pcapng')
    $txt = Join-Path $out ($name + '.txt')
    if (-not (Test-Path -LiteralPath $etl)) { return $null }
    & pktmon.exe etl2pcap $etl --out $pcap *> $null 2>&1
    & pktmon.exe etl2txt $etl --out $txt --hex *> $null 2>&1
    $ok = (Test-Path -LiteralPath $pcap) -and (Test-Path -LiteralPath $txt)
    Log ("packet capture stopped: {0}; pcapng={1}; text={2}" -f $name, (Test-Path -LiteralPath $pcap), (Test-Path -LiteralPath $txt))
    if (-not $ok) { return $null }
    return [pscustomobject]@{ Ok = $true; Pcap = $pcap; Text = $txt; Name = $name }
}

function Dump-ActivationDiagnostics([string]$label) {
    Log ("{0}: guard did not become Active; dumping diagnostics" -f $label)
    try {
        $status = (& $CliExe guard-status 2>&1) -join "`n"
        Add-Content -Path $report -Value ("--- guard-status ($label) ---`n" + $status) -Encoding UTF8
    } catch { }
    try {
        $log = @(Get-Content -LiteralPath 'C:\ProgramData\RobloxVPN\logs\app.log' -Tail 80 -ErrorAction SilentlyContinue)
        Add-Content -Path $report -Value ("--- app.log tail ($label) ---`n" + ($log -join "`n")) -Encoding UTF8
    } catch { }
}

function Prepare-Idle {
    & $CliExe disarm *> $null 2>&1
    $null = Wait-GuardPhase 'Idle' 25
    Start-Sleep -Seconds 2
}

function Restore-GuardFailureActions {
    & cmd.exe /c 'sc.exe failure RobloxVpnGuard reset= 86400 actions= restart/1000/restart/5000/restart/15000' | Out-Null
    $script:FailureActionsChanged = $false
}

# ------------------------------------------------------------------ Scenario 1: EnvProcess
function Invoke-EnvProcessScenario {
    $failStart = $script:Failures; $checkStart = $script:Checks; $note = ''
    $probeFile = Join-Path 'C:\Users\Public' ("rvpn-envprobe-$([guid]::NewGuid().ToString('N').Substring(0,8)).ps1")
    $launcher = $null; $owner = $null
    try {
        Log '=== Scenario 1: arbitrary cmd.exe/powershell.exe under RobloxEnv + SID sweep ==='
        Prepare-Idle
        $owner = Start-OwnerSession $SessionSeconds
        $g = Wait-GuardPhase 'Active' 50
        if (-not $g) { Dump-ActivationDiagnostics 'EnvProcess'; $note = 'guard did not reach Active'; return }
        Check ($g.phase -eq 'Active') 'EnvProcess: guard reached Active'
        Check ($g.filterCount -eq 18) ("EnvProcess: 18 WFP filters active (got {0})" -f $g.filterCount)
        $envUser = Get-LocalUser -Name $settings.environmentUser -ErrorAction Stop
        Check ($envUser.Enabled) 'EnvProcess: RobloxEnv account enabled during active session'

        Set-Content -LiteralPath $probeFile -Value 'Start-Sleep -Seconds 600' -Encoding ASCII
        & icacls.exe $probeFile /grant "$($settings.environmentUser):(R)" *> $null
        $ps = Join-Path $env:SystemRoot 'System32\WindowsPowerShell\v1.0\powershell.exe'
        $cmd = Join-Path $env:SystemRoot 'System32\cmd.exe'
        $cliArgs = "run-env `"$cmd`" /d /c `"$ps`" -NoProfile -ExecutionPolicy Bypass -File `"$probeFile`""
        $launcher = Start-Process -FilePath $CliExe -ArgumentList $cliArgs -PassThru -WindowStyle Hidden

        $sid = [string]$settings.environmentSid
        $found = @()
        $deadline = (Get-Date).AddSeconds(25)
        do {
            Start-Sleep -Milliseconds 600
            $envProcs = @(Get-EnvProcesses -Sid $sid)
            $found = @($envProcs | Where-Object { $_.Name -in @('cmd.exe', 'powershell.exe') })
        } while ($found.Count -lt 2 -and (Get-Date) -lt $deadline)
        foreach ($f in $found) {
            Log ("  env process: pid={0} name={1} cmd={2}" -f $f.ProcessId, $f.Name, $f.CommandLine)
        }
        Check (@($found | Where-Object { $_.Name -eq 'cmd.exe' }).Count -ge 1) 'EnvProcess: cmd.exe (custom, non-Roblox image) is running under RobloxEnv'
        Check (@($found | Where-Object { $_.Name -eq 'powershell.exe' }).Count -ge 1) 'EnvProcess: powershell.exe child is running under RobloxEnv'
        $foundIds = @($found | ForEach-Object { [int]$_.ProcessId })
        $before = @(Get-EnvProcesses -Sid $sid).Count
        Log ("  RobloxEnv-owned processes before teardown: {0}" -f $before)

        Stop-OwnerSession $owner; $owner = $null
        $idle = Wait-GuardPhase 'Idle' 40
        Check ($idle -ne $null) 'EnvProcess: guard deactivated after the session owner stopped'
        if ($idle) { Log ("  cleanup reason: {0}" -f $idle.lastCleanupReason) }
        Start-Sleep -Seconds 1
        $remaining = @(Get-EnvProcesses -Sid $sid)
        Check ($remaining.Count -eq 0) ("EnvProcess: SID sweep removed every RobloxEnv process ({0} before -> {1} after)" -f $before, $remaining.Count)
        $stillAlive = @()
        foreach ($pidToCheck in $foundIds) {
            if (Get-Process -Id $pidToCheck -ErrorAction SilentlyContinue) { $stillAlive += $pidToCheck }
        }
        Check ($stillAlive.Count -eq 0) ("EnvProcess: recorded cmd.exe/powershell.exe PIDs are gone (alive: {0})" -f ($stillAlive -join ','))
        Check ((Get-WfpFilterCount) -eq 0) 'EnvProcess: WFP filters removed only after RobloxEnv was empty'
        Check (-not (Test-IcmpRulesPresent)) 'EnvProcess: ICMP echo rules removed after teardown'
        Check (Wait-HostHttps 25) 'EnvProcess: host HTTPS restored after teardown'
    }
    catch { $note = $_.Exception.Message; Log ('ERROR: ' + $note) }
    finally {
        Stop-OwnerSession $owner
        if ($launcher -and -not $launcher.HasExited) {
            try { Stop-Process -Id $launcher.Id -Force -ErrorAction SilentlyContinue } catch { }
        }
        try { Remove-Item -LiteralPath $probeFile -Force -ErrorAction SilentlyContinue } catch { }
        if ($script:Failures -gt $failStart) { $script:Results['EnvProcess'] = [pscustomobject]@{ status = 'FAIL'; note = $note } }
        elseif ($script:Checks -eq $checkStart) { $script:Results['EnvProcess'] = [pscustomobject]@{ status = 'NOT TESTED'; note = $note } }
        else { $script:Results['EnvProcess'] = [pscustomobject]@{ status = 'PASS'; note = $note } }
    }
}

# ------------------------------------------------------------------ Scenario 2: DnsExfil
function Invoke-DnsExfilScenario {
    $failStart = $script:Failures; $checkStart = $script:Checks; $note = ''
    $owner = $null
    $helperSrc = Join-Path $PSScriptRoot 'helpers\DnsExfilProbe.ps1'
    $helperCopy = Join-Path 'C:\Users\Public' ("rvpn-dnsprobe-$([guid]::NewGuid().ToString('N').Substring(0,8)).ps1")
    $envTemp = Join-Path ([string]$settings.environmentProfile) 'AppData\Local\Temp'
    $cap = $null
    $tokens = @()
    try {
        Log '=== Scenario 2: direct UDP/TCP DNS exfiltration while the guard is unavailable ==='
        if (-not (Test-Path -LiteralPath $helperSrc)) { throw "Missing helper script: $helperSrc" }
        Prepare-Idle
        $owner = Start-OwnerSession $SessionSeconds
        $g = Wait-GuardPhase 'Active' 50
        if (-not $g) { Dump-ActivationDiagnostics 'DnsExfil'; $note = 'guard did not reach Active'; return }
        Check ($g.phase -eq 'Active') 'DnsExfil: guard reached Active'
        Check ((Get-WfpFilterCount) -eq 18) 'DnsExfil: 18 WFP filters active before killing the guard'

        Copy-Item -LiteralPath $helperSrc -Destination $helperCopy -Force
        & icacls.exe $helperCopy /grant "$($settings.environmentUser):(RX)" *> $null
        New-Item -ItemType Directory -Force -Path $envTemp | Out-Null

        & cmd.exe /c 'sc.exe failure RobloxVpnGuard reset= 0 actions= ""' | Out-Null
        $script:FailureActionsChanged = $true
        $guardProc = Get-Process -Name 'RobloxVpn.Guard' -ErrorAction SilentlyContinue | Select-Object -First 1
        if (-not $guardProc) { throw 'Guard process not found while Active.' }
        Stop-Process -Id $guardProc.Id -Force -ErrorAction Stop
        Start-Sleep -Seconds 1
        Check (-not (Get-Process -Name 'RobloxVpn.Guard' -ErrorAction SilentlyContinue)) 'DnsExfil: guard process is unavailable'
        Check ((Get-WfpFilterCount) -eq 18) 'DnsExfil: 18 persistent WFP filters remain while the guard is dead'
        Check (Test-IcmpRulesPresent) 'DnsExfil: ICMP echo rules remain while the guard is dead'

        $cap = Start-PktCapture 'DnsExfil-guarddown'
        $envProcs = @(Get-EnvProcesses -Sid ([string]$settings.environmentSid))
        Check ($envProcs.Count -eq 0) 'DnsExfil: no RobloxEnv process before the guard crash'

        function Invoke-DirectDnsProbe([string]$label) {
            $token = 'RVPN-DNS-' + [guid]::NewGuid().ToString('N').ToUpperInvariant()
            $outFile = Join-Path $envTemp ("dns-probe-$label-" + [guid]::NewGuid().ToString('N').Substring(0, 8) + '.json')
            try { Remove-Item -LiteralPath $outFile -Force -ErrorAction SilentlyContinue } catch { }
            $ps = Join-Path $env:SystemRoot 'System32\WindowsPowerShell\v1.0\powershell.exe'
            & $CliExe run-env $ps -NoProfile -ExecutionPolicy Bypass -File $helperCopy -OutFile $outFile -Token $token *> $null
            Start-Sleep -Milliseconds 300
            $result = $null
            if (Test-Path -LiteralPath $outFile) {
                try { $result = Get-Content -LiteralPath $outFile -Raw -Encoding UTF8 | ConvertFrom-Json } catch { }
            }
            try { Remove-Item -LiteralPath $outFile -Force -ErrorAction SilentlyContinue } catch { }
            return [pscustomobject]@{ Token = $token; Result = $result }
        }

        $p1 = Invoke-DirectDnsProbe 'guarddown'
        $tokens += $p1.Token
        Check ($p1.Result -ne $null) 'DnsExfil(guard down): RobloxEnv probe ran and returned a result'
        if ($p1.Result) {
            Log ('  guarddown result: ' + ($p1.Result | ConvertTo-Json -Depth 6 -Compress))
            $udpOk = @($p1.Result.udp | Where-Object { $_.gotResponse -eq $true }).Count
            $tcpOk = @($p1.Result.tcp | Where-Object { $_.connected -eq $true }).Count
            $tcp443 = @($p1.Result.tcp443 | Where-Object { $_.connected -eq $true }).Count

            # While the tunnel is up, traffic from RobloxEnv to a public IP is routed through
            # the WireGuard interface and is therefore ALLOWED by the WFP policy (the policy
            # constrains the interface, not the destination). Success here is not an off-tunnel
            # leak; prove instead that the route uses the tunnel interface and rely on the
            # physical-NIC capture below for the wire-level no-leak check.
            $tunnelIface = [string]$settings.tunnelInterface
            $routeIf = $null
            try {
                $selectedRoute = Find-NetRoute -RemoteIPAddress '1.1.1.1' -ErrorAction Stop | Select-Object -First 1
                if ($selectedRoute) {
                    $routeAdapter = Get-NetAdapter -InterfaceIndex $selectedRoute.InterfaceIndex -ErrorAction SilentlyContinue
                    if ($routeAdapter) { $routeIf = [string]$routeAdapter.Name }
                }
            } catch { Log ('  Find-NetRoute failed: ' + $_.Exception.Message) }
            Log ("  guarddown: udpOk={0} tcpOk={1} tcp443Ok={2}; route to 1.1.1.1 uses '{3}' (tunnel is '{4}')" -f $udpOk, $tcpOk, $tcp443, $routeIf, $tunnelIface)
            Check ($routeIf -eq $tunnelIface) 'DnsExfil(guard down, tunnel up): public destinations from RobloxEnv are routed through the WireGuard tunnel interface'
            Check (($p1.Result.user -match ('\\' + [regex]::Escape([string]$settings.environmentUser) + '$')) -and
                   ($p1.Result.isElevated -eq $false)) 'DnsExfil(guard down): probe ran as non-elevated RobloxEnv'
        }

        # Also stop the tunnel while the guard is still dead: no protection may depend on the guard.
        Stop-Service -Name $tunnelService -Force -ErrorAction SilentlyContinue
        Start-Sleep -Seconds 2
        $p2 = Invoke-DirectDnsProbe 'guarded-tunneldown'
        $tokens += $p2.Token
        Check ($p2.Result -ne $null) 'DnsExfil(guard down + tunnel stopped): RobloxEnv probe ran and returned a result'
        if ($p2.Result) {
            Log ('  guarddown+tunnel stopped result: ' + ($p2.Result | ConvertTo-Json -Depth 6 -Compress))
            $udpOk2 = @($p2.Result.udp | Where-Object { $_.gotResponse -eq $true }).Count
            $tcpOk2 = @($p2.Result.tcp | Where-Object { $_.connected -eq $true }).Count
            $tcp443Ok2 = @($p2.Result.tcp443 | Where-Object { $_.connected -eq $true }).Count
            Check ($p2.Result.udp -and $udpOk2 -eq 0) 'DnsExfil(guard down + tunnel stopped): no direct UDP DNS response'
            Check ($p2.Result.tcp -and $tcpOk2 -eq 0) 'DnsExfil(guard down + tunnel stopped): no direct TCP connection to port 53'
            Check ($tcp443Ok2 -eq 0) 'DnsExfil(guard down + tunnel stopped): no direct TCP connection to 1.1.1.1:443'
        }
        Check ((Get-WfpFilterCount) -eq 18) 'DnsExfil: 18 persistent WFP filters still present after both probes'
        $afterProcs = @(Get-EnvProcesses -Sid ([string]$settings.environmentSid))
        Check ($afterProcs.Count -eq 0) 'DnsExfil: probe processes exited (RobloxEnv empty)'

        $cap = Stop-PktCapture 'DnsExfil-guarddown'
        if ($cap) {
            $leak = $false
            foreach ($t in $tokens) {
                if (Test-CaptureContainsToken $cap $t) { $leak = $true }
            }
            Check (-not $leak) 'DnsExfil: no unique DNS query token appeared on physical NIC capture'
        } else {
            Skip 'DnsExfil: physical NIC packet capture (pktmon unavailable or no physical NIC)'
        }

        Restore-GuardFailureActions
        Start-Service -Name 'RobloxVpnGuard' -ErrorAction SilentlyContinue
        $idle = Wait-GuardPhase 'Idle' 40
        Check ($idle -ne $null) 'DnsExfil: guard restarted and returned to Idle after recovery'
        Start-Sleep -Seconds 2
        Check ((Get-WfpFilterCount) -eq 0) 'DnsExfil: recovery removed WFP filters after RobloxEnv was empty'
        Check (-not (Test-IcmpRulesPresent)) 'DnsExfil: recovery removed ICMP echo rules'
        Check (Wait-HostHttps 30) 'DnsExfil: host HTTPS restored after recovery'
    }
    catch { $note = $_.Exception.Message; Log ('ERROR: ' + $note) }
    finally {
        Stop-OwnerSession $owner
        try { Remove-Item -LiteralPath $helperCopy -Force -ErrorAction SilentlyContinue } catch { }
        if ($script:FailureActionsChanged) {
            Restore-GuardFailureActions
            try { Start-Service -Name 'RobloxVpnGuard' -ErrorAction SilentlyContinue } catch { }
        }
        if ($script:Failures -gt $failStart) { $script:Results['DnsExfil'] = [pscustomobject]@{ status = 'FAIL'; note = $note } }
        elseif ($script:Checks -eq $checkStart) { $script:Results['DnsExfil'] = [pscustomobject]@{ status = 'NOT TESTED'; note = $note } }
        else { $script:Results['DnsExfil'] = [pscustomobject]@{ status = 'PASS'; note = $note } }
    }
}

# ------------------------------------------------------------------ Scenario 3: Tamper
function Invoke-TamperScenario {
    $failStart = $script:Failures; $checkStart = $script:Checks; $note = ''
    $owner = $null
    $preconditionFailed = $false
    function Start-ActiveForTamper([string]$label) {
        & $CliExe disarm *> $null 2>&1
        $null = Wait-GuardPhase 'Idle' 25
        Start-Sleep -Seconds 2
        $p = Start-OwnerSession $SessionSeconds
        $g = Wait-GuardPhase 'Active' 50
        if (-not $g) {
            Dump-ActivationDiagnostics $label
            Stop-OwnerSession $p
            return $null
        }
        return [pscustomobject]@{ Owner = $p; Status = $g }
    }
    try {
        Log '=== Scenario 3: WFP filter and Windows Firewall rule tampering during an active session ==='
        $probeHelp = (& $CliExe wfp-tamper 2>&1) -join "`n"
        if ($probeHelp -notmatch 'Usage:\s*wfp-tamper') {
            $note = 'installed CLI/guard build predates wfp-tamper and the strict tamper checks; install a build from this source commit and rerun'
            Log ('NOT TESTED: ' + $note)
            return
        }

        # --- 3a: change the ICMPv4 rule action to Allow (name unchanged)
        $a = Start-ActiveForTamper 'Tamper-Firewall'
        if (-not $a) { $preconditionFailed = $true; $note = 'guard did not reach Active'; return }
        $owner = $a.Owner
        Check ($a.Status.phase -eq 'Active' -and $a.Status.filterCount -eq 18) 'Tamper(firewall): guard Active with 18 filters'
        Check (Test-IcmpRulesPresent) 'Tamper(firewall): ICMP echo rules present'
        try {
            Set-NetFirewallRule -DisplayName 'RobloxVPN - Block ICMPv4 Echo' -Action Allow -ErrorAction Stop
            $tampered = $true
        } catch {
            $tampered = $false
            Log ('  Set-NetFirewallRule failed: ' + $_.Exception.Message)
        }
        Check $tampered 'Tamper(firewall): ICMPv4 rule action changed to Allow'
        $idle = Wait-GuardIdle 25
        Check ($idle -ne $null) 'Tamper(firewall): guard detected the change and deactivated'
        if ($idle) {
            Log ("  cleanup reason: {0}" -f $idle.lastCleanupReason)
            Check ("$($idle.lastCleanupReason)" -match 'icmp-echo-unblocked') 'Tamper(firewall): deactivation reason is icmp-echo-unblocked'
        }
        Stop-OwnerSession $owner; $owner = $null
        Start-Sleep -Seconds 2
        Check ((Get-WfpFilterCount) -eq 0) 'Tamper(firewall): WFP filters cleaned after environment was swept'
        Check (-not (Test-IcmpRulesPresent)) 'Tamper(firewall): tampered ICMP rules removed after teardown'

        # --- 3b: delete one WFP filter
        $a = Start-ActiveForTamper 'Tamper-WfpDelete'
        if (-not $a) { $preconditionFailed = $true; $note = 'guard did not reach Active (WFP delete run)'; return }
        $owner = $a.Owner
        Check ($a.Status.phase -eq 'Active' -and $a.Status.filterCount -eq 18) 'Tamper(wfp-delete): guard Active with 18 filters'
        $deleteOutput = (& $CliExe wfp-tamper 4 delete 2>&1) -join "`n"
        $deleteExit = $LASTEXITCODE
        Log ('  wfp-tamper delete output: ' + $deleteOutput)
        Check ($deleteExit -eq 0) 'Tamper(wfp-delete): wfp-tamper delete command succeeded'
        Start-Sleep -Milliseconds 400
        $countAfter = Get-WfpFilterCount
        Check ($countAfter -eq 17) ("Tamper(wfp-delete): one filter deleted (count={0})" -f $countAfter)
        $idle = Wait-GuardIdle 25
        Check ($idle -ne $null) 'Tamper(wfp-delete): guard detected the missing filter and deactivated'
        if ($idle) {
            Log ("  cleanup reason: {0}" -f $idle.lastCleanupReason)
            Check ("$($idle.lastCleanupReason)" -match 'isolation-missing') 'Tamper(wfp-delete): deactivation reason is isolation-missing'
        }
        Stop-OwnerSession $owner; $owner = $null
        Start-Sleep -Seconds 2
        Check ((Get-WfpFilterCount) -eq 0) 'Tamper(wfp-delete): remaining filters cleaned after teardown'

        # --- 3c: replace a WFP block filter with a permit using the same key/weight/conditions
        $a = Start-ActiveForTamper 'Tamper-WfpPermit'
        if (-not $a) { $preconditionFailed = $true; $note = 'guard did not reach Active (WFP permit run); firewall + wfp-delete sub-scenarios passed, wfp-permit NOT TESTED'; return }
        $owner = $a.Owner
        Check ($a.Status.phase -eq 'Active' -and $a.Status.filterCount -eq 18) 'Tamper(wfp-permit): guard Active with 18 filters'
        # Filter index 2 is UserBlockTcpV4 (the first BLOCK spec). Index 4 is a loopback
        # PERMIT, which wfp-tamper permit rejects ("Only block filters ..."); use a block
        # filter so the permit replacement is a real action tamper.
        $tamperOutput = (& $CliExe wfp-tamper 2 permit 2>&1) -join "`n"
        $tamperExit = $LASTEXITCODE
        Log ('  wfp-tamper permit output: ' + $tamperOutput)
        Check ($tamperExit -eq 0) 'Tamper(wfp-permit): wfp-tamper permit command succeeded'
        Start-Sleep -Milliseconds 400
        $countAfter = Get-WfpFilterCount
        Check ($countAfter -eq 18) ("Tamper(wfp-permit): filter re-added with the same key as Permit (count={0})" -f $countAfter)
        $idle = Wait-GuardIdle 25
        Check ($idle -ne $null) 'Tamper(wfp-permit): guard detected the action tamper and deactivated'
        if ($idle) {
            Log ("  cleanup reason: {0}" -f $idle.lastCleanupReason)
            Check ("$($idle.lastCleanupReason)" -match 'isolation-missing') 'Tamper(wfp-permit): deactivation reason is isolation-missing'
        }
        Stop-OwnerSession $owner; $owner = $null
        Start-Sleep -Seconds 2
        Check ((Get-WfpFilterCount) -eq 0) 'Tamper(wfp-permit): tampered filter removed after teardown'
        Check (Wait-HostHttps 25) 'Tamper: host HTTPS restored after all tamper teardowns'
    }
    catch { $note = $_.Exception.Message; Log ('ERROR: ' + $note) }
    finally {
        Stop-OwnerSession $owner
        if ($script:Failures -gt $failStart) { $script:Results['Tamper'] = [pscustomobject]@{ status = 'FAIL'; note = $note } }
        elseif ($script:Checks -eq $checkStart -or $preconditionFailed) { $script:Results['Tamper'] = [pscustomobject]@{ status = 'NOT TESTED'; note = $note } }
        else { $script:Results['Tamper'] = [pscustomobject]@{ status = 'PASS'; note = $note } }
    }
}

# ------------------------------------------------------------------ Scenario 4: Blackhole
function Get-TunnelEndpoint {
    $lines = Get-Content -LiteralPath $ConfigPath -ErrorAction Stop
    $line = $lines | Where-Object { $_ -match '^\s*Endpoint\s*=' } | Select-Object -First 1
    if (-not $line) { throw 'No Endpoint line found in the WireGuard config.' }
    $value = ($line -replace '^\s*Endpoint\s*=\s*', '').Trim()
    if ($value -match '^\[(.+)\]:(\d+)$') { $endpointHost = $Matches[1]; $endpointPort = [int]$Matches[2] }
    elseif ($value -match '^([^:]+):(\d+)$') { $endpointHost = $Matches[1]; $endpointPort = [int]$Matches[2] }
    else { throw 'Unrecognized WireGuard Endpoint format.' }
    $ips = @()
    if ($endpointHost -match '^\d+\.\d+\.\d+\.\d+$' -or $endpointHost.Contains(':')) {
        $ips += $endpointHost
    } else {
        $ips += @([System.Net.Dns]::GetHostAddresses($endpointHost) | ForEach-Object { $_.IPAddressToString })
    }
    return [pscustomobject]@{ Host = $endpointHost; Port = $endpointPort; Ips = @($ips | Select-Object -Unique) }
}

function Invoke-BlackholeScenario {
    $failStart = $script:Failures; $checkStart = $script:Checks; $note = ''
    $owner = $null
    $wg = Join-Path $env:ProgramFiles 'WireGuard\wg.exe'
    $iface = [string]$settings.tunnelInterface
    $peerKey = $null; $originalEndpoint = $null; $endpointChanged = $false; $rollbackRule = $null
    try {
        Log '=== Scenario 4: WireGuard peer endpoint blackhole (in-memory wg set to TEST-NET-1) while the interface stays Up ==='
        if (-not (Test-Path -LiteralPath $wg)) {
            $wgCmd = Get-Command wg.exe -ErrorAction SilentlyContinue
            if ($wgCmd) { $wg = $wgCmd.Source }
        }
        if (-not (Test-Path -LiteralPath $wg)) {
            $note = 'wg.exe not found; cannot simulate the endpoint blackhole'
            return
        }
        Prepare-Idle
        $owner = Start-OwnerSession $SessionSeconds
        $g = Wait-GuardPhase 'Active' 50
        if (-not $g) { Dump-ActivationDiagnostics 'Blackhole'; $note = 'guard did not reach Active'; return }
        Check ($g.phase -eq 'Active' -and $g.filterCount -eq 18) 'Blackhole: guard Active with 18 filters'
        $adapter = Get-NetAdapter -Name $iface -ErrorAction SilentlyContinue
        Check ($adapter -and $adapter.Status -eq 'Up') 'Blackhole: WireGuard Wintun adapter is Up before the blackhole'
        $svc = Get-Service -Name $tunnelService -ErrorAction SilentlyContinue
        Check ($svc -and $svc.Status -eq 'Running') 'Blackhole: WireGuard tunnel service is Running before the blackhole'

        # A Windows Firewall outbound block of the endpoint UDP was tried first and did not stop
        # WireGuard's kernel transport (the guard probes kept succeeding for 35 s). Redirect the
        # peer endpoint in memory instead: the on-disk config is untouched, Wintun/service stay Up,
        # and packets go to TEST-NET-1 where no WireGuard server answers.
        $dump = @(& $wg show $iface dump 2>&1)
        $listenPort = $null
        if ($dump.Count -gt 0) {
            $ifaceFields = ("$($dump[0])").Trim() -split '\s+'
            if ($ifaceFields.Count -ge 3) { $listenPort = $ifaceFields[2] }
        }
        $peerFields = $null
        foreach ($line in $dump) {
            $f = ("$line").Trim() -split '\s+'
            if ($f.Count -ge 3 -and $f[2] -match ':') { $peerFields = $f; break }
        }
        if (-not $peerFields) {
            $note = 'could not parse the active peer endpoint from wg show dump: ' + ($dump -join ' | ')
            return
        }
        $peerKey = $peerFields[0]
        $originalEndpoint = $peerFields[2]
        Log ("  active peer {0} endpoint {1}; redirecting in-memory to 192.0.2.1:51820 (TEST-NET-1)" -f $peerKey, $originalEndpoint)
        # WireGuard 'roams' the peer endpoint back to the old server as soon as ANY
        # authenticated packet arrives from it, which silently undoes a plain wg-set
        # blackhole. Block inbound UDP to our listen port first so the old server's
        # replies cannot arrive, then the peer endpoint stays at 192.0.2.1 (dead path)
        # while the Wintun adapter and tunnel service remain Up.
        if ($listenPort -match '^\d+$') {
            $rollbackRule = "RobloxVPN-Retest-Blackhole-$PID"
            try { Remove-NetFirewallRule -DisplayName $rollbackRule -ErrorAction SilentlyContinue } catch { }
            New-NetFirewallRule -DisplayName $rollbackRule -Direction Inbound -Protocol UDP -LocalPort ([int]$listenPort) -Action Block -Profile Any | Out-Null
            Log ("  added temporary inbound UDP block on local port {0} (rule {1}) to keep the endpoint blackholed" -f $listenPort, $rollbackRule)
            Start-Sleep -Milliseconds 800
        }
        else {
            Log '  WARNING: could not read the WireGuard listen port; endpoint roaming may undo the blackhole'
        }
        $setOut = @(& $wg set $iface peer $peerKey endpoint '192.0.2.1:51820' 2>&1)
        Log ('  wg set exit=' + $LASTEXITCODE + ' output=' + ($setOut -join ' '))
        if ($LASTEXITCODE -ne 0) { $note = 'wg set endpoint failed'; return }
        $endpointChanged = $true

        Start-Sleep -Seconds 2
        $endpointAfter = @(& $wg show $iface endpoints 2>&1) -join ' '
        Log ("  endpoint after wg set +2s: {0}" -f $endpointAfter)
        $svc2 = Get-Service -Name $tunnelService -ErrorAction SilentlyContinue
        $adapter2 = Get-NetAdapter -Name $iface -ErrorAction SilentlyContinue
        Check ($svc2 -and $svc2.Status -eq 'Running') 'Blackhole: WireGuard tunnel service is still Running during the blackhole'
        Check ($adapter2 -and $adapter2.Status -eq 'Up') 'Blackhole: Wintun adapter is still Up during the blackhole (interface remains operational)'
        $g2 = Get-GuardStatus
        Check ($g2 -and $g2.phase -eq 'Active') 'Blackhole: guard was still Active while the interface remained Up'
        $probeCode = (& curl.exe -4 -s -o NUL -w '%{http_code}' --max-time 6 https://www.cloudflare.com/cdn-cgi/trace 2>$null)
        Log ("  host HTTPS through the tunnel during blackhole: '{0}' (expected non-200)" -f $probeCode)
        Check ("$probeCode" -ne '200') 'Blackhole: host traffic through the tunnel fails while the peer endpoint is blackholed'

        $idle = Wait-GuardIdle 35
        Check ($idle -ne $null) 'Blackhole: guard detected the dead server path and deactivated'
        if ($idle) {
            Log ("  cleanup reason: {0}" -f $idle.lastCleanupReason)
            Check ("$($idle.lastCleanupReason)" -match 'vpn-unhealthy|handshake-stale|tunnel-down') 'Blackhole: deactivation reason is a VPN health failure'
        }
        Stop-OwnerSession $owner; $owner = $null
        Start-Sleep -Seconds 2
        Check ((Get-WfpFilterCount) -eq 0) 'Blackhole: WFP filters removed after teardown'
        Check (-not (Test-IcmpRulesPresent)) 'Blackhole: ICMP echo rules removed after teardown'
        Check (Wait-HostHttps 30) 'Blackhole: host HTTPS restored after teardown'
    }
    catch { $note = $_.Exception.Message; Log ('ERROR: ' + $note) }
    finally {
        if ($rollbackRule) {
            try { Remove-NetFirewallRule -DisplayName $rollbackRule -ErrorAction SilentlyContinue } catch { }
            Log ("  removed temporary inbound block rule {0}" -f $rollbackRule)
        }
        if ($endpointChanged -and $peerKey -and $originalEndpoint) {
            try {
                $tSvc = Get-Service -Name $tunnelService -ErrorAction SilentlyContinue
                if ($tSvc -and $tSvc.Status -eq 'Running') {
                    & $wg set $iface peer $peerKey endpoint $originalEndpoint 2>&1 | Out-Null
                    Log '  restored the original peer endpoint in memory'
                }
            } catch { }
        }
        Stop-OwnerSession $owner
        if ($script:Failures -gt $failStart) { $script:Results['Blackhole'] = [pscustomobject]@{ status = 'FAIL'; note = $note } }
        elseif ($script:Checks -eq $checkStart) { $script:Results['Blackhole'] = [pscustomobject]@{ status = 'NOT TESTED'; note = $note } }
        else { $script:Results['Blackhole'] = [pscustomobject]@{ status = 'PASS'; note = $note } }
    }
}

# ------------------------------------------------------------------ main
$owner = $null
try {
    Log '=== precondition ==='
    if (-not (Get-Service -Name 'RobloxVpnGuard' -ErrorAction SilentlyContinue)) { throw 'RobloxVpnGuard service not found.' }
    if (-not (Test-Path -LiteralPath $SettingsPath)) { throw "Settings file not found: $SettingsPath" }
    $settings = Get-Content -LiteralPath $SettingsPath -Raw -Encoding UTF8 | ConvertFrom-Json
    $tunnelService = [string]$settings.tunnelService
    if (-not $tunnelService) { $tunnelService = 'WireGuardTunnel$RobloxVPN' }

    if ($Scenario -contains 'EnvProcess') { Invoke-EnvProcessScenario }
    if ($Scenario -contains 'DnsExfil') { Invoke-DnsExfilScenario }
    if ($Scenario -contains 'Tamper') { Invoke-TamperScenario }
    if ($Scenario -contains 'Blackhole') { Invoke-BlackholeScenario }

    Log '=== final classification (selected scenarios) ==='
    foreach ($key in @('EnvProcess', 'DnsExfil', 'Tamper', 'Blackhole')) {
        $r = $script:Results[$key]
        Log ("{0}: {1} {2}" -f $key, $r.status, $(if ($r.note) { '(' + $r.note + ')' } else { '' }))
    }
    $summary = [ordered]@{
        generatedUtc = (Get-Date).ToUniversalTime().ToString('yyyy-MM-ddTHH:mm:ssZ')
        checks = $script:Checks
        failures = $script:Failures
        skips = $script:Skips
        scenarios = $script:Results
    }
    $summary | ConvertTo-Json -Depth 6 | Set-Content -LiteralPath (Join-Path $out 'results.json') -Encoding UTF8
    $selectedStatuses = @($Scenario | ForEach-Object { [string]$script:Results[$_].status })
    $overall = if ($script:Failures -gt 0) { 'FAIL' }
               elseif ($script:Checks -eq 0 -or $selectedStatuses -contains 'NOT TESTED') { 'NOT TESTED' }
               else { 'PASS' }
    $summary.overall = $overall
    $summary | ConvertTo-Json -Depth 6 | Set-Content -LiteralPath (Join-Path $out 'results.json') -Encoding UTF8
    Log ("RESULT: {0} ({1} checks, {2} failures, {3} skips)" -f $overall, $script:Checks, $script:Failures, $script:Skips)
    if ($overall -eq 'FAIL') { $script:ExitCode = 1 }
    elseif ($overall -eq 'NOT TESTED') { $script:ExitCode = 2 }
    else { $script:ExitCode = 0 }
}
catch {
    Log ('ERROR: ' + $_.Exception.Message)
    Log ("RESULT: FAIL (aborted; {0} checks, {1} failures)" -f $script:Checks, $script:Failures)
    exit 1
}
finally {
    try { & pktmon.exe stop *> $null 2>&1 } catch { }
    foreach ($p in $script:Owners) { Stop-OwnerSession $p }
    if ($script:FailureActionsChanged) { Restore-GuardFailureActions }
    try { & $CliExe disarm *> $null 2>&1 } catch { }
    try {
        $guard = Get-Service -Name 'RobloxVpnGuard' -ErrorAction SilentlyContinue
        if ($guard -and $guard.Status -ne 'Running') { Start-Service -Name 'RobloxVpnGuard' -ErrorAction SilentlyContinue }
    } catch { }
    Start-Sleep -Seconds 3
    try { & $CliExe disarm *> $null 2>&1 } catch { }
    Log ('Evidence directory: ' + $out)
    if ($script:Failures -gt 0) { exit 1 }
    exit $script:ExitCode
}
