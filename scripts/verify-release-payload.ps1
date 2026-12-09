param(
    [Parameter(Mandatory)][string]$Tag,
    [string]$DistDirectory = (Join-Path (Split-Path -Parent $PSScriptRoot) "dist")
)

$ErrorActionPreference = "Stop"
. (Join-Path $PSScriptRoot 'tft-ui-package.ps1')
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
$required = @("OwlRec.dll", "OwlRec.Core.dll", "OwlRec.exe", "wwwroot/index.html", "tft-helper.sha256", "owlrec-managed-dlls.txt")

foreach ($path in $required) {
    if (-not $files.ContainsKey($path)) { throw "Delta payload missing $path." }
}

$setupRoot = Join-Path $DistDirectory 'Owl.Rec'
$installedApp = Join-Path $setupRoot 'app'
$layoutMarker = 'owlrec-install-layout.v1'
if (-not (Test-Path -LiteralPath (Join-Path $installedApp $layoutMarker) -PathType Leaf) -or
    $files.ContainsKey($layoutMarker)) {
    throw 'The organized layout marker must exist only in Setup, not in incremental payloads.'
}
if (@(Get-ChildItem -LiteralPath $setupRoot -File -Filter '*.dll').Count -ne 0 -or
    (Test-Path -LiteralPath (Join-Path $setupRoot 'OwlRec.exe'))) {
    throw 'Setup must not ship loose program files at the installation root.'
}
foreach ($tool in @('ffmpeg.exe', 'ffprobe.exe', 'LICENSE.txt')) {
    if (-not (Test-Path -LiteralPath (Join-Path $setupRoot "tools/ffmpeg/$tool") -PathType Leaf)) {
        throw "Missing Setup FFmpeg tool: $tool"
    }
}
$expectedDlls = @($files.Keys | Where-Object { $_ -like '*.dll' })
$inventory = @(Get-Content -LiteralPath (Join-Path $installedApp 'owlrec-managed-dlls.txt'))
$seen = @{}
foreach ($line in $inventory) {
    if ($line -notmatch '^(?<sha>[a-f0-9]{64}) (?<relative>.+\.dll)$') { throw "Invalid DLL inventory entry: $line" }
    $rel = $Matches.relative
    $sha = $Matches.sha
    if ($seen.ContainsKey($rel) -or -not $files.ContainsKey($rel) -or $files[$rel].sha256 -ne $sha) {
        throw "DLL inventory differs from release delta: $rel"
    }
    $setupDll = Get-Item -LiteralPath (Join-Path $installedApp $rel)
    Assert-Bytes "Setup DLL $rel" $setupDll.Length (Get-FileHash -LiteralPath $setupDll.FullName).Hash $files[$rel]
    $seen.Add($rel, $true)
}
if ($seen.Count -ne $expectedDlls.Count) { throw 'Setup DLL inventory is incomplete.' }

$reviewKey = Get-TftReviewToolPublicKey (Split-Path -Parent $PSScriptRoot)
$baseCore = Get-Item -LiteralPath (Join-Path $DistDirectory 'Owl.Rec/app/OwlRec.Core.dll') -ErrorAction Stop
Assert-Bytes 'TFT Review Tool trust root: Setup Core vs delta' $baseCore.Length (Get-FileHash -LiteralPath $baseCore.FullName).Hash $files['OwlRec.Core.dll']
Assert-TftReviewToolEmbeddedTrust $baseCore.FullName $reviewKey

$tftUi = Get-VerifiedTftUiPackage (Join-Path $DistDirectory 'Owl.Rec/app/wwwroot') (Join-Path $DistDirectory 'tft-ui-package') $version
Assert-TftLegacyUiMigration (Join-Path $DistDirectory 'Owl.Rec/app/wwwroot') (Join-Path (Split-Path -Parent $PSScriptRoot) 'installer/Owl.Rec.iss')
Assert-TftUiBaseInventory (Join-Path $deltaRoot 'payload/wwwroot')
$tftDescriptorPath = 'wwwroot/tft-ui-manifest.json'
if (-not $files.ContainsKey($tftDescriptorPath) -or $files[$tftDescriptorPath].sha256 -ne $tftUi.Hash) {
    throw 'App and delta do not agree on the same-build TFT UI descriptor.'
}
if (@($files.Keys | Where-Object { $_ -match '(^|/)assets/tft-optional/|(^|/)OwlRec\.Plugin\.TftAugments\.dll$' }).Count -gt 0) {
    throw 'Optional TFT files must not be included in the base delta.'
}
if (@(Get-ChildItem -LiteralPath (Join-Path $DistDirectory 'Owl.Rec') -Recurse -File -Filter 'OwlRec.Plugin.TftAugments.dll').Count -gt 0) {
    throw 'Optional TFT DLL must not be included in the Setup source tree.'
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
    if (-not $patchPaths.ContainsKey($tftDescriptorPath)) { throw 'Patch is missing the TFT UI compatibility descriptor.' }
    foreach ($path in $files.Keys | Where-Object { $_ -cmatch '^wwwroot/' }) {
        if (-not $patchPaths.ContainsKey($path)) { throw "Patch missing base web asset $path." }
    }
}
finally { $zip.Dispose() }

