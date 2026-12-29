#Requires -Version 5.1
<#
.SYNOPSIS
    Builds one Roblox VPN version and publishes it to the public GitHub update channel.

.DESCRIPTION
    One command does everything a release needs:
      1. Builds installer + manifest (build\package.ps1) with the manifest pointing at the
         GitHub release asset URL.
      2. Creates the public GitHub repository if it does not exist yet (it only holds the
         installers, the manifest feed and a short README - no source code, no secrets).
      3. Creates (or reuses) the GitHub Release for this version and uploads the installer
         and its .sha256 file.
      4. Commits the channel manifest (feed\update-stable.json or feed\update-dev.json) to the
         default branch. Every installed copy of the app checks this raw file automatically
         (the URL is built into the app), so users need no settings and no OneDrive folder.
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
    [string]$Repo = 'hep9/RobloxVPN-Releases',
    [string]$Token = '',
    [switch]$SkipBuild,
    [switch]$SkipVerify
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
$installer = Join-Path $outputDir "RobloxVPN-Setup-$displayVersion.exe"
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

$script:github = [System.Net.Http.HttpClient]::new()
$script:github.Timeout = [TimeSpan]::FromMinutes(10)
$script:github.DefaultRequestHeaders.UserAgent.ParseAdd('RobloxVPN-Publisher/1.0')
$script:github.DefaultRequestHeaders.Authorization =
    [System.Net.Http.Headers.AuthenticationHeaderValue]::new('Bearer', $Token)
$script:anonymous = [System.Net.Http.HttpClient]::new()
$script:anonymous.Timeout = [TimeSpan]::FromMinutes(5)
$script:anonymous.DefaultRequestHeaders.UserAgent.ParseAdd('RobloxVPN-Publisher/1.0')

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
    param([string]$RepoPath, [string]$Text, [string]$Message, [string]$Branch)
    $existing = Invoke-GitHub -Method GET -Path "/repos/$Repo/contents/$RepoPath`?ref=$Branch" -AllowNotFound
    $body = @{
        message = $Message
        content = [Convert]::ToBase64String([System.Text.Encoding]::UTF8.GetBytes($Text))
        branch  = $Branch
    }
    if ($existing) { $body.sha = $existing.sha }
    Invoke-GitHub -Method PUT -Path "/repos/$Repo/contents/$RepoPath" -Body $body | Out-Null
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
Write-Output "Prepared $displayVersion ($Channel): $([math]::Round((Get-Item -LiteralPath $installer).Length / 1MB, 1)) MB, SHA256 $expectedSha"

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
        description = 'Roblox VPN public updates: installer releases and update feed. Open-source code: https://github.com/hep9/RobloxVPN'
        private     = $false
        auto_init   = $true
        has_issues  = $false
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
$releaseBody = if ([string]::IsNullOrWhiteSpace($Notes)) { "Roblox VPN $displayVersion" } else { $Notes }
$release = Invoke-GitHub -Method GET -Path "/repos/$Repo/releases/tags/$tag" -AllowNotFound
if (-not $release) {
    $release = Invoke-GitHub -Method POST -Path "/repos/$Repo/releases" -Body @{
        tag_name         = $tag
        target_commitish = 'main'
        name             = "Roblox VPN $displayVersion"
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

# --- 4. Publish the channel manifest feed --------------------------------------------------
Set-RepoFile -RepoPath $feedRepoPath -Text $manifestText -Branch $defaultBranch `
    -Message "Publish Roblox VPN $displayVersion ($Channel)"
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

$readmePath = 'README.md'
try {
    $existingReadme = Invoke-GitHub -Method GET -Path "/repos/$Repo/contents/$readmePath`?ref=$defaultBranch" -AllowNotFound
    $readme = @'
# Roblox VPN — التحديثات والتنزيل

هذا المستودع عام ويحتوي فقط على مثبّتات برنامج **Roblox VPN** وملفات التحديث. لا يحتوي على
كود المصدر ولا على أي مفاتيح VPN أو أسرار.

- كود المصدر المفتوح (رخصة MIT): https://github.com/hep9/RobloxVPN

## التثبيت لأول مرة

1. افتح [أحدث إصدار مستقر](../../releases/latest).
2. نزّل ملف `RobloxVPN-Setup-x.y.z.exe` وشغّله (يتطلب صلاحيات المدير).
   إن ظهر تحذير SmartScreen لأن المثبّت غير موقّع رقمياً: اختر **More info → Run anyway**.
3. اتبع معالج الإعداد داخل البرنامج.

## التحديثات تلقائية

بعد التثبيت يفحص البرنامج هذه القناة تلقائياً كل دقيقة تقريباً، وعند صدور إصدار جديد يظهر
داخل التطبيق إشعار مختصر «يوجد تحديث جديد» مع زرّي **تحديث الآن** و**لاحقاً**. لا يحتاج
المستخدم إلى أي إعداد أو ملفات تحديث يدوية.

- التحديث لا يبدأ إلا إذا كان المستخدم في الخمول (لا جلسة Roblox/VPN نشطة).
- يتم التحقق من بصمة SHA-256 للمثبّت قبل التثبيت.
- ملفات التحديث لكل قناة: `feed/update-stable.json` (الإصدارات المستقرة) و
  `feed/update-dev.json` (إصدارات التطوير التجريبية).
'@
    $needsReadme = $true
    if ($existingReadme) {
        try {
            $currentReadme = [System.Text.Encoding]::UTF8.GetString(
                [System.Convert]::FromBase64String(($existingReadme.content -replace '\s', '')))
            $normalize = { param($text) ($text -replace "`r`n", "`n").Trim() }
            if ((& $normalize $currentReadme) -eq (& $normalize $readme)) { $needsReadme = $false }
        }
        catch {
            # If the existing README cannot be decoded, rewrite it below.
        }
    }
    if ($needsReadme) {
        Set-RepoFile -RepoPath $readmePath -Text $readme -Branch $defaultBranch `
            -Message 'Update install and automatic-update instructions'
        Write-Output 'Updated README.md with install/update instructions.'
    }
}
catch {
    Write-Warning "Could not check/add README.md: $($_.Exception.Message)"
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
Write-Output "Published Roblox VPN $displayVersion ($Channel)"
Write-Output "Release page : https://github.com/$Repo/releases/tag/$tag"
Write-Output "Installer    : $expectedUrl"
Write-Output "Manifest     : $rawUrl"
Write-Output "SHA256       : $expectedSha"
if ($Channel -eq 'dev') {
    Write-Output 'Dev channel: only development builds (version ends with -dev) are notified.'
}
else {
    Write-Output "Stable channel download link for users: https://github.com/$Repo/releases/latest"
}
Write-Output 'Installed apps on this channel see "يوجد تحديث جديد" within about a minute (60s poll).'
exit 0
