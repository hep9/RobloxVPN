#Requires -Version 5.1
<#
.SYNOPSIS
    Builds and publishes a Roblox VPN release to the shared update channel.

.DESCRIPTION
    The app checks a published manifest, not arbitrary user-chosen files. By default the
    channel is OneDrive\RobloxVPN Updates on the developer's OneDrive; share that folder
    with users once and they receive later releases automatically. The same manifest/installer
    pair can instead be uploaded to any HTTPS host if updateFeedUrl is configured there.

    Publishing does not happen until this script is run. The app's 60-second poll then makes
    all installations on the matching channel show the update notification.
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)][string]$Version,
    [ValidateSet('release', 'dev')][string]$Channel = 'release',
    [string]$Notes = '',
    [string]$PublishFolder = '',
    [string]$FeedBaseUrl = '',
    [switch]$SkipBuild,
    [switch]$NoPublish
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot

$displayVersion = $Version.Trim()
if ($Channel -eq 'dev') {
    if ($displayVersion -notmatch '-') { $displayVersion = "$displayVersion-dev" }
}
elseif ($displayVersion -match '-') {
    throw "A release build cannot have a pre-release suffix: $displayVersion"
}

if (-not $PublishFolder) {
    $oneDrive = $env:OneDrive
    if (-not $oneDrive) { $oneDrive = Join-Path $env:USERPROFILE 'OneDrive' }
    $PublishFolder = Join-Path $oneDrive 'RobloxVPN Updates'
}

if (-not $SkipBuild) {
    $packageScript = Join-Path $PSScriptRoot 'package.ps1'
    $arguments = @(
        '-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', $packageScript,
        '-Version', $displayVersion, '-Channel', $Channel
    )
    if (-not [string]::IsNullOrWhiteSpace($Notes)) {
        $arguments += @('-Notes', $Notes)
    }
    if (-not [string]::IsNullOrWhiteSpace($FeedBaseUrl)) {
        $arguments += @('-FeedBaseUrl', $FeedBaseUrl)
    }
    & powershell.exe @arguments
    if ($LASTEXITCODE -ne 0) {
        throw "Package build failed with exit code $LASTEXITCODE."
    }
}

$outputDir = Join-Path $root $(if ($Channel -eq 'dev') { 'dist\dev' } else { 'dist\release' })
$installer = Join-Path $outputDir "RobloxVPN-Setup-$displayVersion.exe"
$manifestName = if ($Channel -eq 'dev') { 'update-dev.json' } else { 'update-stable.json' }
$manifest = Join-Path $outputDir $manifestName

foreach ($required in @($installer, ($installer + '.sha256'), $manifest)) {
    if (-not (Test-Path -LiteralPath $required)) {
        throw "Build output is missing: $required"
    }
}

Write-Output "Built $displayVersion ($Channel)."
if ($NoPublish) {
    Write-Output "Not published (-NoPublish). Files remain in $outputDir."
    exit 0
}

New-Item -ItemType Directory -Force -Path $PublishFolder | Out-Null
foreach ($file in @($installer, ($installer + '.sha256'), $manifest)) {
    Copy-Item -LiteralPath $file -Destination $PublishFolder -Force
}

$publishedInstaller = Join-Path $PublishFolder (Split-Path -Leaf $installer)
$expectedHash = (Get-FileHash -LiteralPath $installer -Algorithm SHA256).Hash
$publishedHash = (Get-FileHash -LiteralPath $publishedInstaller -Algorithm SHA256).Hash
if ($expectedHash -ne $publishedHash) {
    throw 'Published installer hash does not match the build output.'
}

Write-Output ''
Write-Output "Published channel: $Channel"
Write-Output "Published version: $displayVersion"
Write-Output "Publish folder: $PublishFolder"
Write-Output "SHARE THIS FOLDER ONCE: $PublishFolder"
Write-Output 'Recipients add the shared folder to their OneDrive; the app will then show new updates automatically.'
Write-Output "SHA256: $expectedHash"
exit 0
