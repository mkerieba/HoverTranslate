param(
    [string]$Version,
    [string]$Notes,
    [string]$OutputDir,
    [string]$Owner = "mkerieba",
    [string]$Repo = "HoverTranslate"
)

$ErrorActionPreference = "Stop"
$Root = Split-Path -Parent $PSScriptRoot
if (-not $OutputDir) { $OutputDir = Join-Path $Root "dist" }
$OutputDir = [System.IO.Path]::GetFullPath($OutputDir)

if (-not $Version) {
    $Version = (Get-Content (Join-Path $Root "VERSION") -Raw).Trim()
}
$Version = $Version.Trim().TrimStart("v")
if ($Version -notmatch '^\d+\.\d+\.\d+$') {
    throw "Invalid version '$Version'. Use MAJOR.MINOR.PATCH (e.g. 1.0.0)."
}

$versionFile = Join-Path $Root "VERSION"
$fileVersion = (Get-Content $versionFile -Raw).Trim()
if ($fileVersion -ne $Version) {
    throw "VERSION file is '$fileVersion' but build requested '$Version'. Run tools\release.ps1 or update VERSION first."
}

$sourcePath = Join-Path $Root "HoverTranslate.cs"
$source = [System.IO.File]::ReadAllText($sourcePath, [System.Text.Encoding]::UTF8)
if ($source -notmatch 'CurrentVersion\s*=\s*"([^"]+)"') {
    throw "Could not find UpdateConfig.CurrentVersion in HoverTranslate.cs"
}
$sourceVersion = $Matches[1]
if ($sourceVersion -ne $Version) {
    throw "HoverTranslate.cs CurrentVersion is '$sourceVersion' but VERSION is '$Version'."
}

if (-not $Notes) {
    $changelog = [System.IO.File]::ReadAllText((Join-Path $Root "CHANGELOG.md"), [System.Text.Encoding]::UTF8)
    $pattern = '(?ms)^##\s*\[' + [regex]::Escape($Version) + '\][^\r\n]*\r?\n(.*?)(?=^##\s*\[|\z)'
    $m = [regex]::Match($changelog, $pattern)
    if ($m.Success) {
        $Notes = $m.Groups[1].Value.Trim()
    } else {
        $Notes = "HoverTranslate $Version"
    }
}

$tag = "v$Version"
$assetName = "HoverTranslate-$Version.zip"
$zipPath = Join-Path $OutputDir $assetName
$manifestPath = Join-Path $OutputDir "update.json"
$notesPath = Join-Path $OutputDir "release-notes.md"
$stage = Join-Path $OutputDir "stage"

Write-Host "=== HoverTranslate release build ===" -ForegroundColor Cyan
Write-Host "Version : $Version"
Write-Host "Tag     : $tag"
Write-Host "Output  : $OutputDir"

if (Test-Path $stage) { Remove-Item $stage -Recurse -Force }
New-Item -ItemType Directory -Path $stage -Force | Out-Null
New-Item -ItemType Directory -Path $OutputDir -Force | Out-Null

# --- compile ---
$csc = Join-Path $env:WINDIR "Microsoft.NET\Framework64\v4.0.30319\csc.exe"
if (-not (Test-Path $csc)) {
    $csc = Join-Path $env:WINDIR "Microsoft.NET\Framework\v4.0.30319\csc.exe"
}
if (-not (Test-Path $csc)) { throw "csc.exe (.NET Framework 4.x) was not found." }

$fw = Split-Path -Parent $csc
$gac = Join-Path $env:WINDIR "Microsoft.NET\assembly\GAC_MSIL"
function Find-Gac([string]$name) {
    $item = Get-ChildItem (Join-Path $gac $name) -Recurse -Filter "*.dll" -ErrorAction SilentlyContinue | Select-Object -First 1
    if (-not $item) { throw "Could not find $name.dll in the GAC." }
    return $item.FullName
}

$refs = @(
    (Join-Path $fw "System.dll"),
    (Join-Path $fw "System.Core.dll"),
    (Join-Path $fw "System.Windows.Forms.dll"),
    (Join-Path $fw "System.Drawing.dll"),
    (Find-Gac "UIAutomationClient"),
    (Find-Gac "UIAutomationTypes"),
    (Find-Gac "WindowsBase"),
    (Join-Path $fw "WPF\PresentationCore.dll"),
    (Join-Path $fw "System.Runtime.WindowsRuntime.dll"),
    (Join-Path $fw "System.Web.Extensions.dll"),
    (Join-Path $fw "System.IO.Compression.dll"),
    (Join-Path $fw "System.IO.Compression.FileSystem.dll")
)

