#requires -Version 5.1
<#
Runs as the RobloxEnv account (via "RobloxVpn.Cli.exe run-env"). Sends DNS queries for a unique
token over DIRECT UDP and TCP sockets to public resolvers, bypassing the configured system
resolver, and reports whether any response or TCP connection succeeded. Used by
Test-FinalVerification.ps1 to prove DNS exfiltration is blocked while the guard is unavailable.
Always exits 0 after writing the JSON result so the parent can distinguish "blocked" from
"probe itself failed to run".
#>
param(
    [Parameter(Mandatory = $true)][string]$OutFile,
    [Parameter(Mandatory = $true)][string]$Token,
    [string[]]$Servers = @('1.1.1.1', '8.8.8.8'),
    [int]$TimeoutMs = 3000
)

$ErrorActionPreference = 'Continue'

function New-DnsQuery {
    param([string]$QName)
    $bytes = New-Object System.Collections.Generic.List[byte]
    $id = Get-Random -Minimum 1 -Maximum 65535
    $bytes.Add([byte](($id -shr 8) -band 0xFF))
    $bytes.Add([byte]($id -band 0xFF))
    $bytes.Add(0x01); $bytes.Add(0x00)   # standard query, recursion desired
    $bytes.Add(0x00); $bytes.Add(0x01)   # QDCOUNT = 1
    $bytes.Add(0x00); $bytes.Add(0x00)   # ANCOUNT
    $bytes.Add(0x00); $bytes.Add(0x00)   # NSCOUNT
    $bytes.Add(0x00); $bytes.Add(0x00)   # ARCOUNT
    foreach ($label in $QName.Split('.')) {
        $ascii = [Text.Encoding]::ASCII.GetBytes($label)
        $bytes.Add([byte]$ascii.Length)
        foreach ($b in $ascii) { $bytes.Add($b) }
    }
    $bytes.Add(0x00)
    $bytes.Add(0x00); $bytes.Add(0x01)   # QTYPE A
    $bytes.Add(0x00); $bytes.Add(0x01)   # QCLASS IN
    return $bytes.ToArray()
}

function Test-UdpDns {
    param([string]$Server, [byte[]]$Query)
    $result = [ordered]@{ server = $Server; sent = $false; gotResponse = $false; responseBytes = 0; error = '' }
    $udp = $null
    try {
        $udp = New-Object System.Net.Sockets.UdpClient
        $udp.Client.ReceiveTimeout = $TimeoutMs
        $udp.Client.SendTimeout = $TimeoutMs
        $udp.Connect($Server, 53)
        [void]$udp.Send($Query, $Query.Length)
        $result.sent = $true
        $remote = New-Object System.Net.IPEndPoint([System.Net.IPAddress]::Any, 0)
        $response = $udp.Receive([ref]$remote)
        $result.gotResponse = $true
        $result.responseBytes = $response.Length
    } catch {
        $result.error = $_.Exception.Message
    } finally {
        if ($udp) { try { $udp.Close() } catch { } }
    }
    return $result
}

function Test-TcpDns {
    param([string]$Server, [byte[]]$Query)
    $result = [ordered]@{ server = $Server; connected = $false; sent = $false; gotResponse = $false; responseBytes = 0; error = '' }
    $tcp = $null
    try {
        $tcp = New-Object System.Net.Sockets.TcpClient
        $iar = $tcp.BeginConnect($Server, 53, $null, $null)
        if (-not $iar.AsyncWaitHandle.WaitOne($TimeoutMs)) {
            $result.error = 'connect timeout'
            return $result
        }
        $tcp.EndConnect($iar)
        $result.connected = $true
        $stream = $tcp.GetStream()
        $stream.ReadTimeout = $TimeoutMs
        $stream.WriteTimeout = $TimeoutMs
        $prefix = [byte[]]@([byte](($Query.Length -shr 8) -band 0xFF), [byte]($Query.Length -band 0xFF))
        $stream.Write($prefix, 0, 2)
        $stream.Write($Query, 0, $Query.Length)
        $stream.Flush()
        $result.sent = $true
        $lenBytes = New-Object byte[] 2
        $read = $stream.Read($lenBytes, 0, 2)
        if ($read -eq 2) {
            $length = ([int]$lenBytes[0] -shl 8) -bor [int]$lenBytes[1]
            if ($length -gt 0 -and $length -lt 65536) {
                $buffer = New-Object byte[] $length
                $total = 0
                while ($total -lt $length) {
                    $n = $stream.Read($buffer, $total, $length - $total)
                    if ($n -le 0) { break }
                    $total += $n
                }
                if ($total -gt 0) {
                    $result.gotResponse = $true
                    $result.responseBytes = $total
                }
            }
        }
        if (-not $result.gotResponse) { $result.error = 'connected but no DNS response' }
    } catch {
        $result.error = $_.Exception.Message
    } finally {
        if ($tcp) { try { $tcp.Close() } catch { } }
    }
    return $result
}

$qname = "$Token.example.com"
$query = New-DnsQuery -QName $qname
$report = [ordered]@{
    token = $Token
    qname = $qname
    timestampUtc = (Get-Date).ToUniversalTime().ToString('yyyy-MM-ddTHH:mm:ssZ')
    user = [Security.Principal.WindowsIdentity]::GetCurrent().Name
    isElevated = (New-Object Security.Principal.WindowsPrincipal([Security.Principal.WindowsIdentity]::GetCurrent())).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
    udp = @()
    tcp = @()
    udp443 = @()
    tcp443 = @()
    processExitCode = $null
}

foreach ($server in $Servers) {
    $report.udp += (Test-UdpDns -Server $server -Query $query)
    $report.tcp += (Test-TcpDns -Server $server -Query $query)
}

# Non-DNS control probes: raw TCP/UDP to port 443 on a public IP, without system resolver.
foreach ($server in @('1.1.1.1')) {
    $udp = $null
    try {
        $udp = New-Object System.Net.Sockets.UdpClient
        $udp.Client.ReceiveTimeout = 1000
        $udp.Connect($server, 443)
        $payload = [Text.Encoding]::ASCII.GetBytes("RVPN-PROBE-$Token")
        [void]$udp.Send($payload, $payload.Length)
        $remote = New-Object System.Net.IPEndPoint([System.Net.IPAddress]::Any, 0)
        $resp = $udp.Receive([ref]$remote)
        $report.udp443 += [ordered]@{ server = $server; gotResponse = $true; responseBytes = $resp.Length }
    } catch {
        $report.udp443 += [ordered]@{ server = $server; gotResponse = $false; error = $_.Exception.Message }
    } finally {
        if ($udp) { try { $udp.Close() } catch { } }
    }

    $tcp = $null
    try {
        $tcp = New-Object System.Net.Sockets.TcpClient
        $iar = $tcp.BeginConnect($server, 443, $null, $null)
        if (-not $iar.AsyncWaitHandle.WaitOne($TimeoutMs)) {
            $report.tcp443 += [ordered]@{ server = $server; connected = $false; error = 'connect timeout' }
        } else {
            $tcp.EndConnect($iar)
            $report.tcp443 += [ordered]@{ server = $server; connected = $true; error = '' }
        }
    } catch {
        $report.tcp443 += [ordered]@{ server = $server; connected = $false; error = $_.Exception.Message }
    } finally {
        if ($tcp) { try { $tcp.Close() } catch { } }
    }
}

try {
    $json = $report | ConvertTo-Json -Depth 6
    Set-Content -LiteralPath $OutFile -Value $json -Encoding UTF8
} catch {
    # If the result file cannot be written the parent treats the probe as failed, never as blocked.
}
exit 0
