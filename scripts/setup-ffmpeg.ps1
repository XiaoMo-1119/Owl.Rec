param(
    [switch]$Force
)

$ErrorActionPreference = "Stop"

$repoRoot = Split-Path -Parent $PSScriptRoot
$toolsDir = Join-Path $repoRoot "tools\ffmpeg"
$ffmpegExe = Join-Path $toolsDir "ffmpeg.exe"
$ffprobeExe = Join-Path $toolsDir "ffprobe.exe"

if ((-not $Force) -and (Test-Path $ffmpegExe) -and (Test-Path $ffprobeExe)) {
    Write-Host "[OWLREC] FFmpeg 已存在於 $toolsDir" -ForegroundColor Green
    & $ffmpegExe -version | Select-Object -First 2
    exit 0
}

New-Item -ItemType Directory -Force -Path $toolsDir | Out-Null
$tempDir = Join-Path ([System.IO.Path]::GetTempPath()) ("owlrec_ffmpeg_" + [Guid]::NewGuid().ToString("N"))
New-Item -ItemType Directory -Force -Path $tempDir | Out-Null
$zipPath = Join-Path $tempDir "ffmpeg.zip"

$urls = @(
    "https://www.gyan.dev/ffmpeg/builds/ffmpeg-release-essentials.zip",
    "https://github.com/BtbN/FFmpeg-Builds/releases/download/latest/ffmpeg-master-latest-win64-gpl.zip"
)

$downloaded = $false
foreach ($url in $urls) {
    try {
        Write-Host "[OWLREC] 正在下載 FFmpeg：$url" -ForegroundColor Cyan
        $ProgressPreference = "SilentlyContinue"
        Invoke-WebRequest -Uri $url -OutFile $zipPath -UseBasicParsing -TimeoutSec 180
        if ((Test-Path $zipPath) -and ((Get-Item $zipPath).Length -gt 5MB)) {
            $downloaded = $true
            break
        }
    }
    catch {
        Write-Warning "下載失敗 ($url): $($_.Exception.Message)"
    }
}

if (-not $downloaded) {
    Remove-Item -Recurse -Force $tempDir -ErrorAction SilentlyContinue
    throw "無法從任何來源下載 FFmpeg，請檢查網路連線或手動將 ffmpeg.exe 放到 $toolsDir"
}

try {
    Write-Host "[OWLREC] 正在解壓縮 ffmpeg.exe 與 ffprobe.exe..." -ForegroundColor Cyan
    $extractDir = Join-Path $tempDir "extracted"
    Expand-Archive -Path $zipPath -DestinationPath $extractDir -Force

    $foundFfmpeg = Get-ChildItem -Path $extractDir -Recurse -Filter "ffmpeg.exe" | Select-Object -First 1
    $foundFfprobe = Get-ChildItem -Path $extractDir -Recurse -Filter "ffprobe.exe" | Select-Object -First 1

    if (-not $foundFfmpeg) {
        throw "壓縮檔內找不到 ffmpeg.exe"
    }

    Copy-Item -Path $foundFfmpeg.FullName -Destination $ffmpegExe -Force
    if ($foundFfprobe) {
        Copy-Item -Path $foundFfprobe.FullName -Destination $ffprobeExe -Force
    }

    Write-Host "[OWLREC] FFmpeg 安裝完成：$ffmpegExe" -ForegroundColor Green
    & $ffmpegExe -version | Select-Object -First 2
}
finally {
    Remove-Item -Recurse -Force $tempDir -ErrorAction SilentlyContinue
}
