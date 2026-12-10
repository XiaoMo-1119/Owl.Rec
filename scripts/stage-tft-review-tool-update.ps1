[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$VerifiedHostDirectory,
    [Parameter(Mandatory)][string]$CompatibleDll,
    [Parameter(Mandatory)][string]$PackageVersion,
    [Parameter(Mandatory)][ValidateRange(1, 2147483647)][int]$Revision,
    [Parameter(Mandatory)][string]$NewStagingDirectory,
    [string]$DetachedSignature,
    [string]$PreviousIndex,
    [string]$PreviousSignature,
    [string]$ReplacementWebRoot,
    [string]$ReleaseNotes
)

# Offline prepare/verify only. This script never reads, writes or uses a private
# key and cannot push or install. The signed phase is separate from publishing.
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'tft-ui-package.ps1')
$repoRoot = Split-Path -Parent $PSScriptRoot
$publicKey = Get-TftReviewToolPublicKey $repoRoot
if (!$publicKey) { throw 'Configure the protected TFT Helper public key first. Nothing was staged.' }
if (($Revision -gt 1 -and (!$PreviousIndex -or !$PreviousSignature)) -or
    ($Revision -eq 1 -and ($PreviousIndex -or $PreviousSignature))) {
    throw 'Revision 1 starts a new host channel. Later revisions must verify the previous published index/signature.'
}
$hostPath = (Resolve-Path -LiteralPath $VerifiedHostDirectory).Path
$descriptorPath = Join-Path $hostPath 'wwwroot/tft-ui-manifest.json'
$descriptor = Get-Content -LiteralPath $descriptorPath -Raw -Encoding utf8 | ConvertFrom-Json
$version = ([Diagnostics.FileVersionInfo]::GetVersionInfo((Join-Path $hostPath 'OwlRec.dll')).ProductVersion).Split('+')[0]
if ($version -cnotmatch '^(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)$' -or
    $descriptor.appVersion -cne $version -or $descriptor.schema -ne 1) {
    throw 'Expected an exact released host and matching UI descriptor.'
}
Assert-TftReviewToolEmbeddedTrust (Join-Path $hostPath 'OwlRec.Core.dll') $publicKey
$stream = [IO.File]::OpenRead((Join-Path $hostPath 'OwlRec.Core.dll'))
$pe = $null
try {
    $pe = [Reflection.PortableExecutable.PEReader]::new($stream)
    $metadata = [Reflection.Metadata.PEReaderExtensions]::GetMetadataReader($pe)
    $header = $pe.PEHeaders.CorHeader.ResourcesDirectory
    $markers = @($metadata.ManifestResources | Where-Object {
        $metadata.GetString($metadata.GetManifestResource($_).Name) -ceq 'OwlRec.TftReviewTool.Protocol'
    })
    if ($markers.Count -ne 1) { throw 'The protected host does not support the v2 Helper channel.' }
    $marker = $metadata.GetManifestResource($markers[0])
    if (!$marker.Implementation.IsNil -or $header.RelativeVirtualAddress -le 0 -or
        $marker.Offset -lt 0 -or $marker.Offset -gt ($header.Size - 4)) { throw 'Invalid v2 host protocol marker.' }
    $section = $pe.GetSectionData($header.RelativeVirtualAddress)
    $reader = $section.GetReader([int]$marker.Offset, [int]($header.Size - $marker.Offset))
    $length = $reader.ReadInt32()
    if ($length -le 0 -or $length -gt 128 -or $length -gt $reader.RemainingBytes) { throw 'Invalid v2 host protocol marker length.' }
    $tag = [Text.Encoding]::ASCII.GetString($reader.ReadBytes($length)).Replace("`r`n", "`n").TrimEnd("`n")
    $v2 = "owlrec-tft-review-tool-v2`nowlrec-tft-helper-native-v1"
    $replaceable = "$v2`nowlrec-tft-ui-entry-v1"
    $withNotes = "$replaceable`nowlrec-tft-release-notes-v1"
    if ($tag -cne $v2 -and $tag -cne $replaceable -and $tag -cne $withNotes) { throw 'The protected host does not support this channel and native ABI.' }
    if ($tag -ceq $withNotes -and !$ReleaseNotes) { throw 'Write a new one-line Helper release summary with -ReleaseNotes.' }
    if ($tag -cne $withNotes -and $ReleaseNotes) { throw 'This released host does not support signed Helper release notes.' }
    if ($ReplacementWebRoot -and $tag -cne $replaceable -and $tag -cne $withNotes) { throw 'This released host does not support separately signed TFT UI updates.' }
}
finally {
    if ($pe) { $pe.Dispose() }
    $stream.Dispose()
}
$pinPath = Join-Path $hostPath 'tft-helper.sha256'
$pin = [Text.Encoding]::ASCII.GetString([IO.File]::ReadAllBytes($pinPath))
if ($pin -cnotmatch '\A[0-9A-F]{64}\n\z') { throw 'Invalid protected host module pin.' }
$module = Get-Item -LiteralPath $CompatibleDll
if ($module.PSIsContainer -or $module.LinkType -or $module.Length -le 0 -or $module.Length -gt 16MB) {
    throw 'Invalid optional native module.'
}
$moduleVersion = ([Diagnostics.FileVersionInfo]::GetVersionInfo($module.FullName)).ProductVersion
if (!$moduleVersion -or $moduleVersion.Split('+')[0] -cne $version) {
    throw 'Build the Helper against this exact host; its native product version must remain the host version.'
}
$digest = (Get-FileHash -LiteralPath $module.FullName -Algorithm SHA256).Hash
$uiDigest = (Get-FileHash -LiteralPath $descriptorPath -Algorithm SHA256).Hash
$replacementUiDigest = $null
if ($ReplacementWebRoot) {
    $replacementRoot = (Resolve-Path -LiteralPath $ReplacementWebRoot).Path
    $baselineRoot = Join-Path $hostPath 'wwwroot'
    Assert-TftUiBaseInventory $baselineRoot
    Assert-TftUiBaseInventory $replacementRoot
    $replacementPath = Join-Path $replacementRoot 'tft-ui-manifest.json'
    $replacement = Get-Content -LiteralPath $replacementPath -Raw -Encoding utf8 | ConvertFrom-Json
    $aliases = @('assets/tft-optional/owl-tft-ui-entry-v1.js', 'assets/tft-optional/owl-tft-ui-entry-v1.css')
    foreach ($d in @($descriptor, $replacement)) {
        if ($d.schema -ne 1 -or $d.appVersion -cne $version -or @($d.files).Count -ne 2) {
            throw 'Replacement UI requires exact compatible two-file descriptors.'
        }
        foreach ($alias in $aliases) {
            $entry = @($d.files | Where-Object path -CEQ $alias)
            if ($entry.Count -ne 1) { throw 'The host and replacement must both use the fixed TFT UI aliases.' }
            $extension = [IO.Path]::GetExtension($alias)
            $contentType = if ($extension -ceq '.js') { 'text/javascript; charset=utf-8' } else { 'text/css; charset=utf-8' }
            if ($entry[0].resource -cne ('OwlRec.TftUi.Asset.' + [IO.Path]::GetFileName($alias)) -or
                $entry[0].contentType -cne $contentType -or $entry[0].size -lt 1 -or $entry[0].size -gt 4MB -or
                $entry[0].sha256 -notmatch '^[0-9a-f]{64}$') { throw 'Invalid replacement UI asset metadata.' }
        }
    }
    # Optional modules are allowed to import the exact installed host bundle,
    # never a JavaScript dependency produced by a different build.
    $hosts = @(Get-ChildItem -LiteralPath $baselineRoot -File -Recurse | Where-Object Name -CNE 'tft-ui-manifest.json')
    $candidateFiles = @(Get-ChildItem -LiteralPath $replacementRoot -File -Recurse | Where-Object Name -CNE 'tft-ui-manifest.json')
    if ($hosts.Count -ne $candidateFiles.Count) { throw 'Replacement changed the base web inventory.' }
    foreach ($file in $hosts) {
        $relative = [IO.Path]::GetRelativePath($baselineRoot, $file.FullName)
        $other = Join-Path $replacementRoot $relative
        if (!(Test-Path -LiteralPath $other -PathType Leaf) -or
            (Get-FileHash -LiteralPath $other -Algorithm SHA256).Hash -cne
            (Get-FileHash -LiteralPath $file.FullName -Algorithm SHA256).Hash) {
            throw "Replacement changed base web file: $relative. A host release is required."
        }
    }
    $replacementUiDigest = (Get-FileHash -LiteralPath $replacementPath -Algorithm SHA256).Hash
    Assert-TftUiEmbeddedPackage $module.FullName @{ ManifestPath = $replacementPath; Descriptor = $replacement; Hash = $replacementUiDigest }
} else {
    Assert-TftUiEmbeddedPackage $module.FullName @{ ManifestPath = $descriptorPath; Descriptor = $descriptor; Hash = $uiDigest }
}

