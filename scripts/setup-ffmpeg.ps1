param(
    [switch]$Force,
    [string]$ArchivePath = ""
)

$ErrorActionPreference = "Stop"
$ProgressPreference = "SilentlyContinue"

$repoRoot = Split-Path -Parent $PSScriptRoot
$toolsDir = Join-Path $repoRoot "tools\ffmpeg"
$names = @("ffmpeg.exe", "ffprobe.exe", "LICENSE.txt")
$archiveUrl = "https://github.com/GyanD/codexffmpeg/releases/download/9.1/ffmpeg-9.1-essentials_build.zip"
$archiveHash = "b9bbbb3acece000cbeec994f856649354e52c773807841e78908374b24d658fd"

if (-not $Force -and ($names | Where-Object { -not (Test-Path -LiteralPath (Join-Path $toolsDir $_) -PathType Leaf) }).Count -eq 0) {
    Write-Host "[Owl.Rec] FFmpeg and FFprobe already provisioned: $toolsDir"
    return
}

New-Item -ItemType Directory -Force -Path $toolsDir | Out-Null
$stage = Join-Path $toolsDir (".provision-ffmpeg-" + [Guid]::NewGuid().ToString("N"))
New-Item -ItemType Directory -Path $stage | Out-Null
$verifiedStage = (Resolve-Path -LiteralPath $stage).Path
$verifiedTools = (Resolve-Path -LiteralPath $toolsDir).Path.TrimEnd('\')
if (-not $verifiedStage.StartsWith($verifiedTools + '\', [StringComparison]::OrdinalIgnoreCase)) {
    throw "Refused unexpected FFmpeg staging path."
}

$keepStage = $false
try {
    if ([string]::IsNullOrWhiteSpace($ArchivePath)) {
        $ArchivePath = Join-Path $stage "ffmpeg.zip"
        Write-Host "[Owl.Rec] Downloading the pinned FFmpeg 9.1 Essentials build."
        Invoke-WebRequest -Uri $archiveUrl -OutFile $ArchivePath -TimeoutSec 180
    }
    if ((Get-FileHash -LiteralPath $ArchivePath -Algorithm SHA256).Hash -ne $archiveHash) {
        throw "FFmpeg package SHA-256 does not match the pinned Gyan release."
    }

    $zip = [IO.Compression.ZipFile]::OpenRead($ArchivePath)
    try {
        foreach ($name in $names) {
            $entryName = if ($name -eq "LICENSE.txt") { "LICENSE" } else { $name }
            $entry = @($zip.Entries | Where-Object { $_.Name -eq $entryName })
            if ($entry.Count -ne 1 -or $entry[0].Length -le 0) { throw "FFmpeg archive is missing $entryName." }
            [IO.Compression.ZipFileExtensions]::ExtractToFile($entry[0], (Join-Path $stage $name), $false)
        }
    }
    finally { $zip.Dispose() }

    foreach ($tool in "ffmpeg", "ffprobe") {
        $output = @(& (Join-Path $stage "$tool.exe") -version)
        $banner = $output | Select-Object -First 1
        if ($LASTEXITCODE -ne 0 -or $banner -notmatch "^$tool version 9\.1(?:\.0)?-essentials_build-") {
            throw "The verified archive did not supply the expected $tool build."
        }
    }

    $copied = [System.Collections.Generic.List[string]]::new()
    try {
        foreach ($name in $names) {
            $dest = Join-Path $toolsDir $name
            $backup = Join-Path $stage "$name.original"
            if (Test-Path -LiteralPath $dest) {
                [IO.File]::Replace((Join-Path $stage $name), $dest, $backup)
            }
            else {
                [IO.File]::Move((Join-Path $stage $name), $dest)
            }
            $copied.Add($name)
        }
    }
    catch {
        foreach ($name in $copied) {
            $dest = Join-Path $toolsDir $name
            $backup = Join-Path $stage "$name.original"
            try {
                if (Test-Path -LiteralPath $backup) {
                    if (Test-Path -LiteralPath $dest) { [IO.File]::Replace($backup, $dest, $null) }
                    else { [IO.File]::Move($backup, $dest) }
                }
                else { Remove-Item -LiteralPath $dest -Force }
            }
            catch { $keepStage = $true }
        }
        throw
    }
    Write-Host "[Owl.Rec] Provisioned verified FFmpeg 9.1 and FFprobe 9.1."
}
finally {
    if (-not $keepStage -and (Test-Path -LiteralPath $stage) -and
        (Resolve-Path -LiteralPath $stage).Path -eq $verifiedStage -and
        -not (Get-Item -LiteralPath $stage).LinkType) {
        Remove-Item -LiteralPath $stage -Recurse -Force -ErrorAction SilentlyContinue
    }
}
