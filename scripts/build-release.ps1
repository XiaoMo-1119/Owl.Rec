param(
    [switch]$SkipFfmpegDownload,
    [switch]$SkipRestore,
    [switch]$SkipInstaller,
    [switch]$IncludeZip,
    [ValidateSet("none", "patch", "minor", "major")]
    [string]$Bump = "none",
    [bool]$SelfContained = $true
)

$ErrorActionPreference = "Stop"
$ProgressPreference = "SilentlyContinue"

$repoRoot = Split-Path -Parent $PSScriptRoot
$frontendDir = Join-Path $repoRoot "src\frontend"
$appProj = Join-Path $repoRoot "src\OwlRec.App\OwlRec.App.csproj"
$distDir = Join-Path $repoRoot "dist\Owl.Rec"
$releasesDir = Join-Path $repoRoot "dist\releases"
$toolsDir = Join-Path $repoRoot "tools\ffmpeg"
$issPath = Join-Path $repoRoot "installer\Owl.Rec.iss"

if ($Bump -ne "none") {
    & (Join-Path $PSScriptRoot "bump-version.ps1") -Type $Bump | Out-Null
}

# Ensure .isl files have UTF-8 BOM for Inno Setup 6 Unicode loading
foreach ($islName in @("ChineseTraditional.isl", "ChineseSimplified.isl")) {
    $islFile = Join-Path $repoRoot "installer\Languages\$islName"
    if (Test-Path $islFile) {
        $text = [System.IO.File]::ReadAllText($islFile, [System.Text.UTF8Encoding]::new($false))
        [System.IO.File]::WriteAllText($islFile, $text, [System.Text.UTF8Encoding]::new($true))
    }
}

# Read <Version> from OwlRec.App.csproj
[xml]$projXml = Get-Content $appProj
$appVersion = ($projXml.Project.PropertyGroup | Where-Object { $_.Version } | Select-Object -First 1).Version
if ([string]::IsNullOrWhiteSpace($appVersion)) { $appVersion = "2.0.0" }

Write-Host "[Owl.Rec] 目標版本：v$appVersion" -ForegroundColor Cyan

if ((-not $SkipFfmpegDownload) -and (-not (Test-Path (Join-Path $toolsDir "ffmpeg.exe")))) {
    Write-Host "[Owl.Rec] 準備 FFmpeg..." -ForegroundColor Cyan
    & (Join-Path $PSScriptRoot "setup-ffmpeg.ps1")
}

Write-Host "[Owl.Rec] 建置 React 前端..." -ForegroundColor Cyan
Push-Location $frontendDir
try {
    if (-not (Test-Path "node_modules")) {
        npm install
    }
    npx tsc --noEmit
    if ($LASTEXITCODE -ne 0) { throw "TypeScript 檢查失敗" }
    npm run build
    if ($LASTEXITCODE -ne 0) { throw "前端建置失敗" }
}
finally {
    Pop-Location
}

if (Test-Path $distDir) {
    Remove-Item -Recurse -Force $distDir
}
New-Item -ItemType Directory -Force -Path $releasesDir | Out-Null

if (-not $SkipRestore) {
    Write-Host "[Owl.Rec] 還原 NuGet 套件 (win-x64)..." -ForegroundColor Cyan
    dotnet restore $appProj -r win-x64
    if ($LASTEXITCODE -ne 0) { throw "dotnet restore 失敗" }
}

$scFlag = if ($SelfContained) { "true" } else { "false" }
Write-Host "[Owl.Rec] 發行 Owl.Rec (.NET 8 win-x64, SelfContained=$scFlag)..." -ForegroundColor Cyan
$publishArgs = @(
    "publish", $appProj,
    "-c", "Release",
    "-r", "win-x64",
    "--self-contained", $scFlag,
    "--no-restore",
    "-m:1",
    "-p:UseSharedCompilation=false",
    "-o", $distDir
)
if ($SelfContained) {
    $publishArgs += "-p:PublishSingleFile=false"
}
& dotnet @publishArgs
if ($LASTEXITCODE -ne 0) { throw "dotnet publish 失敗" }

if (Test-Path $toolsDir) {
    $distTools = Join-Path $distDir "tools\ffmpeg"
    New-Item -ItemType Directory -Force -Path $distTools | Out-Null
    Copy-Item -Path (Join-Path $toolsDir "*.exe") -Destination $distTools -Force -ErrorAction SilentlyContinue
}

# Always stage full non-ffmpeg app payload for the dedicated `updates` branch so BOTH
# core binaries and any changed managed/runtime dependencies stay hash-verified without zip clutter on Releases
$updatesPayloadRoot = Join-Path $repoRoot "dist\updates-payload"
$updatesFilesDir = Join-Path $updatesPayloadRoot "payload"
if (Test-Path $updatesPayloadRoot) { Remove-Item -Recurse -Force $updatesPayloadRoot }
New-Item -ItemType Directory -Force -Path $updatesFilesDir | Out-Null

Get-ChildItem -Path $distDir -Force | Where-Object {
    -not ($_.PSIsContainer -and $_.Name -ieq "tools")
} | ForEach-Object {
    Copy-Item -Path $_.FullName -Destination (Join-Path $updatesFilesDir $_.Name) -Recurse -Force
}

