#Requires -Version 5.1
<#
.SYNOPSIS
    Copies text/JSON evidence into a destination folder with common identifiers redacted.

.DESCRIPTION
    - Redacts IPv4/IPv6 addresses, MAC addresses, e-mail addresses, the current user profile
      name, computer name, Windows user name, common secret patterns (password/token/private key,
      GitHub tokens, WireGuard PrivateKey/PresharedKey lines).
    - Copies ONLY .txt/.json files. Raw packet captures (.pcapng/.etl/.pcap) are never copied:
      anonymizing packet captures correctly requires a vetted tool (e.g. TraceWrangler or an
      equivalent) and manual review. Publishing raw captures is NOT TESTED and must not be
      implied by running this script.
    - Does NOT publish anything. Human review of every output file is still required before
      putting sanitized evidence on the public internet; automated redaction can miss identifiers
      (public IPs of servers, account names, custom paths, unique tokens in binary/hex form...).

    Example:
      .\tests\helpers\Sanitize-Evidence.ps1 `
        -SourceDir 'C:\ProgramData\RobloxVPN\reports\no-leak\no-leak-20261229-172602' `
        -DestDir   "$env:TEMP\rvpn-public-evidence"
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)][string]$SourceDir,
    [Parameter(Mandatory = $true)][string]$DestDir,
    [switch]$KeepAddresses
)

$ErrorActionPreference = 'Stop'
if (-not (Test-Path -LiteralPath $SourceDir)) { throw "Source directory not found: $SourceDir" }
New-Item -ItemType Directory -Force -Path $DestDir | Out-Null

function Protect-Text([string]$text) {
    if ($null -eq $text) { return '' }
    $t = $text
    $t = $t -replace '-----BEGIN [A-Z ]*PRIVATE KEY-----[\s\S]*?-----END [A-Z ]*PRIVATE KEY-----', '<private-key-redacted>'
    $t = $t -replace '(?im)^(\s*(?:PrivateKey|PresharedKey|Password|Passphrase|Token|Authorization|Secret)\s*[=:]).*$', '$1 <redacted>'
    $t = $t -replace '(?i)ghp_[A-Za-z0-9]{20,}', '<github-token-redacted>'
    $t = $t -replace '(?i)github_pat_[A-Za-z0-9_]{20,}', '<github-token-redacted>'
    $t = $t -replace '(?i)Bearer\s+[A-Za-z0-9._~+/=-]{16,}', 'Bearer <redacted>'
    $t = $t -replace '[A-Za-z0-9._%+-]+@[A-Za-z0-9.-]+\.[A-Za-z]{2,}', '<email>'
    if ($env:USERPROFILE) {
        $t = [regex]::Replace($t, [regex]::Escape($env:USERPROFILE), '<userprofile>', [System.Text.RegularExpressions.RegexOptions]::IgnoreCase)
    }
    $t = [regex]::Replace($t, '([A-Za-z]:\\Users\\)[^\\\s"\r\n]+', '$1<user>', [System.Text.RegularExpressions.RegexOptions]::IgnoreCase)
    if ($env:COMPUTERNAME) {
        $t = [regex]::Replace($t, ('\b' + [regex]::Escape($env:COMPUTERNAME) + '\b'), '<host>', [System.Text.RegularExpressions.RegexOptions]::IgnoreCase)
    }
    if ($env:USERNAME) {
        $t = [regex]::Replace($t, ('\b' + [regex]::Escape($env:USERNAME) + '\b'), '<user>', [System.Text.RegularExpressions.RegexOptions]::IgnoreCase)
    }
    if (-not $KeepAddresses) {
        # MAC before IPv6: AA:BB:CC:DD:EE:FF looks like an IPv6-ish colon-hex string.
        $t = $t -replace '\b(?:[0-9A-Fa-f]{2}[:-]){5}[0-9A-Fa-f]{2}\b', '<mac>'
        $t = $t -replace '\b(?:25[0-5]|2[0-4]\d|1?\d?\d)(?:\.(?:25[0-5]|2[0-4]\d|1?\d?\d)){3}\b', '<ipv4>'
        $ipv6Pattern = '\b(?:[0-9A-Fa-f]{1,4}:){1,7}:?(?:[0-9A-Fa-f]{1,4})?\b|::(?:[0-9A-Fa-f]{1,4})?\b'
        $t = [regex]::Replace($t, $ipv6Pattern, {
            param($m)
            if ($m.Value -match '^\d{2}:\d{2}:\d{2}$') { return $m.Value } # keep HH:MM:SS timestamps
            return '<ipv6>'
        })
    }
    return $t
}

$copied = New-Object System.Collections.Generic.List[object]
$skipped = New-Object System.Collections.Generic.List[string]
foreach ($file in Get-ChildItem -LiteralPath $SourceDir -File -Recurse | Sort-Object FullName) {
    if ($file.Extension -notin @('.txt', '.json')) {
        $skipped.Add(($file.FullName.Substring($SourceDir.Length).TrimStart('\') + " (" + $file.Extension + ")"))
        continue
    }
    $relative = $file.FullName.Substring($SourceDir.Length).TrimStart('\')
    $target = Join-Path $DestDir $relative
    $targetDir = Split-Path -Parent $target
    if (-not (Test-Path -LiteralPath $targetDir)) { New-Item -ItemType Directory -Force -Path $targetDir | Out-Null }
    $original = Get-Content -LiteralPath $file.FullName -Raw -Encoding UTF8
    $sanitized = Protect-Text $original
    Set-Content -LiteralPath $target -Value $sanitized -Encoding UTF8
    $copied.Add([pscustomobject]@{
        source = $relative
        output = $relative
        outputSha256 = (Get-FileHash -LiteralPath $target -Algorithm SHA256).Hash.ToLowerInvariant()
    })
}
$manifest = [ordered]@{
    generatedUtc = (Get-Date).ToUniversalTime().ToString('yyyy-MM-ddTHH:mm:ssZ')
    note = 'Automated redaction is best-effort; human review is required before publication. Raw packet captures are excluded.'
    copied = $copied
    excludedBinaryOrOther = $skipped
} | ConvertTo-Json -Depth 6
Set-Content -LiteralPath (Join-Path $DestDir 'sanitized-manifest.json') -Value $manifest -Encoding UTF8
Write-Host ("Copied/sanitized {0} text/JSON file(s); excluded {1} other file(s) (packet captures are never copied)." -f $copied.Count, $skipped.Count)
Write-Host ("Destination: {0}" -f $DestDir)
Write-Host 'NOT PUBLISHED. Review every output file manually before public release.'
