param(
    [string]$RemoteName = "origin",
    [string]$BranchName = "owlrec-stable-updates",
    [string]$CommitMessage = ""
)

$ErrorActionPreference = "Stop"
if ($BranchName -cne "owlrec-stable-updates") { throw "Stable releases may only publish the owlrec-stable-updates branch." }

$repoRoot = Split-Path -Parent $PSScriptRoot
$payloadDir = Join-Path $repoRoot "dist\updates-payload"
$manifestFile = Join-Path $payloadDir "manifest.json"
$appProj = Join-Path $repoRoot "src\OwlRec.App\OwlRec.App.csproj"

if (-not (Test-Path $manifestFile)) {
    throw "找不到增量更新清單 $manifestFile，請先執行 scripts/build-release.ps1。"
}

[xml]$projXml = Get-Content $appProj
$appVersion = ($projXml.Project.PropertyGroup | Where-Object { $_.Version } | Select-Object -First 1).Version
if ($appVersion -cnotmatch '^(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)$') { throw 'Invalid TFT host release version.' }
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

    & git -C $tempRepo remote add origin $remoteUrl
    if ($LASTEXITCODE -ne 0) { throw "Cannot configure the updates remote." }
    # Keep previous releases reachable and fail safely if another publisher wins the race.
    $remoteHead = & git -C $tempRepo ls-remote --heads origin "refs/heads/$BranchName"
    if ($LASTEXITCODE -ne 0) { throw "Cannot check the updates branch." }
    if ($remoteHead) {
        & git -C $tempRepo fetch --depth=1 --no-tags --filter=blob:none origin "refs/heads/$BranchName"
        if ($LASTEXITCODE -ne 0) { throw "Cannot fetch the updates branch." }
        & git -C $tempRepo update-ref HEAD FETCH_HEAD
        if ($LASTEXITCODE -ne 0) { throw "Cannot set the previous release as parent." }
    }
    & git -C $tempRepo add -A
    if ($LASTEXITCODE -ne 0) { throw "Cannot stage the updates payload." }

    # The base payload and latest alias replace the previous tree, but exact
    # host archives are immutable. Restore only that directory in the index,
    # then re-add the two verified files for this new host from disk.
    $hostArchive = 'plugins/tft-augments-v2/hosts'
    $newHost = "$hostArchive/$appVersion"
    if ($remoteHead) {
        $previousArchive = & git -C $tempRepo ls-tree --name-only HEAD -- $hostArchive
        if ($LASTEXITCODE -ne 0) { throw 'Cannot inspect the previous TFT Helper host archive.' }
        if ($previousArchive) {
            $alreadyPublished = & git -C $tempRepo ls-tree --name-only HEAD -- $newHost
            if ($LASTEXITCODE -ne 0 -or $alreadyPublished) { throw "TFT Helper package already exists for host $appVersion; refusing to overwrite it." }
            & git -C $tempRepo restore --staged --source=HEAD -- $hostArchive
            if ($LASTEXITCODE -ne 0) { throw 'Cannot retain earlier TFT Helper packages.' }
            & git -C $tempRepo add -- $newHost
            if ($LASTEXITCODE -ne 0) { throw 'Cannot stage the exact current TFT Helper package.' }
        }
    }
    & git -C $tempRepo commit -m $CommitMessage | Out-Null
    if ($LASTEXITCODE -ne 0) { throw "Cannot commit the updates payload." }
    $publishedCommit = (& git -C $tempRepo rev-parse HEAD).Trim();
    if ($LASTEXITCODE -ne 0) { throw "Cannot read the committed updates SHA." }
    & git -C $tempRepo push origin $BranchName

    if ($LASTEXITCODE -ne 0) {
        throw "推送 $BranchName 分支失敗。"
    }
    $confirmed = & git -C $tempRepo ls-remote --exit-code --heads origin "refs/heads/$BranchName"
    if ($LASTEXITCODE -ne 0 -or ($confirmed -split "\s+")[0] -ne $publishedCommit) {
        throw "The verified updates commit is not at the head of the remote branch."
    }
    Write-Host "[Owl.Rec] 已推送增量更新分支 '$BranchName' (v$appVersion)" -ForegroundColor Green
}
finally {
    if ((Test-Path -LiteralPath $tempRepo) -and
        (Resolve-Path -LiteralPath $tempRepo).Path -eq [IO.Path]::GetFullPath($tempRepo) -and
        -not (Get-Item -LiteralPath $tempRepo).LinkType) {
        Remove-Item -LiteralPath $tempRepo -Recurse -Force -ErrorAction SilentlyContinue
    }
}
