#Requires -Version 5.1
<#
Parses every PowerShell script in the repository (excluding build output and reports) and fails
if any file has a syntax error. Run in CI and locally before publishing.
#>
[CmdletBinding()]
param([string]$Root = '')

$ErrorActionPreference = 'Stop'
if ([string]::IsNullOrWhiteSpace($Root)) { $Root = Split-Path -Parent $PSScriptRoot }
$files = @(Get-ChildItem -LiteralPath $Root -Recurse -File -Filter '*.ps1' -ErrorAction SilentlyContinue |
    Where-Object { $_.FullName -notmatch '\\(bin|obj|stage|dist|reports|\.git)\\' })

$failed = 0
foreach ($file in $files) {
    $tokens = $null
    $errors = $null
    [void][System.Management.Automation.Language.Parser]::ParseFile($file.FullName, [ref]$tokens, [ref]$errors)
    if ($errors -and $errors.Count -gt 0) {
        $failed++
        Write-Host ("SYNTAX ERROR: {0}" -f $file.FullName)
        foreach ($e in $errors) {
            Write-Host ("  line {0}: {1}" -f $e.Extent.StartLineNumber, $e.Message)
        }
    }
}
Write-Host ("Parsed {0} PowerShell files; errors={1}" -f $files.Count, $failed)
exit $(if ($failed -eq 0) { 0 } else { 1 })
