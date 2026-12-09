param(
    [switch]$SkipFfmpegDownload,
    [switch]$SkipRestore,
    [switch]$SkipInstaller,
    [switch]$IncludeZip,
    [string]$InnoCompiler,
    [ValidateSet("none", "patch", "minor", "major")]
    [string]$Bump = "none",
    [bool]$SelfContained = $true
)

$ErrorActionPreference = "Stop"
$ProgressPreference = "SilentlyContinue"

$repoRoot = Split-Path -Parent $PSScriptRoot
$frontendDir = Join-Path $repoRoot "src\frontend"
$appProj = Join-Path $repoRoot "src\OwlRec.App\OwlRec.App.csproj"
$packageDir = Join-Path $repoRoot "dist\Owl.Rec"
$distDir = Join-Path $packageDir "app"
$releasesDir = Join-Path $repoRoot "dist\releases"
$toolsDir = Join-Path $repoRoot "tools\ffmpeg"
$issPath = Join-Path $repoRoot "installer\Owl.Rec.iss"
. (Join-Path $PSScriptRoot 'tft-ui-package.ps1')
$tftUiStage = Join-Path $repoRoot 'dist/tft-ui-package'
function Assert-SafeDistPath([string]$Path) {
    $root = [IO.Path]::GetFullPath((Join-Path $repoRoot 'dist')).TrimEnd('\')
    $full = [IO.Path]::GetFullPath($Path).TrimEnd('\')
    if (!$full.StartsWith($root + '\', [StringComparison]::OrdinalIgnoreCase)) { throw 'Output escapes checkout dist.' }
    $walk = [IO.DirectoryInfo]::new($full)
    while ($null -ne $walk -and !$walk.FullName.Equals($repoRoot, [StringComparison]::OrdinalIgnoreCase)) {
        $item = Get-Item -LiteralPath $walk.FullName -Force -ErrorAction SilentlyContinue
        if ($item -and ($item.Attributes -band [IO.FileAttributes]::ReparsePoint)) { throw "Unsafe linked output: $($walk.FullName)" }
        $walk = $walk.Parent
    }
    if (!$walk) { throw 'Output is not under this checkout.' }
}
function Clear-DistStage([string]$Path) {
    Assert-SafeDistPath $Path
    if (!(Test-Path -LiteralPath $Path)) { return }
    if (!(Test-Path -LiteralPath $Path -PathType Container)) { throw "Expected a staging directory: $Path" }
    $stack = [Collections.Generic.Stack[string]]::new(); $stack.Push($Path)
    while ($stack.Count) {
        foreach ($item in Get-ChildItem -LiteralPath $stack.Pop() -Force -ErrorAction Stop) {
            if ($item.Attributes -band [IO.FileAttributes]::ReparsePoint) { throw "Refusing to clear linked output: $($item.FullName)" }
            if ($item.PSIsContainer) { $stack.Push($item.FullName) }
        }
    }
    Remove-Item -LiteralPath $Path -Recurse -Force -ErrorAction Stop
}
foreach ($p in @($packageDir, $releasesDir, $tftUiStage)) { Assert-SafeDistPath $p }
Clear-DistStage $tftUiStage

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
if ([string]::IsNullOrWhiteSpace($appVersion)) { throw "OwlRec.App.csproj does not specify a release version." }
$null = Get-TftReviewToolPublicKey $repoRoot
if ($env:GITHUB_REF_TYPE -eq 'tag' -and $env:GITHUB_REF_NAME -ne "v$appVersion") {
    throw "GitHub tag '$env:GITHUB_REF_NAME' does not match version v$appVersion."
}

Write-Host "[Owl.Rec] 目標版本：v$appVersion" -ForegroundColor Cyan

$ffmpegBundle = @("ffmpeg.exe", "ffprobe.exe", "LICENSE.txt")
if ((-not $SkipFfmpegDownload) -and ($ffmpegBundle | Where-Object { -not (Test-Path (Join-Path $toolsDir $_)) }).Count -gt 0) {
    Write-Host "[Owl.Rec] 準備 FFmpeg..." -ForegroundColor Cyan
    & (Join-Path $PSScriptRoot "setup-ffmpeg.ps1")
}

Write-Host "[Owl.Rec] 建置 React 前端..." -ForegroundColor Cyan
Push-Location $frontendDir
$previousTftStage = $env:OWLREC_TFT_UI_OUT_DIR
$env:OWLREC_TFT_UI_OUT_DIR = $tftUiStage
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
    $env:OWLREC_TFT_UI_OUT_DIR = $previousTftStage
    Pop-Location
}

if (Test-Path $packageDir) {
    Clear-DistStage $packageDir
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
    "-p:DebugType=none",
    "-p:DebugSymbols=false",
    "-o", $distDir
)
if ($SelfContained) {
    $publishArgs += "-p:PublishSingleFile=false"
}
& dotnet @publishArgs
if ($LASTEXITCODE -ne 0) { throw "dotnet publish 失敗" }

if (Test-Path (Join-Path $toolsDir "ffmpeg.exe")) {
    $distTools = Join-Path $packageDir "tools\ffmpeg"
    New-Item -ItemType Directory -Force -Path $distTools | Out-Null
    foreach ($name in $ffmpegBundle) {
        $source = Join-Path $toolsDir $name
        if (-not (Test-Path -LiteralPath $source -PathType Leaf)) { throw "Incomplete bundled FFmpeg pair: $name" }
        Copy-Item -LiteralPath $source -Destination (Join-Path $distTools $name) -Force
    }
}

# These are API documentation, not files used by the WebView2 runtime.
foreach ($docs in @('Microsoft.Web.WebView2.Core.xml', 'Microsoft.Web.WebView2.WinForms.xml', 'Microsoft.Web.WebView2.Wpf.xml')) {
    [IO.File]::Delete((Join-Path $distDir $docs))
}

# Build optional TFT augment plugin separately for the `updates` branch (never bundled in Setup/patch)
$tftUi = Get-VerifiedTftUiPackage (Join-Path $distDir 'wwwroot') $tftUiStage $appVersion
$pluginProj = Join-Path $repoRoot "src\OwlRec.Plugin.TftAugments\OwlRec.Plugin.TftAugments.csproj"
$pluginStageDir = Join-Path $repoRoot "dist\_plugin_tft_stage"
if (Test-Path $pluginStageDir) { Clear-DistStage $pluginStageDir }
Write-Host "[Owl.Rec] 編譯選用插件 OwlRec.Plugin.TftAugments..." -ForegroundColor Cyan
dotnet build $pluginProj -c Release -m:1 -p:UseSharedCompilation=false -p:DebugType=none -p:DebugSymbols=false "-p:TftUiPackageDir=$($tftUi.Directory)" -p:RequireTftUiPackage=true -o $pluginStageDir
if ($LASTEXITCODE -ne 0) { throw "OwlRec.Plugin.TftAugments 編譯失敗" }

$builtPluginDll = Join-Path $pluginStageDir "OwlRec.Plugin.TftAugments.dll"
if (-not (Test-Path $builtPluginDll)) { throw "找不到編譯後的 $builtPluginDll" }

# Guarantee base install never contains the optional plugin DLL
$unexpectedBasePlugin = Join-Path $distDir "OwlRec.Plugin.TftAugments.dll"
if (Test-Path $unexpectedBasePlugin) { throw "不應將 OwlRec.Plugin.TftAugments.dll 放入主程式安裝包" }

# Always stage full non-ffmpeg app payload for the dedicated `updates` branch so BOTH
# core binaries and any changed managed/runtime dependencies stay hash-verified without zip clutter on Releases
$updatesPayloadRoot = Join-Path $repoRoot "dist\updates-payload"
$updatesFilesDir = Join-Path $updatesPayloadRoot "payload"
if (Test-Path $updatesPayloadRoot) { Clear-DistStage $updatesPayloadRoot }
New-Item -ItemType Directory -Force -Path $updatesFilesDir | Out-Null

$pluginUpdatesDir = Join-Path $updatesPayloadRoot "plugins\tft-augments-v2"
New-Item -ItemType Directory -Force -Path $pluginUpdatesDir | Out-Null
$stagedPluginDll = Join-Path $pluginUpdatesDir "OwlRec.Plugin.TftAugments.dll"
Copy-Item -Path $builtPluginDll -Destination $stagedPluginDll -Force
Clear-DistStage $pluginStageDir

$pluginSha = (Get-FileHash $stagedPluginDll -Algorithm SHA256).Hash
$pluginLen = (Get-Item $stagedPluginDll).Length
# The ordinary user can write the optional cache, but not this file in a
# stock Program Files install. Pin the final DLL here before ANY base channel
# is staged; neither its code nor its UI is bundled with the recorder.
Write-TftModulePin $distDir $pluginSha
$pluginManifest = [ordered]@{
    version = $appVersion
    fileName = "OwlRec.Plugin.TftAugments.dll"
    size = $pluginLen
    sha256 = $pluginSha
    downloadUrl = "https://raw.githubusercontent.com/XiaoMo-1119/Owl.Rec/owlrec-stable-updates/plugins/tft-augments-v2/OwlRec.Plugin.TftAugments.dll"
    uiManifestSha256 = $tftUi.Hash
    compatibleHostVersion = $appVersion
}
[System.IO.File]::WriteAllText((Join-Path $pluginUpdatesDir "manifest.json"), ($pluginManifest | ConvertTo-Json -Depth 3), [System.Text.UTF8Encoding]::new($false))
# Keep the same protected build available even after a newer Owl.Rec version
# takes over the legacy latest alias. Git deduplicates the identical DLL blob.
if ($appVersion -cnotmatch '^(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)$') { throw 'Invalid TFT host release version.' }
$versionedPluginDir = Join-Path $pluginUpdatesDir "hosts/$appVersion"
New-Item -ItemType Directory -Force -Path $versionedPluginDir | Out-Null
Copy-Item -LiteralPath $stagedPluginDll -Destination $versionedPluginDir
$pluginManifest.downloadUrl = "https://raw.githubusercontent.com/XiaoMo-1119/Owl.Rec/owlrec-stable-updates/plugins/tft-augments-v2/hosts/$appVersion/OwlRec.Plugin.TftAugments.dll"
[System.IO.File]::WriteAllText((Join-Path $versionedPluginDir 'manifest.json'), ($pluginManifest | ConvertTo-Json -Depth 3), [System.Text.UTF8Encoding]::new($false))
# The frozen beta branch, not the stable feed, retains the historic v2.9 package.
Write-Host "[Owl.Rec] 已封裝選用插件：$stagedPluginDll ($pluginLen bytes)" -ForegroundColor Cyan

# Keep feed and patch paths relative to the executable. Both old flat clients
# and organized clients can apply them; Setup alone changes the on-disk layout.
$inventory = @(Get-ChildItem -LiteralPath $distDir -File -Recurse -Filter '*.dll' | ForEach-Object {
    (Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256).Hash.ToLowerInvariant() + ' ' +
        [IO.Path]::GetRelativePath($distDir, $_.FullName).Replace('\', '/')
} | Sort-Object)
[IO.File]::WriteAllLines((Join-Path $distDir 'owlrec-managed-dlls.txt'), [string[]]$inventory, [Text.UTF8Encoding]::new($false))
Get-ChildItem -Path $distDir -Force | ForEach-Object {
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
    baseUrl = "https://raw.githubusercontent.com/XiaoMo-1119/Owl.Rec/owlrec-stable-updates/payload/"
    files = $deltaItems
}
$manifestJson = $deltaManifest | ConvertTo-Json -Depth 4
[System.IO.File]::WriteAllText((Join-Path $updatesPayloadRoot "manifest.json"), $manifestJson, [System.Text.UTF8Encoding]::new($false))
Write-Host "[Owl.Rec] 已生成增量更新清單：$updatesPayloadRoot\manifest.json ($($deltaItems.Count) 個檔案)" -ForegroundColor Cyan

# Always generate lightweight incremental -patch.zip alongside Setup.exe on Releases
$patchStage = Join-Path $releasesDir "_patch_stage"
if (Test-Path $patchStage) { Clear-DistStage $patchStage }
New-Item -ItemType Directory -Force -Path $patchStage | Out-Null

# Include the WinRT projection so older installs can use newly targeted capture APIs.
Get-ChildItem -Path $distDir -File | Where-Object {
    $n = $_.Name
    $n -ieq "owlrec-managed-dlls.txt" -or $n -like "OwlRec*" -or (
        $n -notlike "System.*" -and
        $n -notlike "Microsoft.CSharp*" -and
        $n -notlike "Microsoft.VisualBasic*" -and
        $n -notlike "Microsoft.Win32*" -and
        $n -notlike "Presentation*" -and
        $n -notlike "ReachFramework*" -and
        $n -notlike "UIAutomation*" -and
        $n -notlike "WindowsBase*" -and
        $n -notlike "WindowsForms*" -and
        $n -notlike "Accessibility*" -and
        $n -notlike "DirectWrite*" -and
        $n -notlike "PenImc*" -and
        $n -notlike "wpfgfx*" -and
        $n -notlike "coreclr*" -and
        $n -notlike "clr*" -and
        $n -notlike "mscor*" -and
        $n -notlike "netstandard*" -and
        $n -notlike "host*" -and
        $n -notlike "createdump*" -and
        $n -notlike "api-ms-*" -and
        $n -notlike "vcruntime*" -and
        $n -notlike "D3DCompiler*" -and
        $n -notlike "Microsoft.DiaSymReader*" -and
        $n -notlike "*.xml" -and
        $n -notlike "*.pdb"
    )
} | ForEach-Object {
    Copy-Item -Path $_.FullName -Destination $patchStage -Force
}
foreach ($sub in @("Assets", "Config", "wwwroot")) {
    $srcSub = Join-Path $distDir $sub
    if (Test-Path $srcSub) {
        Copy-Item -Path $srcSub -Destination (Join-Path $patchStage $sub) -Recurse -Force
    }
}

$manifestItems = @(Get-ChildItem -Path $patchStage -Recurse -File | ForEach-Object {
    [pscustomobject]@{
        path = $_.FullName.Substring($patchStage.Length).TrimStart('\', '/').Replace('\', '/')
        size = $_.Length
        sha256 = (Get-FileHash $_.FullName -Algorithm SHA256).Hash
    }
})
$patchManifestJson = @{ version = $appVersion; files = $manifestItems } | ConvertTo-Json -Depth 4
[System.IO.File]::WriteAllText((Join-Path $patchStage "manifest.json"), $patchManifestJson, [System.Text.UTF8Encoding]::new($false))

$patchZipPath = Join-Path $releasesDir "Owl.Rec-v$appVersion-patch.zip"
if (Test-Path $patchZipPath) { Remove-Item -Force $patchZipPath }
Write-Host "[Owl.Rec] 封裝輕量增量更新包：$patchZipPath" -ForegroundColor Cyan
Compress-Archive -Path (Join-Path $patchStage "*") -DestinationPath $patchZipPath -CompressionLevel Optimal
Clear-DistStage $patchStage

# This marker is ONLY present in an organized Setup or the same layout's ZIP.
# Do not publish it to old flat clients in either incremental channel.
[IO.File]::WriteAllText((Join-Path $distDir 'owlrec-install-layout.v1'), "app", [Text.UTF8Encoding]::new($false))

$zipPath = $null
if ($IncludeZip) {
    $zipPath = Join-Path $releasesDir "Owl.Rec-v$appVersion-win-x64.zip"
    if (Test-Path $zipPath) { Remove-Item -Force $zipPath }
    Write-Host "[Owl.Rec] 封裝免安裝攜帶版 ZIP：$zipPath" -ForegroundColor Cyan
    Compress-Archive -Path (Join-Path $packageDir "*") -DestinationPath $zipPath -CompressionLevel Optimal
}

# Compile Inno Setup Installer if ISCC.exe is installed
$setupPath = $null
if (-not $SkipInstaller) {
    $isccCandidates = @(
        $InnoCompiler,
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