$node = @'
const fs = require('node:fs'), crypto = require('node:crypto'), path = require('node:path');
const fields = 'schema channel revision packageVersion hostVersion nativeAbi baseModuleSha256 uiManifestSha256 size sha256'.split(' ');
const maxInt = 2147483647;
const parseRelease = v => {
  const m = typeof v === 'string' && v.length <= 48
    ? /^(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)(?:-(beta|rc)(?:\.([1-9][0-9]*))?)?$/.exec(v) : null;
  if (!m || m[0] !== v) return null;
  const tuple = [+m[1], +m[2], +m[3], m[4] === 'beta' ? 0 : m[4] === 'rc' ? 1 : 2, +(m[5] ?? 0)];
  return tuple.every(n => Number.isInteger(n) && n >= 0 && n <= maxInt) ? tuple : null;
};
const orderedAfter = (newer, older) => {
  const a = parseRelease(newer), b = parseRelease(older);
  if (!a || !b) return false;
  const first = a.findIndex((value, i) => value !== b[i]);
  return first >= 0 && a[first] > b[first];
};
const boundedFile = (file, max) => {
  const stat = fs.lstatSync(file);
  if (!stat.isFile() || stat.size < 1 || stat.size > max) throw new Error('Unexpected file length or type.');
  const bytes = fs.readFileSync(file);
  if (bytes.length !== stat.size) throw new Error('Input changed during verification.');
  return bytes;
};
try {
  const input = JSON.parse(fs.readFileSync(0,'utf8'));
  const [dest, keyFile, dll, hostVersion, packageVersion, revision, baseModuleSha256, uiManifestSha256, expectedSha,
    detached, previousIndex, previousSignature, replacementUiManifestSha256, releaseNotes] = input;
  if (!parseRelease(packageVersion)) throw new Error('Expected canonical standalone version, e.g. 1.0.0-beta or 1.0.0-beta.1.');
  const key = crypto.createPublicKey({ key: boundedFile(keyFile, 512), format:'der', type:'spki' });
  const verify = (payload, file) => {
    const signature = boundedFile(file, 64);
    if (signature.length !== 64 || !crypto.verify('sha256', payload, { key,dsaEncoding:'ieee-p1363' }, signature))
      throw new Error('Detached P1363 signature does not match the protected host public key and index.');
    return signature;
  };
  const bytes = boundedFile(dll, 16 * 1024 * 1024);
  const sha256 = crypto.createHash('sha256').update(bytes).digest('hex').toUpperCase();
  if (sha256 !== expectedSha) throw new Error('Native module changed after its UI resources were verified.');
  const record = {schema:replacementUiManifestSha256 ? 3 : 2,channel:'owlrec-tft-review-tool-v2',revision,packageVersion,
    hostVersion,nativeAbi:'owlrec-tft-helper-native-v1',baseModuleSha256,uiManifestSha256,size:bytes.length,sha256};
  if (replacementUiManifestSha256) record.replacementUiManifestSha256 = replacementUiManifestSha256;
  const validNotes = value => typeof value === 'string' && value.length > 0 && value.length <= 320 &&
    value === value.trim() && !/[\p{Cc}\p{Cf}\p{Zl}\p{Zp}]/u.test(value);
  if (releaseNotes) {
    if (!validNotes(releaseNotes)) throw new Error('Use a plain single-line Helper release summary of at most 320 characters.');
    record.releaseNotes = releaseNotes;
  }
  if (sha256 === baseModuleSha256.toUpperCase()) throw new Error('The candidate is identical to the bundled Helper. No Helper release is needed.');
  if (revision > 1) {
    const priorBytes = boundedFile(previousIndex, 8192);
    verify(priorBytes, previousSignature);
    const prior = JSON.parse(priorBytes.toString('utf8'));
    const priorFields = [...fields];
    if (prior.schema === 3) priorFields.push('replacementUiManifestSha256');
    if (Object.hasOwn(prior, 'releaseNotes')) priorFields.push('releaseNotes');
    if (![2,3].includes(prior.schema) || (prior.schema === 3 && !/^[0-9a-f]{64}$/i.test(prior.replacementUiManifestSha256)) ||
      (Object.hasOwn(prior, 'releaseNotes') && !validNotes(prior.releaseNotes)) ||
      !/^[0-9a-f]{64}$/i.test(prior.sha256) || Object.keys(prior).length !== priorFields.length || priorFields.some(field => !Object.hasOwn(prior, field)) ||
      ['channel','hostVersion','nativeAbi','baseModuleSha256','uiManifestSha256'].some(field => prior[field] !== record[field]) ||
      !Number.isInteger(prior.revision) || prior.revision < 1 || prior.revision >= revision || !orderedAfter(packageVersion, prior.packageVersion))
      throw new Error('Both signed revision and standalone release must advance for this exact compatible host.');
    if (prior.sha256.toUpperCase() === sha256) throw new Error('The candidate is identical to the previous Helper. No Helper release is needed.');
    if (releaseNotes && prior.releaseNotes === releaseNotes) throw new Error('Describe what changed in this Helper release instead of reusing the previous summary.');
  }
  const index = Buffer.from(JSON.stringify(record), 'utf8');
  if (!detached) {
    fs.mkdirSync(dest, { recursive:false });
    fs.writeFileSync(path.join(dest,'manifest-to-sign.json'), index, { flag:'wx' });
    console.log('Prepared signing request only, no installable or publishable package.');
  } else {
    const signature = verify(index, detached);
    fs.mkdirSync(dest, { recursive:false });
    const host = path.join(dest, 'v2', 'hosts', hostVersion);
    const release = path.join(host, 'releases', String(revision));
    fs.mkdirSync(release, {recursive:true});
    fs.writeFileSync(path.join(release, 'OwlRec.Plugin.TftAugments.dll'), bytes, {flag:'wx'});
    fs.writeFileSync(path.join(host, 'manifest.json'), index, {flag:'wx'});
    fs.writeFileSync(path.join(host, 'manifest.sig'), signature, {flag:'wx'});
    console.log('Verified and staged signed Helper files only; nothing published.');
  }
} catch (error) {
  console.error(error instanceof Error ? error.message : 'Could not stage the TFT Helper package.');
  process.exitCode = 1;
}
'@
$request = @([IO.Path]::GetFullPath($NewStagingDirectory), $publicKey.FullName, $module.FullName, $version, $PackageVersion,
    $Revision, $pin.Substring(0,64), $uiDigest, $digest, $DetachedSignature, $PreviousIndex, $PreviousSignature, $replacementUiDigest, $ReleaseNotes) | ConvertTo-Json -Compress
# Keep the JavaScript CLI program separate from its input even for paths with non-ASCII characters.
$saved = $OutputEncoding
try {
    $OutputEncoding = [Text.UTF8Encoding]::new($false)
    $request | node -e $node
    if ($LASTEXITCODE -ne 0) { throw 'TFT Helper staging failed.' }
}
finally { $OutputEncoding = $saved }
