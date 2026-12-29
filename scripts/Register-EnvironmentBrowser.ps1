<#
.SYNOPSIS
    Registers Roblox Isolated Browser as an HTTP/HTTPS handler for the environment account.

.DESCRIPTION
    Run this script AS THE ENVIRONMENT ACCOUNT (RobloxEnv), for example by launching
    powershell.exe with that account. It writes only HKCU of the environment user.

    It deliberately does NOT set the UserChoice/UserChoiceLatest default keys.
    Windows 11 UCPD blocks programmatic writes to those keys; the administrator must
    select the browser once in Settings > Apps > Default apps while signed in as the
    environment account. See docs\SETUP.md.
#>
[CmdletBinding()]
param(
    [string]$BrowserExe = 'C:\Program Files\RobloxVPN\Browser\RobloxIsoBrowser.exe',
    [string]$ProgId = 'RobloxIsoBrowser',
    [string]$DisplayName = 'Roblox Isolated Browser',
    [string]$EnvironmentUser = 'RobloxEnv'
)

$ErrorActionPreference = 'Stop'
if ($env:USERNAME -ine $EnvironmentUser) {
    throw "Run this script as the environment account '$EnvironmentUser' (current: $env:USERNAME). It writes that user's HKCU."
}
if (-not (Test-Path -LiteralPath $BrowserExe)) {
    throw "Browser executable not found: $BrowserExe"
}

$command = '"' + $BrowserExe + '" "%1"'

function Set-KeyValue([string]$path, [string]$name, [string]$value) {
    New-Item -Path $path -Force | Out-Null
    if ($name -eq '') { Set-Item -Path $path -Value $value }
    else { Set-ItemProperty -Path $path -Name $name -Value $value }
}

Set-KeyValue "HKCU:\Software\Classes\$ProgId" '' $DisplayName
Set-KeyValue "HKCU:\Software\Classes\$ProgId" 'URL Protocol' ''
Set-KeyValue "HKCU:\Software\Classes\$ProgId\DefaultIcon" '' "$BrowserExe,0"
Set-KeyValue "HKCU:\Software\Classes\$ProgId\shell\open\command" '' $command

$client = "HKCU:\Software\Clients\StartMenuInternet\$ProgId"
Set-KeyValue $client '' $DisplayName
Set-KeyValue "$client\Capabilities" 'ApplicationName' $DisplayName
Set-KeyValue "$client\Capabilities" 'ApplicationDescription' 'Internal browser for the isolated Roblox environment'
Set-KeyValue "$client\Capabilities" 'ApplicationIcon' "$BrowserExe,0"
Set-KeyValue "$client\Capabilities\URLAssociations" 'http' $ProgId
Set-KeyValue "$client\Capabilities\URLAssociations" 'https' $ProgId
Set-KeyValue "$client\Capabilities\FileAssociations" '.htm' $ProgId
Set-KeyValue "$client\Capabilities\FileAssociations" '.html' $ProgId
New-Item -Path "$client\shell\open\command" -Force | Out-Null
Set-Item -Path "$client\shell\open\command" -Value $command

$registered = 'HKCU:\Software\RegisteredApplications'
New-Item -Path $registered -Force | Out-Null
Set-ItemProperty -Path $registered -Name $DisplayName -Value "Software\Clients\StartMenuInternet\$ProgId\Capabilities"

foreach ($proto in 'http', 'https') {
    $openWith = "HKCU:\Software\Classes\$proto\OpenWithProgids"
    New-Item -Path "$openWith\$ProgId" -Force | Out-Null
}

$toasts = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\ApplicationAssociationToasts'
New-Item -Path $toasts -Force | Out-Null
Set-ItemProperty -Path $toasts -Name "${ProgId}_http" -Value 0 -Type DWord
Set-ItemProperty -Path $toasts -Name "${ProgId}_https" -Value 0 -Type DWord

Write-Output "Registered $DisplayName ($ProgId) in HKCU for $env:USERNAME."
Write-Output 'Now finish the one-time step in Settings > Apps > Default apps while signed in to this account.'
