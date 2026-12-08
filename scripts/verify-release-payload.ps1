param(
    [Parameter(Mandatory)][string]$Tag,
    [string]$DistDirectory = (Join-Path (Split-Path -Parent $PSScriptRoot) "dist")
)

$ErrorActionPreference = "Stop"
if ($Tag -notmatch '^v\d+\.\d+\.\d+$') { throw "Expected a version tag, got '$Tag'." }
$version = $Tag.Substring(1)
$releaseDir = Join-Path $DistDirectory "releases"
$deltaRoot = Join-Path $DistDirectory "updates-payload"
$setup = Get-Item -LiteralPath (Join-Path $releaseDir "Owl.Rec-$Tag-Setup.exe")
$patch = Get-Item -LiteralPath (Join-Path $releaseDir "Owl.Rec-$Tag-patch.zip")
if ($setup.Length -le 0 -or $patch.Length -le 0) { throw "A required Release asset is empty." }

function Assert-Bytes([string]$Label, [long]$Size, [string]$Sha, $Expected) {
    if ($Size -le 0 -or $Size -ne $Expected.size -or $Sha -ne $Expected.sha256) {
        throw "Size or SHA-256 mismatch: $Label"
    }
}

$delta = Get-Content -Raw -LiteralPath (Join-Path $deltaRoot "manifest.json") | ConvertFrom-Json
if ($delta.version -ne $version) { throw "Delta manifest version does not match $Tag." }
$files = @{}
foreach ($entry in $delta.files) {
    if ($files.ContainsKey($entry.path)) { throw "Duplicate delta path: $($entry.path)" }
    $file = Get-Item -LiteralPath (Join-Path (Join-Path $deltaRoot "payload") $entry.path)
    Assert-Bytes $entry.path $file.Length (Get-FileHash -LiteralPath $file.FullName).Hash $entry
    $files.Add($entry.path, $entry)
}
$required = @("OwlRec.dll", "OwlRec.Core.dll", "OwlRec.exe", "wwwroot/index.html")
foreach ($path in $required) {
    if (-not $files.ContainsKey($path)) { throw "Delta payload missing $path." }
}

$zip = [IO.Compression.ZipFile]::OpenRead($patch.FullName)
try {
    $manifestEntry = $zip.GetEntry("manifest.json")
    if (-not $manifestEntry) { throw "Patch manifest missing." }
    $reader = [IO.StreamReader]::new($manifestEntry.Open())
    try { $patchManifest = $reader.ReadToEnd() | ConvertFrom-Json } finally { $reader.Dispose() }
    if ($patchManifest.version -ne $version) { throw "Patch manifest version does not match $Tag." }
    $patchPaths = @{}
    $zipPaths = @{}
    foreach ($entry in $zip.Entries) {
        $path = $entry.FullName.Replace('\', '/')
        if ($path.EndsWith('/') -or $path -eq "manifest.json") { continue }
        if ($zipPaths.ContainsKey($path)) { throw "Duplicate patch ZIP entry: $path" }
        $zipPaths.Add($path, $entry)
    }
    foreach ($entry in $patchManifest.files) {
        $item = $zipPaths[$entry.path]
        if (-not $item -or -not $files.ContainsKey($entry.path) -or $patchPaths.ContainsKey($entry.path)) {
            throw "Patch file missing, duplicated, or not part of the delta build: $($entry.path)"
        }
        $stream = $item.Open()
        try { $sha = (Get-FileHash -InputStream $stream).Hash } finally { $stream.Dispose() }
        Assert-Bytes "patch $($entry.path)" $item.Length $sha $entry
        Assert-Bytes "patch vs delta $($entry.path)" $item.Length $sha $files[$entry.path]
        $patchPaths.Add($entry.path, $true)
    }
    if ($patchPaths.Count -ne $zipPaths.Count) { throw "Patch contains files missing from its manifest." }
    foreach ($path in $required) {
        if (-not $patchPaths.ContainsKey($path)) { throw "Patch missing $path." }
    }
}
finally { $zip.Dispose() }

$pluginDir = Join-Path $deltaRoot "plugins/tft-augments"
$plugin = Get-Content -Raw -LiteralPath (Join-Path $pluginDir "manifest.json") | ConvertFrom-Json
if ($plugin.version -ne $version -or $plugin.fileName -ne "OwlRec.Plugin.TftAugments.dll") {
    throw "TFT plugin manifest does not match $Tag."
}
$pluginDll = Get-Item -LiteralPath (Join-Path $pluginDir $plugin.fileName)
Assert-Bytes "TFT plugin" $pluginDll.Length (Get-FileHash -LiteralPath $pluginDll.FullName).Hash $plugin

Write-Output "Verified ${Tag}: Setup is present, all $($patchPaths.Count) patch files match the delta build, and the independent TFT plugin matches its manifest."
