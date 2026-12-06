param(
    [string]$RemoteName = "origin",
    [string]$BranchName = "updates",
    [string]$CommitMessage = ""
)

$ErrorActionPreference = "Stop"

$repoRoot = Split-Path -Parent $PSScriptRoot
$payloadDir = Join-Path $repoRoot "dist\updates-payload"
$manifestFile = Join-Path $payloadDir "manifest.json"
$appProj = Join-Path $repoRoot "src\OwlRec.App\OwlRec.App.csproj"

if (-not (Test-Path $manifestFile)) {
    throw "找不到增量更新清單 $manifestFile，請先執行 scripts/build-release.ps1。"
}

[xml]$projXml = Get-Content $appProj
$appVersion = ($projXml.Project.PropertyGroup | Where-Object { $_.Version } | Select-Object -First 1).Version
if ([string]::IsNullOrWhiteSpace($CommitMessage)) {
    $CommitMessage = "chore(updates): publish delta payload for v$appVersion"
}

$remoteUrl = (& git -c "safe.directory=$repoRoot" -C $repoRoot remote get-url $RemoteName).Trim()
if ([string]::IsNullOrWhiteSpace($remoteUrl)) {
    throw "無法取得 git remote '$RemoteName' 的 URL。"
}

$tempRepo = Join-Path ([System.IO.Path]::GetTempPath()) ("owlrec-updates-branch-" + [guid]::NewGuid().ToString("N"))
New-Item -ItemType Directory -Force -Path $tempRepo | Out-Null

try {
    Copy-Item -Path (Join-Path $payloadDir "*") -Destination $tempRepo -Recurse -Force
    # Mark all payload files binary (-text) and disable autocrlf so raw.githubusercontent.com preserves exact SHA-256 bytes!
    [System.IO.File]::WriteAllText((Join-Path $tempRepo ".gitattributes"), "* -text`n", [System.Text.UTF8Encoding]::new($false))

    & git -C $tempRepo init --initial-branch=$BranchName | Out-Null
    & git -C $tempRepo config core.autocrlf false | Out-Null
    $userName = (& git -c "safe.directory=$repoRoot" -C $repoRoot config user.name).Trim()
    $userEmail = (& git -c "safe.directory=$repoRoot" -C $repoRoot config user.email).Trim()
    if (-not [string]::IsNullOrWhiteSpace($userName)) {
        & git -C $tempRepo config user.name $userName
    }
    if (-not [string]::IsNullOrWhiteSpace($userEmail)) {
        & git -C $tempRepo config user.email $userEmail
    }

    & git -C $tempRepo add -A
    & git -C $tempRepo commit -m $CommitMessage | Out-Null
    & git -C $tempRepo remote add origin $remoteUrl
    & git -C $tempRepo push --force origin $BranchName

    if ($LASTEXITCODE -ne 0) {
        throw "推送 $BranchName 分支失敗。"
    }
    Write-Host "[Owl.Rec] 已推送增量更新分支 '$BranchName' (v$appVersion)" -ForegroundColor Green
}
finally {
    if (Test-Path $tempRepo) {
        Remove-Item -Recurse -Force $tempRepo -ErrorAction SilentlyContinue
    }
}