$deltaItems = @(Get-ChildItem -Path $updatesFilesDir -Recurse -File | ForEach-Object {
    [pscustomobject]@{
        path = $_.FullName.Substring($updatesFilesDir.Length).TrimStart('\', '/').Replace('\', '/')
        size = $_.Length
        sha256 = (Get-FileHash $_.FullName -Algorithm SHA256).Hash
    }
})
$deltaManifest = [ordered]@{
    version = $appVersion
    baseUrl = "https://raw.githubusercontent.com/XiaoMo-1119/Owl.Rec/updates/payload/"
    files = $deltaItems
}
$manifestJson = $deltaManifest | ConvertTo-Json -Depth 4
[System.IO.File]::WriteAllText((Join-Path $updatesPayloadRoot "manifest.json"), $manifestJson, [System.Text.UTF8Encoding]::new($false))
Write-Host "[Owl.Rec] 已生成增量更新清單：$updatesPayloadRoot\manifest.json ($($deltaItems.Count) 個檔案)" -ForegroundColor Cyan

$patchZipPath = $null
$zipPath = $null
if ($IncludeZip) {
    # Optional ZIP outputs (skipped by default — releases ship Setup.exe only)
    $patchStage = Join-Path $releasesDir "_patch_stage"
    if (Test-Path $patchStage) { Remove-Item -Recurse -Force $patchStage }
    New-Item -ItemType Directory -Force -Path $patchStage | Out-Null

    $patchRootFiles = @(
        "OwlRec.exe",
        "OwlRec.dll",
        "OwlRec.Core.dll",
        "OwlRec.deps.json",
        "OwlRec.runtimeconfig.json"
    )
    foreach ($f in $patchRootFiles) {
        $src = Join-Path $distDir $f
        if (Test-Path $src) { Copy-Item -Path $src -Destination $patchStage -Force }
    }
    foreach ($sub in @("Assets", "Config", "wwwroot")) {
        $srcSub = Join-Path $distDir $sub
        if (Test-Path $srcSub) {
            Copy-Item -Path $srcSub -Destination (Join-Path $patchStage $sub) -Recurse -Force
        }
    }

    $manifestItems = Get-ChildItem -Path $patchStage -Recurse -File | ForEach-Object {
        [pscustomobject]@{
            path = $_.FullName.Substring($patchStage.Length).TrimStart('\', '/').Replace('\', '/')
            size = $_.Length
            sha256 = (Get-FileHash $_.FullName -Algorithm SHA256).Hash
        }
    }
    @{ version = $appVersion; files = $manifestItems } | ConvertTo-Json -Depth 4 |
        Set-Content -Path (Join-Path $patchStage "manifest.json") -Encoding UTF8

    $patchZipPath = Join-Path $releasesDir "Owl.Rec-v$appVersion-patch.zip"
    if (Test-Path $patchZipPath) { Remove-Item -Force $patchZipPath }
    Write-Host "[Owl.Rec] 封裝輕量增量更新包：$patchZipPath" -ForegroundColor Cyan
    Compress-Archive -Path (Join-Path $patchStage "*") -DestinationPath $patchZipPath -CompressionLevel Optimal
    Remove-Item -Recurse -Force $patchStage

    $zipPath = Join-Path $releasesDir "Owl.Rec-v$appVersion-win-x64.zip"
    if (Test-Path $zipPath) { Remove-Item -Force $zipPath }
    Write-Host "[Owl.Rec] 封裝免安裝攜帶版 ZIP：$zipPath" -ForegroundColor Cyan
    Compress-Archive -Path (Join-Path $distDir "*") -DestinationPath $zipPath -CompressionLevel Optimal
}

# Compile Inno Setup Installer if ISCC.exe is installed
$setupPath = $null
if (-not $SkipInstaller) {
    $isccCandidates = @(
        (Get-Command "ISCC.exe" -ErrorAction SilentlyContinue | Select-Object -ExpandProperty Source -ErrorAction SilentlyContinue),
        "C:\Program Files (x86)\Inno Setup 6\ISCC.exe",
        "C:\Program Files\Inno Setup 6\ISCC.exe",
        (Join-Path $env:LOCALAPPDATA "Programs\Inno Setup 6\ISCC.exe")
    ) | Where-Object { $_ -and (Test-Path $_) }

    $iscc = $isccCandidates | Select-Object -First 1
    if ($iscc -and (Test-Path $issPath)) {
        Write-Host "[Owl.Rec] 使用 Inno Setup 封裝多語系安裝檔 ($iscc)..." -ForegroundColor Cyan
        & $iscc "/DMyAppVersion=$appVersion" $issPath
        if ($LASTEXITCODE -ne 0) { throw "Inno Setup 編譯失敗" }
        $candidateSetup = Join-Path $releasesDir "Owl.Rec-v$appVersion-Setup.exe"
        if (Test-Path $candidateSetup) { $setupPath = $candidateSetup }
    }
    else {
        Write-Host "[Owl.Rec] 未偵測到 ISCC.exe，略過產生 Setup.exe 安裝檔。" -ForegroundColor Yellow
    }
}

Write-Host ""
Write-Host "=========================================" -ForegroundColor Green
Write-Host " Owl.Rec v$appVersion 封裝完成！" -ForegroundColor Green
Write-Host " 執行檔目錄：$distDir\OwlRec.exe" -ForegroundColor Green
if ($patchZipPath) { Write-Host " 增量更新包：$patchZipPath" -ForegroundColor Green }
if ($zipPath) { Write-Host " 攜帶版 ZIP：$zipPath" -ForegroundColor Green }
if ($setupPath) {
    Write-Host " 安裝檔 EXE：$setupPath" -ForegroundColor Green
}
Write-Host "=========================================" -ForegroundColor Green
