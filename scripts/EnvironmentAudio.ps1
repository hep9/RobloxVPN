#Requires -Version 5.1
<#
.SYNOPSIS
    Lists or applies the default audio endpoints for the current Windows user.

.DESCRIPTION
    The launcher runs -List as the host user (the endpoint inventory is the same for
    RobloxEnv) and runs -Apply as RobloxEnv after the guard has started the VPN and
    enabled the environment account. Only the current user's default playback/recording
    (and default-communication) endpoints are changed.

    -List writes a single JSON object to stdout.
    -Apply writes a single JSON result object to
    $env:TEMP\robloxvpn-audio-apply.json and returns exit code 0/1.
#>
[CmdletBinding()]
param(
    [switch]$List,
    [switch]$Apply,
    [string]$PlaybackId = '',
    [string]$RecordingId = ''
)

$ErrorActionPreference = 'Stop'

function Get-ModulePath {
    $candidates = @(
        (Join-Path $PSScriptRoot '..\Audio\AudioDeviceCmdlets.psd1'),
        'C:\Program Files\RobloxVPN\Audio\AudioDeviceCmdlets.psd1'
    )
    foreach ($candidate in $candidates) {
        if (Test-Path -LiteralPath $candidate) { return (Resolve-Path -LiteralPath $candidate).Path }
    }
    throw "AudioDeviceCmdlets module not found. Expected at $($candidates -join ' or ')."
}

function ConvertTo-JsonLine([object]$value) {
    return ($value | ConvertTo-Json -Depth 6 -Compress)
}

if (-not $List -and -not $Apply) {
    ConvertTo-JsonLine @{ ok = $false; error = 'Specify -List or -Apply.' }
    exit 1
}

try {
    Import-Module (Get-ModulePath) -Force -ErrorAction Stop
}
catch {
    $message = $_.Exception.Message
    if ($Apply) {
        try {
            @{ ok = $false; message = $message; playback = $PlaybackId; recording = $RecordingId } |
                ConvertTo-Json -Depth 4 -Compress |
                Set-Content -LiteralPath (Join-Path $env:TEMP 'robloxvpn-audio-apply.json') -Encoding UTF8
        } catch { }
    }
    ConvertTo-JsonLine @{ ok = $false; error = $message; playback = @(); recording = @() }
    exit 1
}

if ($List) {
    try {
        $all = @(Get-AudioDevice -List)
        $playback = @($all |
            Where-Object { $_.Type -eq 'Playback' } |
            ForEach-Object {
                [pscustomobject]@{
                    id = [string]$_.ID
                    name = [string]$_.Name
                    default = [bool]$_.Default
                    index = [int]$_.Index
                }
            })
        $recording = @($all |
            Where-Object { $_.Type -eq 'Recording' } |
            ForEach-Object {
                [pscustomobject]@{
                    id = [string]$_.ID
                    name = [string]$_.Name
                    default = [bool]$_.Default
                    index = [int]$_.Index
                }
            })
        $currentPlayback = Get-AudioDevice -Playback
        $currentRecording = Get-AudioDevice -Recording
        $result = [pscustomobject]@{
            ok = $true
            error = $null
            playback = $playback
            recording = $recording
            currentPlaybackId = [string]$currentPlayback.ID
            currentRecordingId = [string]$currentRecording.ID
        }
        ConvertTo-JsonLine $result
        exit 0
    }
    catch {
        ConvertTo-JsonLine @{ ok = $false; error = $_.Exception.Message; playback = @(); recording = @() }
        exit 1
    }
}

# -Apply: change only this user's defaults. Empty IDs are skipped.
$errors = New-Object System.Collections.Generic.List[string]
$resultPlayback = $null
$resultRecording = $null
try {
    if (-not [string]::IsNullOrWhiteSpace($PlaybackId)) {
        Set-AudioDevice -ID $PlaybackId -ErrorAction Stop
        Start-Sleep -Milliseconds 400
        $changed = Get-AudioDevice -Playback
        $resultPlayback = [string]$changed.ID
        if ($resultPlayback -ne $PlaybackId) {
            $errors.Add("Playback device did not change (now '$($changed.Name)').")
        }
    }
    if (-not [string]::IsNullOrWhiteSpace($RecordingId)) {
        Set-AudioDevice -ID $RecordingId -ErrorAction Stop
        Start-Sleep -Milliseconds 400
        $changed = Get-AudioDevice -Recording
        $resultRecording = [string]$changed.ID
        if ($resultRecording -ne $RecordingId) {
            $errors.Add("Recording device did not change (now '$($changed.Name)').")
        }
    }
}
catch {
    $errors.Add($_.Exception.Message)
}

$applyResult = [pscustomobject]@{
    ok = ($errors.Count -eq 0)
    message = ($errors -join '; ')
    playback = $resultPlayback
    recording = $resultRecording
}
try {
    $applyResult | ConvertTo-Json -Depth 4 -Compress |
        Set-Content -LiteralPath (Join-Path $env:TEMP 'robloxvpn-audio-apply.json') -Encoding UTF8
}
catch {
    # The caller can still use the exit code.
}
ConvertTo-JsonLine $applyResult
if ($errors.Count -gt 0) { exit 1 }
exit 0
