#Requires -Version 5.1
<#
.SYNOPSIS
    Builds one ROshield version and publishes it to the public GitHub repository.

.DESCRIPTION
    One command does everything a release needs:
      1. Builds installer + manifest (build\package.ps1) with the manifest pointing at the
         GitHub release asset URL.
      2. Creates the public GitHub repository if it does not exist yet. The default target is
         the open-source repository (source code + releases + feed in one place).
      3. Creates (or reuses) the GitHub Release for this version and uploads the installer
         and its .sha256 file.
      4. Commits the channel manifest (feed\update-stable.json or feed\update-dev.json) to the
         default branch of the main repository. Every installed copy checks this raw file
         automatically (the URL is built into the app). The legacy mirror repository
         (LegacyRepo) was retired on 2026-12-30 and is only written when -LegacyRepo is
         explicitly passed.
      5. Verifies anonymously that the raw manifest and the release asset are reachable and
         match the built SHA-256.

    Authentication: a GitHub token with the classic "repo" scope (or an equivalent fine-grained
    token with Contents/Releases write). Provide it with -Token, the GITHUB_TOKEN / GH_TOKEN
    environment variable, or set a persistent user variable:
        [Environment]::SetEnvironmentVariable('GITHUB_TOKEN', 'ghp_...', 'User')

.EXAMPLE
    .\build\publish-github.ps1 -Version 2.5.0 -Channel release -Notes "أول إصدار عام"
.EXAMPLE
    .\build\publish-github.ps1 -Version 2.5.1 -Channel dev
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)][string]$Version,
    [ValidateSet('release', 'dev')][string]$Channel = 'release',
    [string]$Notes = '',
    # Repository rename to ROshield is deferred to release time: installed 2.5.18 copies
    # fetch the feed from raw.githubusercontent.com/hep9/RobloxVPN, so the name stays until
    # a ROshield release can carry the new built-in feed URL.
    [string]$Repo = 'hep9/RobloxVPN',
    [string]$LegacyRepo = '',
    [string]$SigningKeyFile = '',
    [string]$SigningKeyId = 'rvpn-26b7af5c',
    [string]$CodeSigningPfx = '',
    [string]$CodeSigningPfxPassword = '',
    [string]$CodeSigningCertThumbprint = '',
    [switch]$MachineStore,
    [string]$TimestampUrl = 'http://timestamp.digicert.com',
    [string]$Token = '',
    [switch]$SkipBuild,
    [switch]$SkipVerify,
    [switch]$AllowDirtyBuild,
    [switch]$AllowUnsignedStable
)

$ErrorActionPreference = 'Stop'
try { [System.Net.ServicePointManager]::SecurityProtocol = [System.Net.ServicePointManager]::SecurityProtocol -bor [System.Net.SecurityProtocolType]::Tls12 } catch { }
Add-Type -AssemblyName System.Net.Http

$root = Split-Path -Parent $PSScriptRoot
$displayVersion = $Version.Trim()
if ($Channel -eq 'dev') {
    if ($displayVersion -notmatch '-') { $displayVersion = "$displayVersion-dev" }
}
elseif ($displayVersion -match '-') {
    throw "A release build cannot have a pre-release suffix: $displayVersion"
}
if ($Repo -notmatch '^[A-Za-z0-9_.-]+/[A-Za-z0-9_.-]+$') {
    throw "Repo must look like owner/name, got: $Repo"
}
$owner, $repoName = $Repo -split '/', 2
$tag = "v$displayVersion"
$outputDir = Join-Path $root $(if ($Channel -eq 'dev') { 'dist\dev' } else { 'dist\release' })
$installer = Join-Path $outputDir "ROshield-Setup-$displayVersion.exe"
$manifestName = if ($Channel -eq 'dev') { 'update-dev.json' } else { 'update-stable.json' }
$manifestPath = Join-Path $outputDir $manifestName
$feedRepoPath = "feed/$manifestName"

