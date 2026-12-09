param(
    [Parameter(Mandatory)][string]$VerifiedHostDirectory,
    [Parameter(Mandatory)][string]$CompatibleDll,
    [Parameter(Mandatory)][string]$PackageVersion,
    [Parameter(Mandatory)][string]$NewStagingDirectory
)

# Offline packaging only. No push, tag, upload, credential lookup, or installed-app writes.
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'tft-ui-package.ps1')
$repoRoot = Split-Path -Parent $PSScriptRoot
$publicKey = Get-TftReviewToolPublicKey $repoRoot
if (!$publicKey -or !$env:OWLREC_TFT_REVIEW_TOOL_SIGNING_KEY) {
    throw 'No authorized TFT Review Tool signing authority is configured. Nothing was staged.'
}

$hostPath = (Resolve-Path -LiteralPath $VerifiedHostDirectory).Path
$descriptorPath = Join-Path $hostPath 'wwwroot/tft-ui-manifest.json'
$descriptor = Get-Content -LiteralPath $descriptorPath -Raw -Encoding utf8 | ConvertFrom-Json
$version = ([Diagnostics.FileVersionInfo]::GetVersionInfo((Join-Path $hostPath 'OwlRec.dll')).ProductVersion).Split('+')[0]
if ($version -cnotmatch '^(0|[1-9]\d*)\.(0|[1-9]\d*)\.(0|[1-9]\d*)$' -or $descriptor.appVersion -cne $version -or
    $descriptor.schema -ne 1 -or $PackageVersion -cnotmatch '^(0|[1-9]\d*)\.(0|[1-9]\d*)\.(0|[1-9]\d*)$' -or
    [version]$PackageVersion -le [version]$version) { throw 'Invalid host or independently increasing package version.' }
Assert-TftReviewToolEmbeddedTrust (Join-Path $hostPath 'OwlRec.Core.dll') $publicKey
$pinPath = Join-Path $hostPath 'tft-helper.sha256'
$pin = [Text.Encoding]::ASCII.GetString([IO.File]::ReadAllBytes($pinPath))
if ($pin -cnotmatch '\A[0-9A-F]{64}\n\z') { throw 'Invalid protected host module pin.' }
$module = Get-Item -LiteralPath $CompatibleDll
if ($module.PSIsContainer -or $module.LinkType -or $module.Length -le 0 -or $module.Length -gt 16MB) {
    throw 'Invalid optional native module.'
}
$digest = (Get-FileHash -LiteralPath $module.FullName -Algorithm SHA256).Hash
$uiDigest = (Get-FileHash -LiteralPath $descriptorPath -Algorithm SHA256).Hash
Assert-TftUiEmbeddedPackage $module.FullName @{ ManifestPath = $descriptorPath; Descriptor = $descriptor; Hash = $uiDigest }

# A private key is provided only by the authorized maintainer's secret store. It
# is never written, logged, accepted via arguments, or read from the repository.
$node = @'
const fs = require('node:fs'), crypto = require('node:crypto'), path = require('node:path');
try {
  const [dest, keyFile, dll, hostVersion, packageVersion, baseModuleSha256, uiManifestSha256, expectedSha] = process.argv.slice(2);
  const key = crypto.createPrivateKey(process.env.OWLREC_TFT_REVIEW_TOOL_SIGNING_KEY);
  delete process.env.OWLREC_TFT_REVIEW_TOOL_SIGNING_KEY;
  const pub = crypto.createPublicKey(key).export({format:'der',type:'spki'});
  if (!pub.equals(fs.readFileSync(keyFile))) throw new Error('Signing authority does not match the protected host public key.');
  const bytes = fs.readFileSync(dll);
  const sha256 = crypto.createHash('sha256').update(bytes).digest('hex').toUpperCase();
  if (sha256 !== expectedSha || bytes.length < 1 || bytes.length > 16 * 1024 * 1024)
    throw new Error('Native module changed after its UI resources were verified.');
  const index = Buffer.from(JSON.stringify({schema:1,channel:'owlrec-tft-review-tool-v1',packageVersion,
    hostVersion,baseModuleSha256,uiManifestSha256,size:bytes.length,sha256}), 'utf8');
  const signature = crypto.sign('sha256', index, {key,dsaEncoding:'ieee-p1363'});
  if (signature.length !== 64) throw new Error('Expected raw ECDSA P-256 signature.');
  fs.mkdirSync(dest, {recursive:false});
  const host = path.join(dest, 'v1', 'hosts', hostVersion);
  const release = path.join(host, 'releases', packageVersion);
  fs.mkdirSync(release, {recursive:true});
  fs.writeFileSync(path.join(release, 'OwlRec.Plugin.TftAugments.dll'), bytes, {flag:'wx'});
  fs.writeFileSync(path.join(host, 'manifest.json'), index, {flag:'wx'});
  fs.writeFileSync(path.join(host, 'manifest.sig'), signature, {flag:'wx'});
  console.log('Staged signed Review Tool files only; nothing published.');
} catch (error) {
  console.error(error instanceof Error ? error.message : 'Could not stage the signed Review Tool package.');
  process.exitCode = 1;
}
'@
$node | node - ([IO.Path]::GetFullPath($NewStagingDirectory)) $publicKey.FullName $module.FullName $version $PackageVersion $pin.Substring(0,64) $uiDigest $digest
if ($LASTEXITCODE -ne 0) { throw 'The signed Review Tool package was not staged successfully.' }
