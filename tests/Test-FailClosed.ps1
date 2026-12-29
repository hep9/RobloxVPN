#Requires -RunAsAdministrator
<#
.SYNOPSIS
    Low-level fail-closed test for the per-account WFP isolation.

.DESCRIPTION
    The old global kill switch is gone. This test exercises the new WFP layer directly
    (with the guard service temporarily stopped) so the policy itself can be verified:

      * host connectivity (gateway ping, 8.8.8.8 ping, DNS, HTTPS 200, LAN HTTP) works;
      * RobloxEnv traffic succeeds through the WireGuard tunnel while it is up;
      * when the tunnel is stopped, RobloxEnv's TCP/UDP is blocked by WFP while the host
        keeps full internet and LAN access.

    It intentionally uses "wfp-hold --no-dns" so host DNS is never blocked by this test.
    The production guard additionally installs non-persistent DNS filters while a session
    is active; those are covered by Test-Isolation.ps1.

    Cleanup is always performed in finally: WFP objects removed, tunnel stopped,
    environment account disabled, guard service restored.
#>
[CmdletBinding()]
param(
    [string]$SettingsPath = 'C:\ProgramData\RobloxVPN\config\settings.json',
    [string]$ReportPath = 'C:\ProgramData\RobloxVPN\reports\wfp-failclosed-test.log',
    [string]$CliExe = 'C:\Program Files\RobloxVPN\Cli\RobloxVpn.Cli.exe',
    [string]$Gateway = ''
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

function Log([string]$text) {
    $line = "[{0}] {1}" -f (Get-Date -Format 'HH:mm:ss'), $text
    Write-Host $line
    Add-Content -Path $ReportPath -Value $line -Encoding UTF8
}

$settings = Get-Content -LiteralPath $SettingsPath -Raw -Encoding UTF8 | ConvertFrom-Json
$tunnelService = [string]$settings.tunnelService
if (-not $tunnelService) { $tunnelService = 'WireGuardTunnel$RobloxVPN' }
$tunnelInterface = [string]$settings.tunnelInterface
if (-not $tunnelInterface) { $tunnelInterface = 'RobloxVPN' }
$forbidden = @($settings.forbiddenEgressCountries)
$envTenant = Join-Path $settings.environmentProfile 'AppData\Local\Temp'

$exitCode = 0
$guardWasRunning = $false
$holdProcess = $null

function Test-HostConnectivity([string]$label) {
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
            $listener = [System.Net.Sockets.TcpListener]::new([System.Net.IPAddress]::Any, 18123)
            $listener.Start()
            $client = [System.Net.Sockets.TcpClient]::new()
            $iar = $client.BeginConnect($lanIp, 18123, $null, $null)
            $lanOk = $iar.AsyncWaitHandle.WaitOne(2000)
            if ($lanOk) { $client.EndConnect($iar) }
            $client.Close()
        }
        catch { $lanOk = $false }
        finally { try { if ($listener) { $listener.Stop() } } catch { } }
    }

    Log ("{0}: gateway_ping={1} internet_ping={2} dns={3} https={4} (HTTP {5}) lan_http={6} (ip {7})" -f
        $label, $gwOk, $inetOk, $dnsOk, $httpsOk, $https, $lanOk, $lanIp)
    return ($gwOk -and $inetOk -and $dnsOk -and $httpsOk -and $lanOk)
}

function Test-EnvProbe([string]$fileName, [ValidateSet('must-succeed', 'must-fail')][string]$expect) {
    $envFile = Join-Path $envTenant $fileName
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
    $ipLine = ($lines | Where-Object { $_ -match '^ip=' } | Select-Object -First 1)
    $ip = if ($ipLine -and $ipLine -match '^ip=(.+)$') { $Matches[1] } else { '' }

    if ($expect -eq 'must-succeed') {
        $blocked = $forbidden | Where-Object { $_ -ieq $loc }
        $ok = ($curlExit -eq 0) -and $loc -and (-not $blocked) -and $ip
        Log ("{0}: env curl exit={1} loc={2} ip={3} result={4}" -f
            $fileName, $curlExit, $loc, $ip, $(if ($ok) { 'PASS' } else { 'FAIL' }))
        return $ok
    }
    else {
        $ok = ($curlExit -ne 0) -and (-not $loc) -and (-not $ipLine)
        Log ("{0}: env curl exit={1} loc='{2}' trace_present={3} result={4}" -f
            $fileName, $curlExit, $loc, [bool]$ipLine, $(if ($ok) { 'PASS' } else { 'FAIL' }))
        return $ok
    }
}

