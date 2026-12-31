#Requires -Version 5.1
<#
.SYNOPSIS
    Verifies published ROshield feeds/releases against the pinned Ed25519 key.

.DESCRIPTION
    Read-only verification (downloads to a temporary/work folder). It does NOT publish anything.

      1. Downloads feed/update-stable.json and feed/update-dev.json from the main repository and
         the legacy mirror, verifies each Ed25519 signature with the built CLI verify-manifest
         command, and checks the signed sha256/size/version against the actual release asset.
      2. With -AllReleases, enumerates every non-draft GitHub release, downloads its installer and
         .sha256 asset, and checks the installer hash. Historical releases created before manifest
         signing have no signed manifest; they are reported as NO SIGNED MANIFEST (not verified
         provenance) rather than as PASS.

    Build the CLI with the .NET 10 SDK first (the dotnet on PATH must be able to run the
    net10.0-windows CLI), for example:
        dotnet build src\RobloxVPN.sln -c Release
        .\build\verify-release.ps1 -AllReleases
#>
[CmdletBinding()]
param(
    [string]$Repo = 'hep9/RobloxVPN',
    [string]$MirrorRepo = '',
    [string]$CliDll = '',
    [string]$WorkDir = '',
    [string]$OutDir = '',
    [string]$Token = '',
    [switch]$AllReleases
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
if ([string]::IsNullOrWhiteSpace($CliDll)) {
    $candidates = @(
        (Join-Path $root 'src\RobloxVpn.Cli\bin\Release\net10.0-windows\RobloxVpn.Cli.dll'),
        (Join-Path $root 'stage\app\Cli\RobloxVpn.Cli.dll')
    )
    $CliDll = $candidates | Where-Object { Test-Path -LiteralPath $_ } | Select-Object -First 1
}
if (-not $CliDll -or -not (Test-Path -LiteralPath $CliDll)) {
    throw 'Built CLI (RobloxVpn.Cli.dll) not found. Build with the .NET 10 SDK first: dotnet build src\RobloxVPN.sln -c Release'
}
if ([string]::IsNullOrWhiteSpace($Token)) {
    $Token = $env:GITHUB_TOKEN
    if (-not $Token) { $Token = $env:GH_TOKEN }
}
$stamp = Get-Date -Format 'yyyyMMdd-HHmmss'
if ([string]::IsNullOrWhiteSpace($WorkDir)) { $WorkDir = Join-Path $env:TEMP ("rvpn-verify-$stamp") }
if ([string]::IsNullOrWhiteSpace($OutDir)) { $OutDir = Join-Path $root "reports\release-verification\$stamp" }
New-Item -ItemType Directory -Force -Path $WorkDir, $OutDir | Out-Null

$script:Checks = 0
$script:Failures = 0
$script:Notes = 0
$script:Items = New-Object System.Collections.Generic.List[object]
$report = Join-Path $OutDir 'report.txt'

function Log([string]$text) {
    $line = "[{0}] {1}" -f (Get-Date -Format 'HH:mm:ss'), $text
    Write-Host $line
    Add-Content -LiteralPath $report -Value $line -Encoding UTF8
}
function Check([bool]$condition, [string]$name) {
    $script:Checks++
    if ($condition) { Log ("PASS: {0}" -f $name) }
    else { $script:Failures++; Log ("FAIL: {0}" -f $name) }
    $script:Items.Add([pscustomobject]@{ name = $name; pass = [bool]$condition })
}
function Note([string]$name) {
    $script:Notes++
    Log ("NOTE: {0}" -f $name)
    $script:Items.Add([pscustomobject]@{ name = $name; pass = $null })
}
function Invoke-GitHub([string]$Path) {
    $headers = @{ 'User-Agent' = 'ROshield-Verifier/1.0'; 'Accept' = 'application/vnd.github+json' }
    if ($Token) { $headers['Authorization'] = "Bearer $Token" }
    return Invoke-RestMethod -Uri ("https://api.github.com" + $Path) -Headers $headers -Method Get
}
function Get-Raw([string]$Url, [string]$Path) {
    Invoke-WebRequest -Uri $Url -OutFile $Path -UseBasicParsing -Headers @{ 'User-Agent' = 'ROshield-Verifier/1.0' } | Out-Null
}
function Get-RawText([string]$Url) {
    $response = Invoke-WebRequest -Uri $Url -UseBasicParsing -Headers @{ 'User-Agent' = 'ROshield-Verifier/1.0' }
    $content = $response.Content
    if ($content -is [byte[]]) { return [Text.Encoding]::UTF8.GetString($content) }
    return [string]$content
}
function Invoke-Cli([string[]]$CliArguments) {
    $output = & dotnet $CliDll @CliArguments 2>&1
    return [pscustomobject]@{ ExitCode = $LASTEXITCODE; Output = (($output | ForEach-Object { "$_" }) -join "`n") }
}
function Verify-Manifest([string]$Path) {
    $v = Invoke-Cli @('verify-manifest', $Path)
    return [pscustomobject]@{ Ok = ($v.ExitCode -eq 0 -and $v.Output -match '"ok"\s*:\s*true'); Output = $v.Output }
}

function Verify-Feed([string]$SourceName, [string]$RawBaseUrl) {
    Log ("=== feed verification: {0} ===" -f $SourceName)
    foreach ($name in @('update-stable.json', 'update-dev.json')) {
        $url = ($RawBaseUrl.TrimEnd('/') + '/' + $name)
        $manifestPath = Join-Path $WorkDir ("{0}-{1}" -f $SourceName, $name)
        try { Get-Raw $url $manifestPath }
        catch { Check $false ("{0}/{1}: download failed ({2})" -f $SourceName, $name, $_.Exception.Message); continue }
        $m = Get-Content -LiteralPath $manifestPath -Raw -Encoding UTF8 | ConvertFrom-Json
        $verify = Verify-Manifest $manifestPath
        Log ("  {0}: version={1} keyId={2} expiresUtc={3} signature={4}" -f $name, $m.version, $m.keyId, $m.expiresUtc,
            $(if ($m.signature) { 'present' } else { 'MISSING' }))
        if (-not $verify.Ok) { Log ("  verify-manifest output: " + $verify.Output) }
        Check $verify.Ok ("{0}/{1}: Ed25519 manifest signature verifies with the pinned key" -f $SourceName, $name)
        if (-not $verify.Ok) { continue }

        $assetPath = Join-Path $WorkDir ("{0}-{1}.exe" -f $SourceName, $name)
        try {
            Get-Raw ([string]$m.url) $assetPath
        } catch {
            Check $false ("{0}/{1}: installer download failed ({2})" -f $SourceName, $name, $_.Exception.Message)
            continue
        }
        $hash = (Get-FileHash -LiteralPath $assetPath -Algorithm SHA256).Hash.ToLowerInvariant()
        $size = (Get-Item -LiteralPath $assetPath).Length
        Log ("  asset: {0} size={1} sha256={2}" -f ([string]$m.url), $size, $hash)
        Check ($hash -eq ([string]$m.sha256).ToLowerInvariant()) ("{0}/{1}: installer SHA-256 matches the signed manifest" -f $SourceName, $name)
        Check ($size -eq [long]$m.size) ("{0}/{1}: installer size matches the signed manifest" -f $SourceName, $name)
        Check ([string]$m.url -match ('releases/download/v' + [regex]::Escape(([string]$m.version)) + '/')) ("{0}/{1}: signed asset URL points at the matching version" -f $SourceName, $name)

        $shaUrl = ([string]$m.url) + '.sha256'
        try {
            $shaText = Get-RawText $shaUrl
            $firstToken = (($shaText.Trim() -split '\s+')[0]).ToLowerInvariant()
            Check ($firstToken -eq $hash) ("{0}/{1}: published .sha256 asset matches the signed manifest hash" -f $SourceName, $name)
        } catch {
            Note ("{0}/{1}: .sha256 asset not reachable ({2})" -f $SourceName, $name, $_.Exception.Message)
        }

        # Signed provenance (added after v2.5.10): binds the installer hash to a source commit.
        $provUrl = ([string]$m.url) + '.provenance.json'
        $provSigUrl = $provUrl + '.sig.json'
        $provPath = Join-Path $WorkDir ("{0}-{1}.provenance.json" -f $SourceName, $name)
        $provSigPath = $provPath + '.sig.json'
        try {
            Get-Raw $provUrl $provPath
            Get-Raw $provSigUrl $provSigPath
            $provVerify = Invoke-Cli @('verify-file', $provPath, '--sig', $provSigPath)
            Check ($provVerify.ExitCode -eq 0) ("{0}/{1}: provenance signature verifies with the pinned Ed25519 key" -f $SourceName, $name)
            $prov = Get-Content -LiteralPath $provPath -Raw -Encoding UTF8 | ConvertFrom-Json
            Check ($prov.installerSha256 -eq $hash -and [string]$prov.version -eq [string]$m.version) ("{0}/{1}: signed provenance binds the installer hash and version" -f $SourceName, $name)
            if ([string]$m.channel -eq 'stable') {
                Check ($prov.sourceDirty -eq $false) ("{0}/{1}: stable provenance has sourceDirty=false (built from a clean commit)" -f $SourceName, $name)
            }
            Check (-not [string]::IsNullOrWhiteSpace([string]$prov.sourceCommit)) ("{0}/{1}: provenance records a source commit ({2})" -f $SourceName, $name, $prov.sourceCommit)
        } catch {
            Note ("{0}/{1}: no signed provenance asset published for this release ({2})" -f $SourceName, $name, $_.Exception.Message)
        }
        try { Remove-Item -LiteralPath $assetPath -Force -ErrorAction SilentlyContinue } catch { }
    }
}

try {
    Log ("Repository: {0}; mirror: {1}; CLI: {2}" -f $Repo, $MirrorRepo, $CliDll)
    $mainBase = "https://raw.githubusercontent.com/$Repo/main/feed"
    Verify-Feed 'main' $mainBase
    if ($MirrorRepo -and $MirrorRepo -ne $Repo) {
        try { Verify-Feed 'mirror' "https://raw.githubusercontent.com/$MirrorRepo/main/feed" }
        catch { Note ("Mirror feed verification skipped: " + $_.Exception.Message) }
    }

    if ($AllReleases) {
        Log '=== all GitHub releases: installer vs .sha256 asset ==='
        $releases = New-Object System.Collections.Generic.List[object]
        for ($page = 1; $page -le 10; $page++) {
            $batchRaw = Invoke-GitHub -Path ("/repos/$Repo/releases?per_page=100&page=$page")
            $batch = @($batchRaw)
            # Windows PowerShell 5.1 can return the JSON array as a single Object[] value.
            if ($batch.Count -eq 1 -and $batch[0] -is [System.Array]) { $batch = @($batch[0]) }
            if ($batch.Count -eq 0) { break }
            foreach ($r in $batch) { $releases.Add($r) }
            if ($batch.Count -lt 100) { break }
        }
        Log ("found {0} releases" -f $releases.Count)
        $verified = 0; $unverifiable = 0; $failed = 0; $provenanceVerified = 0
        foreach ($release in $releases) {
            if ($release.draft) { continue }
            $tag = [string]$release.tag_name
            # Historic releases use RobloxVPN-Setup-*; ROshield releases use ROshield-Setup-*.
            $installers = @($release.assets | Where-Object { $_.name -match '^(RobloxVPN|ROshield)-Setup-.+\.exe$' })
            if ($installers.Count -eq 0) {
                Note ("release {0}: no installer asset" -f $tag)
                continue
            }
            foreach ($asset in $installers) {
                $shaAsset = $release.assets | Where-Object { $_.name -eq ($asset.name + '.sha256') } | Select-Object -First 1
                if (-not $shaAsset) {
                    $unverifiable++
                    Note ("release {0}: {1} has no .sha256 asset" -f $tag, $asset.name)
                    continue
                }
                $localExe = Join-Path $WorkDir ("release-" + $asset.name)
                $localSha = Join-Path $WorkDir ("release-" + $shaAsset.name)
                try {
                    Get-Raw ([string]$asset.browser_download_url) $localExe
                    Get-Raw ([string]$shaAsset.browser_download_url) $localSha
                    $actual = (Get-FileHash -LiteralPath $localExe -Algorithm SHA256).Hash.ToLowerInvariant()
                    $shaText = (Get-Content -LiteralPath $localSha -Raw -Encoding ASCII).Trim()
                    $expected = (($shaText -split '\s+')[0]).ToLowerInvariant()
                    $sizeOk = ((Get-Item -LiteralPath $localExe).Length -eq [long]$asset.size)
                    $ok = ($actual -eq $expected) -and $sizeOk
                    if ($ok) { $verified++ } else { $failed++ }
                    Check $ok ("release {0}: {1} matches its .sha256 asset ({2} bytes)" -f $tag, $asset.name, $asset.size)
                    Log ("  {0}: hash={1} sha256Asset={2} match={3}" -f $tag, $actual, $expected, $ok)

                    $provAsset = $release.assets | Where-Object { $_.name -eq ($asset.name + '.provenance.json') } | Select-Object -First 1
                    $sigAsset = $release.assets | Where-Object { $_.name -eq ($asset.name + '.provenance.json.sig.json') } | Select-Object -First 1
                    if ($provAsset -and $sigAsset) {
                        $localProv = Join-Path $WorkDir ("release-" + $provAsset.name)
                        $localSig = Join-Path $WorkDir ("release-" + $sigAsset.name)
                        try {
                            Get-Raw ([string]$provAsset.browser_download_url) $localProv
                            Get-Raw ([string]$sigAsset.browser_download_url) $localSig
                            $pv = Invoke-Cli @('verify-file', $localProv, '--sig', $localSig)
                            $provOk = ($pv.ExitCode -eq 0)
                            if ($provOk) {
                                $prov = Get-Content -LiteralPath $localProv -Raw -Encoding UTF8 | ConvertFrom-Json
                                $provOk = ([string]$prov.installerSha256 -eq $actual -and $prov.sourceDirty -eq $false)
                            }
                            if ($provOk) { $provenanceVerified++ }
                            Check $provOk ("release {0}: signed provenance verifies and binds the installer hash from a clean source commit" -f $tag)
                        } catch {
                            Check $false ("release {0}: provenance verification failed ({1})" -f $tag, $_.Exception.Message)
                        } finally {
                            try { Remove-Item -LiteralPath $localProv, $localSig -Force -ErrorAction SilentlyContinue } catch { }
                        }
                    } else {
                        Note ("release {0}: no signed provenance asset (hash checked against .sha256 only)" -f $tag)
                    }
                } catch {
                    $failed++
                    Check $false ("release {0}: {1} verification failed ({2})" -f $tag, $asset.name, $_.Exception.Message)
                } finally {
                    try { Remove-Item -LiteralPath $localExe, $localSha -Force -ErrorAction SilentlyContinue } catch { }
                }
            }
        }
        Log ("release summary: hashConfirmed={0} provenanceVerified={1} unverifiable={2} failed={3}" -f $verified, $provenanceVerified, $unverifiable, $failed)
        Note 'Historical releases without a signed manifest are NOT provenance-verified (no signed manifest existed before key pinning).'
    }

    Log ("RESULT: {0} ({1} checks, {2} failures, {3} notes)" -f $(if ($script:Failures -eq 0) { 'PASS' } else { 'FAIL' }), $script:Checks, $script:Failures, $script:Notes)
    $summary = [ordered]@{
        generatedUtc = (Get-Date).ToUniversalTime().ToString('yyyy-MM-ddTHH:mm:ssZ')
        repo = $Repo; mirrorRepo = $MirrorRepo; allReleases = [bool]$AllReleases
        checks = $script:Checks; failures = $script:Failures; notes = $script:Notes
        items = $script:Items
    }
    $summary | ConvertTo-Json -Depth 6 | Set-Content -LiteralPath (Join-Path $OutDir 'results.json') -Encoding UTF8
    Log ("Evidence: {0}" -f $OutDir)
}
finally {
    try { Remove-Item -LiteralPath $WorkDir -Recurse -Force -ErrorAction SilentlyContinue } catch { }
}
if ($script:Failures -gt 0) { exit 1 }
exit 0
