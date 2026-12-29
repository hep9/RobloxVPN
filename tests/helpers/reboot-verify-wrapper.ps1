# Runs after reboot (started by the RobloxVPN-RebootVerify scheduled task as SYSTEM).
# Executes the Verify phase of Test-Reboot.ps1 and then removes the scheduled task.
param(
    [Parameter(Mandatory = $true)][string]$ScriptDir,
    [Parameter(Mandatory = $true)][string]$StateDir,
    [Parameter(Mandatory = $true)][string]$CliExe,
    [string]$TaskName = 'RobloxVPN-RebootVerify'
)

$log = Join-Path $StateDir 'verify-autorun.log'
try {
    & (Join-Path $ScriptDir 'Test-Reboot.ps1') -Phase Verify -StateDir $StateDir -CliExe $CliExe -TimeoutSeconds 180 *>&1 |
        Tee-Object -FilePath $log -Append | Out-Host
}
catch {
    Add-Content -LiteralPath $log -Value ("ERROR: " + $_.Exception.Message) -Encoding UTF8
}
finally {
    try { Unregister-ScheduledTask -TaskName $TaskName -Confirm:$false -ErrorAction SilentlyContinue | Out-Null } catch { }
}