$pluginDir = Join-Path $deltaRoot "plugins/tft-augments-v2"
$plugin = Get-Content -Raw -LiteralPath (Join-Path $pluginDir "manifest.json") | ConvertFrom-Json
if ($plugin.version -cne $version -or $plugin.fileName -cne 'OwlRec.Plugin.TftAugments.dll' -or
    $plugin.compatibleHostVersion -cne $version -or $plugin.uiManifestSha256 -ne $tftUi.Hash -or
    $plugin.downloadUrl -cne 'https://raw.githubusercontent.com/XiaoMo-1119/Owl.Rec/updates/plugins/tft-augments-v2/OwlRec.Plugin.TftAugments.dll') {
    throw "TFT plugin manifest does not match $Tag."
}
$pluginDll = Get-Item -LiteralPath (Join-Path $pluginDir $plugin.fileName)
$dllSha = (Get-FileHash -LiteralPath $pluginDll.FullName -Algorithm SHA256).Hash.ToUpperInvariant()
Assert-Bytes "TFT plugin" $pluginDll.Length $dllSha $plugin
# Match the actual final native module, not just an adjacent plugin manifest.
# The patch ZIP check above requires the same bytes as the verified delta.
$pin = Assert-TftModulePin (Join-Path $DistDirectory 'Owl.Rec/app') $dllSha
Assert-Bytes 'TFT Helper pin: installer source vs delta' $pin.Length (Get-FileHash -LiteralPath $pin.FullName).Hash $files['tft-helper.sha256']
Assert-TftUiEmbeddedPackage $pluginDll.FullName $tftUi

$hostArchive = Join-Path $pluginDir 'hosts'
$versionDirectory = Join-Path $hostArchive $version
$archivedNames = @(Get-ChildItem -LiteralPath $hostArchive -Force)
if ($archivedNames.Count -ne 1 -or !$archivedNames[0].PSIsContainer -or $archivedNames[0].Name -cne $version) {
    throw 'Only the exact current host package may be added by this build.'
}
$versionFiles = @(Get-ChildItem -LiteralPath $versionDirectory -Force)
if ($versionFiles.Count -ne 2 -or @($versionFiles | Where-Object { $_.PSIsContainer -or $_.Name -cnotin @('manifest.json', $plugin.fileName) }).Count -ne 0) {
    throw 'Unexpected files in the versioned TFT Helper archive.'
}
$versioned = Get-Content -LiteralPath (Join-Path $versionDirectory 'manifest.json') -Raw -Encoding UTF8 | ConvertFrom-Json
foreach ($key in @('version', 'compatibleHostVersion', 'uiManifestSha256', 'fileName', 'size', 'sha256')) {
    if ($versioned.$key -cne $plugin.$key) { throw "Versioned TFT Helper manifest differs from the verified latest package ($key)." }
}
$expectedVersionUrl = "https://raw.githubusercontent.com/XiaoMo-1119/Owl.Rec/updates/plugins/tft-augments-v2/hosts/$version/$($plugin.fileName)"
if ($versioned.downloadUrl -cne $expectedVersionUrl) { throw 'The archived TFT Helper does not target its exact host version.' }
$versionedDll = Get-Item -LiteralPath (Join-Path $versionDirectory $plugin.fileName)
Assert-Bytes 'Versioned TFT Helper' $versionedDll.Length (Get-FileHash -LiteralPath $versionedDll.FullName -Algorithm SHA256).Hash $plugin

$legacyDir = Join-Path $deltaRoot 'plugins/tft-augments'
$legacySpec = Get-TftLegacyPackageSpec
$legacyManifest = Get-Content -LiteralPath (Join-Path $legacyDir 'manifest.json') -Raw -Encoding UTF8 | ConvertFrom-Json
foreach ($key in $legacySpec.Keys) {
    if ($legacyManifest.$key -cne $legacySpec[$key]) { throw "Legacy TFT plugin must preserve the pinned v2.9.22 package ($key)." }
}
$legacyDll = Get-Item -LiteralPath (Join-Path $legacyDir $legacySpec.fileName)
Assert-Bytes 'Legacy TFT plugin' $legacyDll.Length (Get-FileHash -LiteralPath $legacyDll.FullName).Hash $legacySpec

Write-Output "Verified ${Tag}: Setup source is base-only, all $($patchPaths.Count) patch files match delta, optional TFT UI resources match the base descriptor, the versioned TFT Helper matches its host, and legacy TFT clients retain the pinned v2.9.22 DLL."