if (-not $Token) { $Token = $env:GITHUB_TOKEN }
if (-not $Token) { $Token = $env:GH_TOKEN }
if (-not $Token) { $Token = [Environment]::GetEnvironmentVariable('GITHUB_TOKEN', 'User') }
if (-not $Token) {
    throw @'
GitHub token not found. Create a classic Personal Access Token with the "repo" scope at
https://github.com/settings/tokens and make it available once:

    [Environment]::SetEnvironmentVariable('GITHUB_TOKEN', 'ghp_...', 'User')

Then open a new terminal (or run the script again). The token is not stored by this project.
'@
}
$Token = $Token.Trim()

if ([string]::IsNullOrWhiteSpace($SigningKeyFile)) { $SigningKeyFile = $env:ROBLOX_VPN_SIGNING_KEY }
if ([string]::IsNullOrWhiteSpace($SigningKeyFile) -or -not (Test-Path -LiteralPath $SigningKeyFile -PathType Leaf)) {
    throw @'
An Ed25519 update-signing key is required. Pass -SigningKeyFile with either a PKCS#8 PEM or
a Windows CNG-protected blob (created by "RobloxVpn.Cli.exe protect-signing-key"), both
outside the repo, or set the ROBLOX_VPN_SIGNING_KEY environment variable. The private key
must never be stored in the repository or in CI artifacts. See docs/UPDATE_SIGNING.md.
'@
}
$SigningKeyFile = [System.IO.Path]::GetFullPath($SigningKeyFile)
$rootFull = [System.IO.Path]::GetFullPath($root).TrimEnd('\') + '\'
if ($SigningKeyFile.StartsWith($rootFull, [System.StringComparison]::OrdinalIgnoreCase)) {
    throw 'The update signing key must be stored outside the repository.'
}
$keyIsCngBlob = $false
try {
    $keyHead = Get-Content -LiteralPath $SigningKeyFile -Raw -Encoding UTF8
    if ($keyHead.TrimStart().StartsWith('{') -and $keyHead -match 'RobloxVPN-CNG-Key-v1') {
        $keyIsCngBlob = $true
    }
} catch { }

$hasCodeSigning = (-not [string]::IsNullOrWhiteSpace($CodeSigningPfx)) -or
                  (-not [string]::IsNullOrWhiteSpace($CodeSigningCertThumbprint))
if ($Channel -eq 'release' -and -not $hasCodeSigning) {
    if (-not $AllowUnsignedStable) {
        throw @'
Stable (release channel) builds must be Authenticode signed. Pass
  -CodeSigningPfx <path to .pfx> -CodeSigningPfxPassword <password>
or
  -CodeSigningCertThumbprint <thumbprint> (install the certificate in CurrentUser\My, or add -MachineStore for LocalMachine\My).
Pass -AllowUnsignedStable only when the maintainer explicitly accepts an unsigned stable
release (for example before a CA-issued certificate is available). Dev builds may remain
unsigned.
'@
    }
    Write-Warning 'Publishing an unsigned STABLE release because -AllowUnsignedStable was explicitly passed. The Ed25519-signed manifest + provenance still protect integrity, but SmartScreen will not show a verified publisher.'
}

$script:github = [System.Net.Http.HttpClient]::new()
$script:github.Timeout = [TimeSpan]::FromMinutes(10)
$script:github.DefaultRequestHeaders.UserAgent.ParseAdd('ROshield-Publisher/1.0')
$script:github.DefaultRequestHeaders.Authorization =
    [System.Net.Http.Headers.AuthenticationHeaderValue]::new('Bearer', $Token)
$script:anonymous = [System.Net.Http.HttpClient]::new()
$script:anonymous.Timeout = [TimeSpan]::FromMinutes(5)
$script:anonymous.DefaultRequestHeaders.UserAgent.ParseAdd('ROshield-Publisher/1.0')

function Invoke-GitHub {
    param(
        [string]$Method,
        [string]$Path,
        $Body = $null,
        [switch]$AllowNotFound,
        [switch]$Anonymous
    )
    $url = if ($Path -match '^https?://') { $Path } else { "https://api.github.com$Path" }
    $request = [System.Net.Http.HttpRequestMessage]::new([System.Net.Http.HttpMethod]::new($Method), $url)
    $request.Headers.Accept.ParseAdd('application/vnd.github+json')
    if ($null -ne $Body) {
        $json = if ($Body -is [string]) { $Body } else { $Body | ConvertTo-Json -Depth 10 -Compress }
        $request.Content = [System.Net.Http.StringContent]::new(
            $json, [System.Text.Encoding]::UTF8, 'application/json')
    }
    $client = if ($Anonymous) { $script:anonymous } else { $script:github }
    $response = $client.SendAsync($request).GetAwaiter().GetResult()
    $text = $response.Content.ReadAsStringAsync().GetAwaiter().GetResult()
    if ($AllowNotFound -and $response.StatusCode -eq [System.Net.HttpStatusCode]::NotFound) { return $null }
    if (-not $response.IsSuccessStatusCode) {
        throw "$Method $url failed ($([int]$response.StatusCode)): $text"
    }
    if ([string]::IsNullOrWhiteSpace($text)) { return $null }
    return $text | ConvertFrom-Json
}

function Set-RepoFile {
    param([string]$RepoPath, [string]$Text, [string]$Message, [string]$Branch, [string]$TargetRepo = $Repo)
    $existing = Invoke-GitHub -Method GET -Path "/repos/$TargetRepo/contents/$RepoPath`?ref=$Branch" -AllowNotFound
    $body = @{
        message = $Message
        content = [Convert]::ToBase64String([System.Text.Encoding]::UTF8.GetBytes($Text))
        branch  = $Branch
    }
    if ($existing) { $body.sha = $existing.sha }
    Invoke-GitHub -Method PUT -Path "/repos/$TargetRepo/contents/$RepoPath" -Body $body | Out-Null
}

# --- 1. Build -----------------------------------------------------------------------------
if (-not $SkipBuild) {
    $packageScript = Join-Path $PSScriptRoot 'package.ps1'
    $feedBaseUrl = "https://github.com/$Repo/releases/download/$tag"
    $arguments = @(
        '-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', $packageScript,
        '-Version', $displayVersion, '-Channel', $Channel, '-FeedBaseUrl', $feedBaseUrl
    )
    if (-not [string]::IsNullOrWhiteSpace($Notes)) {
        $arguments += @('-Notes', $Notes)
    }
    if ($hasCodeSigning) {
        $arguments += @('-RequireCodeSigning')
        if (-not [string]::IsNullOrWhiteSpace($CodeSigningPfx)) {
            $arguments += @('-CodeSigningPfx', $CodeSigningPfx, '-CodeSigningPfxPassword', $CodeSigningPfxPassword)
        } else {
            $arguments += @('-CodeSigningCertThumbprint', $CodeSigningCertThumbprint)
        }
        if ($MachineStore) { $arguments += @('-MachineStore') }
        $arguments += @('-TimestampUrl', $TimestampUrl)
    }
    elseif ($Channel -eq 'release' -and $AllowUnsignedStable) {
        Write-Warning 'Publishing an unsigned STABLE build (explicit -AllowUnsignedStable).'
    }
    elseif ($Channel -ne 'release') {
        Write-Warning 'Publishing an unsigned dev build (no Authenticode certificate supplied). Do not use this for a stable release.'
    }
    & powershell.exe @arguments
    if ($LASTEXITCODE -ne 0) {
        throw "Package build failed with exit code $LASTEXITCODE."
    }
}

foreach ($required in @($installer, ($installer + '.sha256'), $manifestPath)) {
    if (-not (Test-Path -LiteralPath $required)) {
        throw "Build output is missing: $required"
    }
}

$installerSignature = Get-AuthenticodeSignature -LiteralPath $installer
if ($Channel -eq 'release') {
    if ($installerSignature.Status -ne 'Valid') {
        if (-not $AllowUnsignedStable) {
            throw "Stable release installer is not validly Authenticode signed: $($installerSignature.Status) - $($installerSignature.StatusMessage). Refusing to publish without -AllowUnsignedStable."
        }
        Write-Warning 'Stable installer is NOT Authenticode signed (explicit -AllowUnsignedStable); publishing with the signed Ed25519 manifest and provenance only.'
    }
    else {
        Write-Output ("Installer Authenticode signature valid: {0}" -f $installerSignature.SignerCertificate.Subject)
    }
} elseif ($installerSignature.Status -ne 'Valid') {
    Write-Warning 'Dev installer is not Authenticode signed (allowed for dev builds).'
}

$expectedSha = (Get-FileHash -LiteralPath $installer -Algorithm SHA256).Hash.ToLowerInvariant()
$expectedUrl = "https://github.com/$Repo/releases/download/$tag/$(Split-Path -Leaf $installer)"
$manifestText = (Get-Content -LiteralPath $manifestPath -Raw -Encoding UTF8).TrimStart([char]0xFEFF)
$parsed = $manifestText | ConvertFrom-Json
if ($parsed.version -ne $displayVersion) {
    throw "Manifest version '$($parsed.version)' does not match '$displayVersion'. Rebuild without -SkipBuild."
}
if ($parsed.url -ne $expectedUrl) {
    throw "Manifest url is '$($parsed.url)' but must be '$expectedUrl'. Rebuild without -SkipBuild."
}
if ($parsed.sha256 -ne $expectedSha) {
    throw 'Manifest sha256 does not match the built installer.'
}

# Sign the manifest with the pinned Ed25519 key (private key stays outside the repository),
# then verify the signature before anything is uploaded or committed.
$cliDll = Join-Path $root 'stage\app\Cli\RobloxVpn.Cli.dll'
if (-not (Test-Path -LiteralPath $cliDll)) {
    $cliDll = Join-Path $root 'src\RobloxVpn.Cli\bin\Release\net10.0-windows\RobloxVpn.Cli.dll'
}
if (-not (Test-Path -LiteralPath $cliDll)) {
    throw "Built CLI not found: $cliDll. Build the solution with the .NET 10 SDK first."
}
$signArguments = @($cliDll, 'sign-manifest', $manifestPath)
if ($keyIsCngBlob) { $signArguments += @('--cng-blob', $SigningKeyFile) }
else { $signArguments += @('--key', $SigningKeyFile) }
$signArguments += @('--key-id', $SigningKeyId, '--days', '180')
& dotnet @signArguments | Out-Null
if ($LASTEXITCODE -ne 0) { throw "Signing the update manifest failed (exit $LASTEXITCODE)." }
$verifyOutput = & dotnet $cliDll verify-manifest $manifestPath
if ($LASTEXITCODE -ne 0) { throw "Signed manifest verification failed: $verifyOutput" }
$manifestText = (Get-Content -LiteralPath $manifestPath -Raw -Encoding UTF8).TrimStart([char]0xFEFF)
$parsed = $manifestText | ConvertFrom-Json
if ($parsed.version -ne $displayVersion -or $parsed.sha256 -ne $expectedSha -or
    $parsed.url -ne $expectedUrl -or [string]::IsNullOrWhiteSpace($parsed.signature)) {
    throw 'Signed manifest content changed unexpectedly.'
}
Write-Output "Manifest signed with key $($parsed.keyId), expires $($parsed.expiresUtc)."
Write-Output "Prepared $displayVersion ($Channel): $([math]::Round((Get-Item -LiteralPath $installer).Length / 1MB, 1)) MB, SHA256 $expectedSha"

# --- 1b. Sign the release provenance -------------------------------------------------------
$provenancePath = $installer + '.provenance.json'
$provenanceSigPath = $provenancePath + '.sig.json'
if (-not (Test-Path -LiteralPath $provenancePath)) {
    throw "Build output is missing the provenance file: $provenancePath. Rebuild with build\package.ps1."
}
$provenance = Get-Content -LiteralPath $provenancePath -Raw -Encoding UTF8 | ConvertFrom-Json
if ($provenance.version -ne $displayVersion -or
    $provenance.installerSha256 -ne $expectedSha -or
    $provenance.installer -ne (Split-Path -Leaf $installer)) {
    throw 'Provenance does not match the built installer/version. Rebuild without -SkipBuild.'
}
if ($provenance.sourceDirty -eq $true -and -not $AllowDirtyBuild) {
    throw 'Refusing to publish a build made from a dirty working tree. Commit the exact reviewed source, rebuild, or pass -AllowDirtyBuild for a non-stable test publish.'
}
$currentHead = ((& git -C $root rev-parse HEAD 2>$null | Select-Object -First 1) + '').Trim()
if ([string]::IsNullOrWhiteSpace($currentHead) -or $provenance.sourceCommit -ne $currentHead) {
    throw "Provenance sourceCommit '$($provenance.sourceCommit)' does not match current HEAD '$currentHead'. Rebuild from the reviewed commit."
}
$signFileArguments = @($cliDll, 'sign-file', $provenancePath)
if ($keyIsCngBlob) { $signFileArguments += @('--cng-blob', $SigningKeyFile) }
else { $signFileArguments += @('--key', $SigningKeyFile) }
$signFileArguments += @('--key-id', $SigningKeyId)
& dotnet @signFileArguments | Out-Null
if ($LASTEXITCODE -ne 0) { throw "Signing the provenance file failed (exit $LASTEXITCODE)." }
$verifyProvenance = & dotnet $cliDll verify-file $provenancePath
if ($LASTEXITCODE -ne 0) { throw "Provenance signature verification failed: $verifyProvenance" }
Write-Output "Provenance signed with key $SigningKeyId (sourceCommit $($provenance.sourceCommit), dirty=$($provenance.sourceDirty))."

# --- 2. Authenticate and make sure the public repo exists ---------------------------------
$user = Invoke-GitHub -Method GET -Path '/user'
Write-Output "Authenticated as GitHub user: $($user.login)"

$repoInfo = Invoke-GitHub -Method GET -Path "/repos/$Repo" -AllowNotFound
if (-not $repoInfo) {
    Write-Output "Repository $Repo not found; creating it publicly..."
    if ($user.login -ine $owner) {
        throw "Repository $Repo does not exist and the authenticated user ($($user.login)) is not '$owner'. Create it manually or pass the right -Repo."
    }
    $repoInfo = Invoke-GitHub -Method POST -Path '/user/repos' -Body @{
        name        = $repoName
        description = 'ROshield — open-source (MIT) Windows sandbox for Roblox: WireGuard + per-account WFP isolation. Source code, releases and update feed.'
        private     = $false
        auto_init   = $true
        has_issues  = $true
        has_wiki    = $false
        has_projects = $false
    }
}
if ($repoInfo.private) {
    throw "Repository $Repo is private. It must be public: installed apps download updates anonymously."
}
$defaultBranch = $repoInfo.default_branch
if (-not $defaultBranch) { $defaultBranch = 'main' }
if ($defaultBranch -ne 'main') {
    Write-Output "Renaming default branch '$defaultBranch' -> 'main' (the app's built-in feed URL uses main)..."
    Invoke-GitHub -Method POST -Path "/repos/$Repo/branches/$defaultBranch/rename" -Body @{ new_name = 'main' } | Out-Null
    $defaultBranch = 'main'
}

# --- 3. Release + assets -------------------------------------------------------------------
$releaseBody = if ([string]::IsNullOrWhiteSpace($Notes)) { "ROshield $displayVersion" } else { $Notes }
$release = Invoke-GitHub -Method GET -Path "/repos/$Repo/releases/tags/$tag" -AllowNotFound
if (-not $release) {
    $release = Invoke-GitHub -Method POST -Path "/repos/$Repo/releases" -Body @{
        tag_name         = $tag
        target_commitish = $defaultBranch
        name             = "ROshield $displayVersion"
        body             = $releaseBody
        draft            = $false
        prerelease       = ($Channel -eq 'dev')
    }
    Write-Output "Created release $tag (id $($release.id))."
}
else {
    $release = Invoke-GitHub -Method PATCH -Path "/repos/$Repo/releases/$($release.id)" -Body @{
        body       = $releaseBody
        prerelease = ($Channel -eq 'dev')
    }
    Write-Output "Release $tag already exists (id $($release.id)); replacing assets."
}

function Send-ReleaseAsset {
    param([long]$ReleaseId, [string]$FilePath)
    $name = Split-Path -Leaf $FilePath
    $current = Invoke-GitHub -Method GET -Path "/repos/$Repo/releases/$ReleaseId/assets" -AllowNotFound
    foreach ($asset in @($current)) {
        if ($asset -and $asset.name -eq $name) {
            Invoke-GitHub -Method DELETE -Path "/repos/$Repo/releases/assets/$($asset.id)" | Out-Null
            Write-Output "  removed previous asset: $name"
        }
    }
    $stream = [System.Net.Http.StreamContent]::new([System.IO.File]::OpenRead($FilePath))
    try {
        $stream.Headers.ContentType = [System.Net.Http.Headers.MediaTypeHeaderValue]::Parse('application/octet-stream')
        $url = "https://uploads.github.com/repos/$Repo/releases/$ReleaseId/assets?name=$([uri]::EscapeDataString($name))"
        $response = $script:github.PostAsync($url, $stream).GetAwaiter().GetResult()
        $text = $response.Content.ReadAsStringAsync().GetAwaiter().GetResult()
        if (-not $response.IsSuccessStatusCode) {
            throw "Uploading $name failed ($([int]$response.StatusCode)): $text"
        }
        $asset = $text | ConvertFrom-Json
        Write-Output "  uploaded $name ($([math]::Round($asset.size / 1MB, 1)) MB)"
    }
    finally {
        $stream.Dispose()
    }
}

Send-ReleaseAsset -ReleaseId $release.id -FilePath $installer
Send-ReleaseAsset -ReleaseId $release.id -FilePath ($installer + '.sha256')
Send-ReleaseAsset -ReleaseId $release.id -FilePath $provenancePath
Send-ReleaseAsset -ReleaseId $release.id -FilePath $provenanceSigPath

# --- 4. Publish the channel manifest feed --------------------------------------------------
Set-RepoFile -RepoPath $feedRepoPath -Text $manifestText -Branch $defaultBranch `
    -Message "Publish ROshield $displayVersion ($Channel)"
# The file in the repository is the source of truth; verify it before waiting on the CDN.
$committedFile = Invoke-GitHub -Method GET -Path "/repos/$Repo/contents/$feedRepoPath`?ref=$defaultBranch"
$committedText = [System.Text.Encoding]::UTF8.GetString(
    [System.Convert]::FromBase64String(($committedFile.content -replace '\s', ''))).TrimStart([char]0xFEFF)
$committedManifest = $committedText | ConvertFrom-Json
if ($committedManifest.version -ne $displayVersion -or
    $committedManifest.sha256 -ne $expectedSha -or
    $committedManifest.url -ne $expectedUrl) {
    throw 'The committed feed file does not match the built manifest.'
}
Write-Output "Updated feed/$manifestName on $defaultBranch (repository content verified)."

# --- 4b. Mirror the manifest to the legacy update-feed repo --------------------------------
$mirrorRawUrl = $null
if (-not [string]::IsNullOrWhiteSpace($LegacyRepo) -and $LegacyRepo -ne $Repo) {
    if ($LegacyRepo -notmatch '^[A-Za-z0-9_.-]+/[A-Za-z0-9_.-]+$') {
        throw "LegacyRepo must look like owner/name, got: $LegacyRepo"
    }
    $legacyInfo = Invoke-GitHub -Method GET -Path "/repos/$LegacyRepo" -AllowNotFound
    if (-not $legacyInfo) {
        Write-Warning "Legacy feed repository $LegacyRepo not found; skipping mirror."
    }
    else {
        $legacyBranch = $legacyInfo.default_branch
        if (-not $legacyBranch) { $legacyBranch = 'main' }
        Set-RepoFile -RepoPath $feedRepoPath -Text $manifestText -Branch $legacyBranch `
            -TargetRepo $LegacyRepo -Message "Mirror Roblox VPN $displayVersion ($Channel) update feed"
        $legacyFile = Invoke-GitHub -Method GET -Path "/repos/$LegacyRepo/contents/$feedRepoPath`?ref=$legacyBranch"
        $legacyText = [System.Text.Encoding]::UTF8.GetString(
            [System.Convert]::FromBase64String(($legacyFile.content -replace '\s', ''))).TrimStart([char]0xFEFF)
        $legacyManifest = $legacyText | ConvertFrom-Json
        if ($legacyManifest.version -ne $displayVersion -or
            $legacyManifest.sha256 -ne $expectedSha -or
            $legacyManifest.url -ne $expectedUrl) {
            throw 'The mirrored legacy feed file does not match the built manifest.'
        }
        $mirrorRawUrl = "https://raw.githubusercontent.com/$LegacyRepo/$legacyBranch/$feedRepoPath"
        Write-Output "Mirrored feed/$manifestName to legacy repo $LegacyRepo (repository content verified)."
    }
}

# --- 5. Anonymous verification -------------------------------------------------------------
$rawUrl = "https://raw.githubusercontent.com/$Repo/$defaultBranch/$feedRepoPath"
if (-not $SkipVerify) {
    # raw.githubusercontent.com sits behind a CDN that keeps the previous file for a few
    # minutes after a commit. Poll anonymously instead of failing on that cache.
    $raw = $null
    for ($attempt = 1; $attempt -le 60; $attempt++) {
        Start-Sleep -Seconds 5
        $stamp = [DateTimeOffset]::UtcNow.ToUnixTimeMilliseconds()
        try {
            $raw = Invoke-GitHub -Method GET -Path "${rawUrl}?t=$stamp" -Anonymous
        }
        catch {
            $raw = $null
        }
        if ($raw -and $raw.version -eq $displayVersion) { break }
        if ($attempt -eq 1) {
            Write-Output 'Raw feed is still cached by the CDN; waiting for it to refresh (up to 5 minutes)...'
        }
    }
    if (-not $raw) { throw "Published manifest could not be fetched anonymously: $rawUrl" }
    if ($raw.version -ne $displayVersion) {
        throw "Published manifest on raw.githubusercontent.com still reports '$($raw.version)' instead of '$displayVersion' after 5 minutes. The repository file is correct; try again in a few minutes."
    }
    if ($raw.sha256 -ne $expectedSha) {
        throw 'Published manifest sha256 does not match the built installer.'
    }
    if ($raw.url -ne $expectedUrl) {
        throw "Published manifest url '$($raw.url)' does not match '$expectedUrl'."
    }

    $assetResponse = $script:anonymous.GetAsync(
        $expectedUrl, [System.Net.Http.HttpCompletionOption]::ResponseHeadersRead).GetAwaiter().GetResult()
    try {
        if (-not $assetResponse.IsSuccessStatusCode) {
            throw "Release asset is not reachable anonymously ($([int]$assetResponse.StatusCode)): $expectedUrl"
        }
    }
    finally {
        $assetResponse.Dispose()
    }
    Write-Output 'Anonymous verification passed: manifest and installer are public and match.'
}

Write-Output ''
Write-Output "Published ROshield $displayVersion ($Channel)"
Write-Output "Release page : https://github.com/$Repo/releases/tag/$tag"
Write-Output "Installer    : $expectedUrl"
Write-Output "Manifest     : $rawUrl"
if ($mirrorRawUrl) { Write-Output "Legacy mirror: $mirrorRawUrl (older installations)" }
Write-Output "SHA256       : $expectedSha"
if ($Channel -eq 'dev') {
    Write-Output 'Dev channel: only development builds (version ends with -dev) are notified.'
}
else {
    Write-Output "Stable channel download link for users: https://github.com/$Repo/releases/latest"
}
Write-Output 'Installed apps on this channel see "يوجد تحديث جديد" within about a minute (60s poll).'
exit 0