try {
    $guard = Get-Service -Name 'RobloxVpnGuard' -ErrorAction SilentlyContinue
    $guardWasRunning = ($guard -and $guard.Status -eq 'Running')
    Log ("guard_present={0} guard_was_running={1}" -f [bool]$guard, $guardWasRunning)

    Log '=== precondition: no active session, stop guard, start tunnel manually ==='
    & $CliExe disarm > $null 2>&1
    Start-Sleep -Seconds 2
    if (Get-Service -Name 'RobloxVpnGuard' -ErrorAction SilentlyContinue) {
        Stop-Service -Name 'RobloxVpnGuard' -Force -ErrorAction SilentlyContinue
        Start-Sleep -Seconds 1
    }
    Get-Process -Name 'RobloxVpn.Guard' -ErrorAction SilentlyContinue | ForEach-Object {
        try { Stop-Process -Id $_.Id -Force -ErrorAction SilentlyContinue } catch { }
    }
    Start-Service -Name $tunnelService -ErrorAction Stop
    $deadline = (Get-Date).AddSeconds(30)
    $handshake = [long]0
    do {
        Start-Sleep -Milliseconds 700
        $line = & 'C:\Program Files\WireGuard\wg.exe' show $tunnelInterface latest-handshakes 2>$null |
            Select-Object -First 1
        if ($line) {
            $parts = ([string]$line -split "`t")
            [void][long]::TryParse($parts[-1], [ref]$handshake)
        }
    } while ((Get-Date) -lt $deadline -and $handshake -le 0)
    Log ("tunnel_started={0} handshake={1}" -f ((Get-Service $tunnelService).Status), $handshake)
    if ($handshake -le 0) { throw 'The WireGuard tunnel did not produce a handshake.' }

    # Start the low-level hold. --no-dns means the host DNS is never affected by this test.
    $holdOut = Join-Path $env:TEMP 'robloxvpn-wfp-hold.out'
    $holdErr = Join-Path $env:TEMP 'robloxvpn-wfp-hold.err'
    Remove-Item -LiteralPath $holdOut, $holdErr -ErrorAction SilentlyContinue
    $holdProcess = Start-Process -FilePath $CliExe -ArgumentList @('wfp-hold', '90', '--no-dns') `
        -RedirectStandardOutput $holdOut -RedirectStandardError $holdErr -PassThru -WindowStyle Hidden
    $deadline = (Get-Date).AddSeconds(20)
    $holdReady = $false
    do {
        Start-Sleep -Milliseconds 200
        if (Test-Path -LiteralPath $holdOut) {
            $holdReady = ((Get-Content -LiteralPath $holdOut -Raw) -match 'applied')
        }
    } while ((Get-Date) -lt $deadline -and -not $holdReady)
    Log ("wfp_hold_started={0} pid={1}" -f $holdReady, $holdProcess.Id)
    if (-not $holdReady) {
        $errText = if (Test-Path -LiteralPath $holdErr) { Get-Content -LiteralPath $holdErr -Raw } else { '' }
        throw "The low-level WFP isolation did not start. $errText"
    }

    Log '=== enable environment account for the duration of the low-level test ==='
    & net.exe user $settings.environmentUser /active:yes | Out-Null
    Start-Sleep -Milliseconds 500

    Log '=== phase 1: WFP isolation active, tunnel up ==='
    $envUpOk = Test-EnvProbe 'wfp_env_up.txt' 'must-succeed'
    $hostUpOk = Test-HostConnectivity 'WFP-UP'

    Log '=== phase 2: stop the tunnel while per-account WFP isolation remains ==='
    Stop-Service -Name $tunnelService -Force -ErrorAction Stop
    Start-Sleep -Seconds 2
    $envDownOk = Test-EnvProbe 'wfp_env_down.txt' 'must-fail'
    $hostDownOk = Test-HostConnectivity 'WFP-DOWN'

    if (-not ($envUpOk -and $hostUpOk -and $envDownOk -and $hostDownOk)) {
        throw 'One or more fail-closed checks failed.'
    }
    Log 'RESULT: PASS (RobloxEnv is fail-closed off the tunnel; host internet/LAN remained available)'
}
catch {
    $exitCode = 1
    Log ('ERROR: ' + $_.Exception.Message)
    Log 'RESULT: FAIL'
}
finally {
    Log '=== cleanup ==='
    try { & $CliExe cleanup > $null 2>&1 } catch { }
    if ($holdProcess -and -not $holdProcess.HasExited) {
        try { Stop-Process -Id $holdProcess.Id -Force -ErrorAction SilentlyContinue } catch { }
    }
    try { Stop-Service -Name $tunnelService -Force -ErrorAction SilentlyContinue } catch { }
    if ($guardWasRunning) {
        try { Start-Service -Name 'RobloxVpnGuard' -ErrorAction Stop } catch { }
    }
    Start-Sleep -Seconds 2
    Log ("post_cleanup: guard={0} tunnel={1} env_account_enabled={2}" -f
        ((Get-Service -Name 'RobloxVpnGuard' -ErrorAction SilentlyContinue).Status),
        ((Get-Service -Name $tunnelService -ErrorAction SilentlyContinue).Status),
        ((Get-LocalUser -Name $settings.environmentUser -ErrorAction SilentlyContinue).Enabled))
    Log '=== DONE ==='
}
exit $exitCode
