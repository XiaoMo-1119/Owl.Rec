$ErrorActionPreference = "Stop"

$repoRoot = Split-Path -Parent $PSScriptRoot
$ffmpegExe = Join-Path $repoRoot "tools\ffmpeg\ffmpeg.exe"
$frontendDir = Join-Path $repoRoot "src\frontend"
$appProj = Join-Path $repoRoot "src\OwlRec.App\OwlRec.App.csproj"

if (-not (Test-Path $ffmpegExe)) {
    Write-Host "[OWLREC] 尚未找到本地 FFmpeg，開始執行 setup-ffmpeg.ps1..." -ForegroundColor Yellow
    & (Join-Path $PSScriptRoot "setup-ffmpeg.ps1")
}

if (-not (Test-Path (Join-Path $frontendDir "node_modules"))) {
    Write-Host "[OWLREC] 正在安裝前端依賴..." -ForegroundColor Cyan
    Push-Location $frontendDir
    try {
        npm install
    }
    finally {
        Pop-Location
    }
}

Write-Host "[OWLREC] 啟動 Vite 前端開發伺服器 (http://localhost:5173)..." -ForegroundColor Cyan
$viteProc = Start-Process -FilePath "npm" -ArgumentList "run", "dev" -WorkingDirectory $frontendDir -PassThru

try {
    Start-Sleep -Seconds 2
    $env:OWLREC_DEV_URL = "http://localhost:5173"
    Write-Host "[OWLREC] 啟動 OwlRec.App..." -ForegroundColor Green
    dotnet run --project $appProj
}
finally {
    if ($viteProc -and (-not $viteProc.HasExited)) {
        Stop-Process -Id $viteProc.Id -Force -ErrorAction SilentlyContinue
    }
}