$outExe = Join-Path $stage "HoverTranslate.exe"
$iconArg = "/win32icon:" + (Join-Path $Root "app.ico")
$outArg = "/out:" + $outExe
$cscArgs = @(
    "/nologo",
    "/target:winexe",
    "/platform:x86",
    $iconArg,
    $outArg,
    "/optimize+"
)
foreach ($r in $refs) { $cscArgs += "/r:$r" }
$cscArgs += $sourcePath

Write-Host "Compiling..." -ForegroundColor Yellow
& $csc @cscArgs
if ($LASTEXITCODE -ne 0 -or -not (Test-Path $outExe)) {
    throw "Compilation failed with exit code $LASTEXITCODE."
}

# --- stage runtime files (no source, no local settings) ---
$runtimeFiles = @(
    "enar.txt", "enar_sci.txt", "app.ico", "README.md",
    "start.bat", "LICENSE", "CHANGELOG.md", "VERSION"
)
foreach ($name in $runtimeFiles) {
    $src = Join-Path $Root $name
    if (Test-Path $src) { Copy-Item $src (Join-Path $stage $name) -Force }
}
Copy-Item $outExe (Join-Path $Root "HoverTranslate.exe") -Force

# --- package ---
if (Test-Path $zipPath) { Remove-Item $zipPath -Force }
Write-Host "Packaging..." -ForegroundColor Yellow
Compress-Archive -Path (Join-Path $stage "*") -DestinationPath $zipPath -CompressionLevel Optimal -Force

$sha = (Get-FileHash $zipPath -Algorithm SHA256).Hash.ToLowerInvariant()
$size = (Get-Item $zipPath).Length
$url = "https://github.com/$Owner/$Repo/releases/download/$tag/$assetName"

# --- Windows installer (Inno Setup 6) ---
$installerPath = Join-Path $OutputDir "HoverTranslate-Setup-$Version.exe"
$installerSha = $null
$installerSize = 0
$iscc = $null
$isccCandidates = @(
    (Join-Path ([Environment]::GetFolderPath("ProgramFilesX86")) "Inno Setup 6\ISCC.exe"),
    (Join-Path ([Environment]::GetFolderPath("ProgramFiles")) "Inno Setup 6\ISCC.exe"),
    (Join-Path $Root "tools\InnoSetup\ISCC.exe")
)
foreach ($candidate in $isccCandidates) {
    if ($candidate -and (Test-Path $candidate)) { $iscc = $candidate; break }
}
if (-not $iscc) {
    $cmd = Get-Command iscc.exe -ErrorAction SilentlyContinue
    if ($cmd) { $iscc = $cmd.Source }
}
if ($iscc) {
    Write-Host "Building Windows installer..." -ForegroundColor Yellow
    if (Test-Path $installerPath) { Remove-Item $installerPath -Force }
    & $iscc "/DAppVersion=$Version" "/DOutputDir=$OutputDir" (Join-Path $Root "installer\HoverTranslate.iss")
    if ($LASTEXITCODE -ne 0 -or -not (Test-Path $installerPath)) {
        throw "Inno Setup compilation failed (exit $LASTEXITCODE)."
    }
    $installerSha = (Get-FileHash $installerPath -Algorithm SHA256).Hash.ToLowerInvariant()
    $installerSize = (Get-Item $installerPath).Length
} else {
    Write-Warning "Inno Setup (ISCC.exe) was not found; skipping the Windows installer."
}

$manifest = [ordered]@{
    version = $Version
    tag = $tag
    notes = $Notes
    asset = $assetName
    url = $url
    sha256 = $sha
    size = $size
}
if ($installerSha) {
    $manifest["installer"] = "HoverTranslate-Setup-$Version.exe"
    $manifest["installer_url"] = "https://github.com/$Owner/$Repo/releases/download/$tag/HoverTranslate-Setup-$Version.exe"
    $manifest["installer_sha256"] = $installerSha
    $manifest["installer_size"] = $installerSize
}
$json = $manifest | ConvertTo-Json -Depth 4
$utf8NoBom = New-Object System.Text.UTF8Encoding($false)
[System.IO.File]::WriteAllText($manifestPath, $json, $utf8NoBom)
[System.IO.File]::WriteAllText($notesPath, $Notes, $utf8NoBom)

Write-Host ""
Write-Host "=== Build complete ===" -ForegroundColor Green
Write-Host "EXE      : $outExe"
Write-Host "ZIP      : $zipPath ($size bytes)"
Write-Host "SHA256   : $sha"
if ($installerSha) {
    Write-Host "SETUP    : $installerPath ($installerSize bytes)"
    Write-Host "SETUP SHA: $installerSha"
}
Write-Host "Manifest : $manifestPath"
Write-Host "Notes    : $notesPath"
Write-Host ""
Write-Host "Assets to upload:"
Write-Host "  $zipPath"
if ($installerSha) { Write-Host "  $installerPath" }
Write-Host "  $manifestPath"
