#Requires -RunAsAdministrator
<#
.SYNOPSIS
    Compatibility / recovery entry point for the retired global kill switch.

.DESCRIPTION
    The old version of this script set every Windows Firewall profile to
    DefaultOutboundAction = Block. That policy is global: it cut off the host user
    (the host user) and LAN access whenever the VPN failed. It has been retired.

    This script can NEVER arm the global policy anymore. It only restores a host
    left behind by an older version:
      * re-enables firewall rules recorded in firewall-state.json,
      * removes the old "RobloxVPN" firewall rule group,
      * restores DefaultOutboundAction = Allow on the firewall profiles,
      * deletes firewall-state.json.

    The new protection is per-account WFP isolation managed by the RobloxVpnGuard
    service. With -Mode Disarm (without -LegacyOnly) this script also invokes
    "RobloxVpn.Cli.exe cleanup" to stop that session, remove WFP filters and stop
    the tunnel.

.PARAMETER Mode
    Disarm: restore legacy global firewall state (and, unless -LegacyOnly, run the
            new emergency cleanup through the CLI).
    Status: report whether legacy artifacts exist.
    Arm:    always refused.

.PARAMETER LegacyOnly
    Only restore the old firewall/DNS state. Used by the guard during startup
    recovery to avoid calling back into the guard service.
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)]
    [ValidateSet('Arm', 'Disarm', 'Status')]
    [string]$Mode,
    [string]$SettingsPath = 'C:\ProgramData\RobloxVPN\config\settings.json',
    [switch]$LegacyOnly
)

$ErrorActionPreference = 'Stop'
$GroupName = 'RobloxVPN'
$StateDir = 'C:\ProgramData\RobloxVPN\state'
$StateFile = Join-Path $StateDir 'firewall-state.json'
$CliExe = 'C:\Program Files\RobloxVPN\Cli\RobloxVpn.Cli.exe'

function Write-Result([string]$text) { Write-Output $text }

function Get-ProfileState {
    @(Get-NetFirewallProfile -ErrorAction Stop | ForEach-Object {
        [pscustomobject]@{
            name = $_.Name
            enabled = [bool]$_.Enabled
            outbound = [string]$_.DefaultOutboundAction
        }
    })
}

function Get-RecordedDnsRuleNames {
    if (-not (Test-Path -LiteralPath $StateFile)) { return @() }
    try {
        $state = Get-Content -LiteralPath $StateFile -Raw -Encoding UTF8 | ConvertFrom-Json
        return @($state.dnsRuleNames | Where-Object { $_ })
    }
    catch { return @() }
}

function Get-LegacyGroupRules {
    @(Get-NetFirewallRule -Group $GroupName -ErrorAction SilentlyContinue)
}

function Invoke-LegacyRestore {
    $recorded = @(Get-RecordedDnsRuleNames)
    $groupRules = @(Get-LegacyGroupRules)
    $broadDnsRules = @('CoreNet-DNS-Out-UDP')
    $legacyStateExists = Test-Path -LiteralPath $StateFile

    if (-not $legacyStateExists -and $groupRules.Count -eq 0) {
        Write-Result 'No legacy global kill-switch state found.'
        return $false
    }

    # Re-enable rules that the old kill switch disabled, including the known Windows rule.
    foreach ($name in @($recorded + $broadDnsRules) | Sort-Object -Unique) {
        try {
            $r = Get-NetFirewallRule -PolicyStore PersistentStore -Name $name -ErrorAction SilentlyContinue | Select-Object -First 1
            if ($r -and $r.Enabled -ne 'True') {
                Enable-NetFirewallRule -PolicyStore PersistentStore -Name $name -ErrorAction SilentlyContinue | Out-Null
            }
        }
        catch { }
    }

    foreach ($rule in $groupRules) {
        try { Remove-NetFirewallRule -Name $rule.Name -ErrorAction SilentlyContinue | Out-Null } catch { }
    }

    # The old script's baseline was Allow. Restore it only when legacy artifacts prove
    # the old version was active (never touch a clean host).
    Set-NetFirewallProfile -Profile Domain, Private, Public -DefaultOutboundAction Allow -ErrorAction Stop

    if ($legacyStateExists) {
        Remove-Item -LiteralPath $StateFile -Force -ErrorAction SilentlyContinue
    }
    return $true
}

switch ($Mode) {
    'Arm' {
        [Console]::Error.WriteLine(
            'REFUSED: the global kill switch is retired. RobloxVpnGuard now applies per-account ' +
            'WFP isolation to RobloxEnv only and never changes Windows Firewall profile defaults.')
        exit 1
    }
    'Status' {
        $legacyStateExists = Test-Path -LiteralPath $StateFile
        $groupRules = @(Get-LegacyGroupRules)
        $profiles = @(Get-ProfileState)
        $lines = @(
            "legacyStateFile=$legacyStateExists",
            "legacyGroupRules=$($groupRules.Count)",
            ("profiles=" + (($profiles | ForEach-Object { "$($_.name):$($_.outbound)" }) -join ','))
        )
        Write-Result ($lines -join '; ')
        if ($legacyStateExists -or $groupRules.Count -gt 0) { exit 2 }
        exit 0
    }
    'Disarm' {
        $restored = Invoke-LegacyRestore
        if ($restored) {
            Write-Result 'Legacy global firewall/DNS state restored to the host baseline (Allow).'
        }
        if (-not $LegacyOnly) {
            if (Test-Path -LiteralPath $CliExe) {
                & $CliExe cleanup
                exit $LASTEXITCODE
            }
            Write-Result 'RobloxVpn.Cli.exe not found; new-style isolation was not touched by this script.'
        }
        exit 0
    }
}
