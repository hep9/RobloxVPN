#Requires -Version 5.1
<#
.SYNOPSIS
    Exercises the Authenticode signing path with a throw-away self-signed certificate.

.DESCRIPTION
    This does NOT prove production trust: a self-signed root is not trusted by Windows, so
    Get-AuthenticodeSignature reports UnknownError (untrusted root). It proves that signtool,
    a code-signing certificate with a private key, RFC3161 timestamping, signature embedding and
    tamper detection work on this machine. Production releases need a CA-issued certificate
    supplied to build\package.ps1 (-CodeSigningPfx / -CodeSigningCertThumbprint); publish-github.ps1
    refuses to publish a stable release unless the signature status is Valid.
#>
[CmdletBinding()]
param(
    [string]$File = '',
    [string]$TimestampUrl = 'http://timestamp.digicert.com'
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
if ([string]::IsNullOrWhiteSpace($File)) {
    $File = Join-Path $root 'src\RobloxVpn.Cli\bin\Release\net10.0-windows\RobloxVpn.Cli.exe'
}
if (-not (Test-Path -LiteralPath $File)) { throw "File to sign not found: $File" }

function Find-SignTool {
    $cmd = Get-Command signtool.exe -ErrorAction SilentlyContinue
    if ($cmd) { return $cmd.Source }
    foreach ($base in @('C:\Program Files (x86)\Windows Kits\10\bin', 'C:\Program Files\Windows Kits\10\bin')) {
        if (-not (Test-Path -LiteralPath $base)) { continue }
        $found = Get-ChildItem -LiteralPath $base -Recurse -Filter signtool.exe -ErrorAction SilentlyContinue |
            Where-Object { $_.FullName -match '\\x64\\signtool\.exe$' } |
            Sort-Object FullName -Descending | Select-Object -First 1
        if ($found) { return $found.FullName }
    }
    return $null
}

$signtool = Find-SignTool
if (-not $signtool) { throw 'signtool.exe not found (Windows SDK Signing Tools are required).' }
$cert = $null
$work = Join-Path ([IO.Path]::GetTempPath()) ('rvpn-auth-test-' + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Force -Path $work | Out-Null
$copy = Join-Path $work 'signed-copy.exe'
$failures = 0
function Check([bool]$condition, [string]$name) {
    if ($condition) { Write-Host ("PASS: {0}" -f $name) }
    else { $script:failures++; Write-Host ("FAIL: {0}" -f $name) }
}
try {
    $cert = New-SelfSignedCertificate -Type CodeSigningCert -Subject ("CN=RobloxVPN Selftest " + [guid]::NewGuid().ToString('N').Substring(0, 8)) `
        -KeyUsage DigitalSignature -CertStoreLocation 'Cert:\CurrentUser\My' -NotAfter (Get-Date).AddDays(2)
    Copy-Item -LiteralPath $File -Destination $copy -Force
    & $signtool sign /sha1 $cert.Thumbprint /fd sha256 /td sha256 /tr $TimestampUrl $copy | Out-Host
    Check ($LASTEXITCODE -eq 0) 'signtool sign exits 0'

    $sig = Get-AuthenticodeSignature -LiteralPath $copy
    Write-Host ("Info: signature status={0}; message={1}" -f $sig.Status, $sig.StatusMessage)
    Check ($sig.Status -ne 'NotSigned' -and $sig.Status -ne 'HashMismatch') 'signed file has an Authenticode signature'
    Check ($sig.SignerCertificate -and $sig.SignerCertificate.Thumbprint -eq $cert.Thumbprint) 'signer certificate is the expected self-signed cert'
    Check ($sig.TimeStamperCertificate -ne $null) 'RFC3161 timestamp is embedded'

    $bytes = [IO.File]::ReadAllBytes($copy)
    [IO.File]::WriteAllBytes($copy, $bytes + [byte]0)
    $tampered = Get-AuthenticodeSignature -LiteralPath $copy
    Write-Host ("Info: tampered file status={0}" -f $tampered.Status)
    Check ($tampered.Status -ne 'Valid' -and $tampered.SignerCertificate -eq $null) 'appending a byte after signing invalidates the signature'
}
finally {
    if ($cert) { Remove-Item -LiteralPath ("Cert:\CurrentUser\My\" + $cert.Thumbprint) -Force -ErrorAction SilentlyContinue }
    try { Remove-Item -LiteralPath $work -Recurse -Force -ErrorAction SilentlyContinue } catch { }
}
Write-Host ("RESULT: {0} ({1} failures)" -f $(if ($failures -eq 0) { 'PASS' } else { 'FAIL' }), $failures)
Write-Host 'NOTE: self-signed certificates are untrusted by design; production trust requires a CA-issued certificate.'
exit $(if ($failures -eq 0) { 0 } else { 1 })
