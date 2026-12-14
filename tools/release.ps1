param(
    [ValidateSet("major", "minor", "patch")]
    [string]$Bump = "patch",
    [string]$Version,
    [string]$Notes,
    [string]$Owner = "mkerieba",
    [string]$Repo = "HoverTranslate",
    [string]$Token,
    [switch]$Push,
    [switch]$DryRun
)

$ErrorActionPreference = "Stop"
$Root = Split-Path -Parent $PSScriptRoot
$versionPath = Join-Path $Root "VERSION"
$sourcePath = Join-Path $Root "HoverTranslate.cs"
$changelogPath = Join-Path $Root "CHANGELOG.md"

function Bump-Version([string]$current, [string]$part) {
    $p = $current.Split(".")
    $major = [int]$p[0]; $minor = [int]$p[1]; $patch = [int]$p[2]
    switch ($part) {
        "major" { $major++; $minor = 0; $patch = 0 }
        "minor" { $minor++; $patch = 0 }
        "patch" { $patch++ }
    }
    return "$major.$minor.$patch"
}

$current = (Get-Content $versionPath -Raw).Trim()
if ($Version) {
    $new = $Version.Trim().TrimStart("v")
    if ($new -notmatch '^\d+\.\d+\.\d+$') { throw "Invalid version '$new'." }
    if ([version]$new -le [version]$current) { throw "New version $new must be greater than $current." }
} else {
    $new = Bump-Version $current $Bump
}

if (-not $Notes) { $Notes = "HoverTranslate $new" }
$tag = "v$new"

Write-Host "=== HoverTranslate release ===" -ForegroundColor Cyan
Write-Host "Current : $current"
Write-Host "New     : $new"
Write-Host "Tag     : $tag"

if ($DryRun) {
    Write-Host "Dry run: no files will be changed." -ForegroundColor Yellow
    return
}

# --- version files and source ---
$utf8NoBom = New-Object System.Text.UTF8Encoding($false)
$utf8Bom = New-Object System.Text.UTF8Encoding($true)

[System.IO.File]::WriteAllText($versionPath, "$new`r`n", $utf8NoBom)

$src = [System.IO.File]::ReadAllText($sourcePath, [System.Text.Encoding]::UTF8)
$src = [regex]::Replace($src, 'CurrentVersion\s*=\s*"[^"]+"', 'CurrentVersion = "' + $new + '"')
$src = [regex]::Replace($src, 'AssemblyVersion\("[^"]+"\)', 'AssemblyVersion("' + $new + '.0")')
$src = [regex]::Replace($src, 'AssemblyFileVersion\("[^"]+"\)', 'AssemblyFileVersion("' + $new + '.0")')
$src = [regex]::Replace($src, 'AssemblyInformationalVersion\("[^"]+"\)', 'AssemblyInformationalVersion("' + $new + '")')
[System.IO.File]::WriteAllText($sourcePath, $src, $utf8Bom)

# --- changelog ---
$cl = [System.IO.File]::ReadAllText($changelogPath, [System.Text.Encoding]::UTF8)
$date = (Get-Date).ToString("yyyy-MM-dd")
$bulletLines = @()
foreach ($line in ($Notes -split "`r?`n")) {
    $t = $line.Trim()
    if (-not $t) { continue }
    if ($t.StartsWith("- ")) { $bulletLines += $t } else { $bulletLines += "- $t" }
}
$entry = "## [$new] - $date`r`n`r`n" + ($bulletLines -join "`r`n") + "`r`n`r`n"
$idx = $cl.IndexOf("## [")
if ($idx -ge 0) { $cl = $cl.Insert($idx, $entry) } else { $cl += "`r`n$entry" }
[System.IO.File]::WriteAllText($changelogPath, $cl, $utf8NoBom)

# --- build the portable ZIP + update.json ---
& (Join-Path $PSScriptRoot "build-release.ps1") -Version $new -Notes $Notes -Owner $Owner -Repo $Repo
if ($LASTEXITCODE -ne 0) { throw "build-release.ps1 failed." }

$zip = Join-Path $Root "dist\HoverTranslate-$new.zip"
$installer = Join-Path $Root "dist\HoverTranslate-Setup-$new.exe"
$manifest = Join-Path $Root "dist\update.json"

# --- git commit + tag ---
Push-Location $Root
try {
    if (-not $DryRun) {
        git add -A
        $status = git status --porcelain
        if ($status) { git commit -m "Release v$new" | Out-Null }
        $existingTag = git tag -l $tag
        if ($existingTag) { throw "Tag $tag already exists." }
        git tag -a $tag -m "HoverTranslate $tag"
    }

    if ($Push) {
        $branch = (git rev-parse --abbrev-ref HEAD).Trim()
        git push origin $branch
        git push origin $tag
    }
}
finally {
    Pop-Location
}

# --- publish release through the GitHub API (optional) ---
if ($Push) {
    if (-not $Token) { $Token = $env:GITHUB_TOKEN }
    if (-not $Token) {
        Write-Warning "GITHUB_TOKEN is not set. Code and tag were pushed, but the release assets were not uploaded."
        Write-Host "Use the GitHub Actions workflow or set GITHUB_TOKEN and upload:"
        Write-Host "  $zip"
        if (Test-Path $installer) { Write-Host "  $installer" }
        Write-Host "  $manifest"
        return
    }

    $headers = @{
        Authorization = "token $Token"
        "User-Agent" = "HoverTranslate-Release"
        Accept = "application/vnd.github+json"
    }
    $releaseBody = @{
        tag_name = $tag
        target_commitish = $branch
        name = "HoverTranslate $tag"
        body = $Notes
        draft = $false
        prerelease = $false
    } | ConvertTo-Json

    $release = $null
    try {
        $release = Invoke-RestMethod -Uri "https://api.github.com/repos/$Owner/$Repo/releases" -Method Post -Headers $headers -Body $releaseBody -ContentType "application/json"
    } catch {
        Write-Host "Release may already exist; fetching it..." -ForegroundColor Yellow
        $release = Invoke-RestMethod -Uri "https://api.github.com/repos/$Owner/$Repo/releases/tags/$tag" -Headers $headers
    }

    $uploadUrl = $release.upload_url -replace '\{.*\}', ''
    $assetsToUpload = @($zip)
    if (Test-Path $installer) { $assetsToUpload += $installer }
    $assetsToUpload += $manifest
    foreach ($asset in $assetsToUpload) {
        $name = [System.IO.Path]::GetFileName($asset)
        $url = "${uploadUrl}?name=$([uri]::EscapeDataString($name))"
        Write-Host "Uploading $name..." -ForegroundColor Yellow
        Invoke-RestMethod -Uri $url -Method Post -Headers $headers -InFile $asset -ContentType "application/octet-stream" | Out-Null
    }
    Write-Host "Release $tag published." -ForegroundColor Green
}

Write-Host ""
Write-Host "Done." -ForegroundColor Green
Write-Host "ZIP      : $zip"
if (Test-Path $installer) { Write-Host "SETUP    : $installer" }
Write-Host "Manifest : $manifest"
