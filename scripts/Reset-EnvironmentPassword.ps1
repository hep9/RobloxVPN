#Requires -RunAsAdministrator
<#
.SYNOPSIS
    Resets the RobloxEnv account password and updates the DPAPI secret used by the launcher.

.DESCRIPTION
    Normally the environment account password is a random secret managed by the launcher
    and the administrator never needs to type it. This repair script exists only for the
    one-time interactive Windows step required to set the internal browser as default
    (UCPD prevents a programmatic change), or to repair a broken account.

    -Random sets a fresh strong 32-character password.
    -NewPassword accepts a temporary, keyboard-friendly password for an interactive sign-in.
#>
[CmdletBinding()]
param(
    [string]$NewPassword,
    [switch]$Random
)

$ErrorActionPreference = 'Stop'
$userName = 'RobloxEnv'
if (-not (Get-LocalUser -Name $userName -ErrorAction SilentlyContinue)) {
    throw "Local account '$userName' does not exist."
}

if (-not $Random -and [string]::IsNullOrWhiteSpace($NewPassword)) {
    throw 'Specify -Random or -NewPassword.'
}

if ($Random) {
    $bytes = New-Object byte[] 24
    [System.Security.Cryptography.RandomNumberGenerator]::Create().GetBytes($bytes)
    $password = [Convert]::ToBase64String($bytes).Replace('+', '-').Replace('/', '_').TrimEnd('=')
}
else {
    if ($NewPassword.Length -lt 8) { throw 'The password must be at least 8 characters.' }
    $password = $NewPassword
}

$secure = ConvertTo-SecureString $password -AsPlainText -Force
Set-LocalUser -Name $userName -Password $secure
Enable-LocalUser -Name $userName

# Keep the account in Users (required for normal interactive sign-in and Settings visibility).
$members = @(Get-LocalGroupMember -Group 'Users' -ErrorAction SilentlyContinue | ForEach-Object { $_.Name })
if (-not ($members | Where-Object { $_ -match "\\$userName$" })) {
    Add-LocalGroupMember -Group 'Users' -Member $userName
}

$secretDir = 'C:\ProgramData\RobloxVPN\secrets'
New-Item -ItemType Directory -Force -Path $secretDir | Out-Null
icacls $secretDir /inheritance:r /grant:r 'SYSTEM:(OI)(CI)F' 'BUILTIN\Administrators:(OI)(CI)F' | Out-Null
Add-Type -AssemblyName System.Security
$protected = [System.Security.Cryptography.ProtectedData]::Protect(
    [Text.Encoding]::UTF8.GetBytes($password), $null,
    [System.Security.Cryptography.DataProtectionScope]::CurrentUser)
$secretPath = Join-Path $secretDir 'env-password.dpapi'
Set-Content -Path $secretPath -Value ([Convert]::ToBase64String($protected)) -Encoding ASCII -NoNewline
icacls $secretPath /inheritance:r /grant:r 'SYSTEM:F' 'BUILTIN\Administrators:F' | Out-Null

if ($Random) {
    Write-Output 'Environment password rotated. The launcher can now start environment programs.'
}
else {
    Write-Output "Environment password set for $userName. Use it to sign in interactively for the one-time browser-default setup."
    Write-Output 'After finishing, run this script with -Random to rotate it back to a strong secret.'
}
