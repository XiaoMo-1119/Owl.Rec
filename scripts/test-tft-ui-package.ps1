$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'tft-ui-package.ps1')

# Local synthetic packaging test, no install, network, app launch, or source-tree changes.
$safeTemp = [IO.Path]::GetFullPath([IO.Path]::GetTempPath())
$scratch = Join-Path $safeTemp ('owlrec-tft-ui-test-' + [guid]::NewGuid().ToString('N'))
$web = Join-Path $scratch 'wwwroot'
$stage = Join-Path $scratch 'pack'
$utf8 = [Text.UTF8Encoding]::new($false)

function Expect-Blocked([scriptblock]$Action, [string]$Match) {
    try { & $Action; throw 'Expected package to be rejected.' }
    catch { if ($_.Exception.Message -notlike $Match) { throw } }
}

try {
    [IO.Directory]::CreateDirectory($web) | Out-Null
    $digest = [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($utf8.GetBytes('synthetic final module bytes')))
    Write-TftModulePin $scratch $digest.ToLowerInvariant()
    $pin = Assert-TftModulePin $scratch $digest
    Expect-Blocked { Assert-TftModulePin $scratch ('0' * 64) } '*does not match*'
    [IO.File]::WriteAllText($pin.FullName, $digest + "`r`n", [Text.Encoding]::ASCII)
    Expect-Blocked { Assert-TftModulePin $scratch $digest } '*does not match*'
    [IO.Directory]::CreateDirectory((Join-Path $web 'assets')) | Out-Null
    foreach ($ordinary in @('index.html', 'owlrec-logo.png', 'assets/index-12345678.js', 'assets/index-12345678.css')) {
        [IO.File]::WriteAllText((Join-Path $web $ordinary), 'fixture', $utf8)
    }
    $iss = Join-Path (Split-Path -Parent $PSScriptRoot) 'installer/Owl.Rec.iss'
    Assert-TftLegacyUiMigration $web $iss
    $collision = Join-Path $web 'assets/index-D51R49Uo.js'
    [IO.File]::WriteAllText($collision, 'collision fixture', $utf8)
    Expect-Blocked { Assert-TftLegacyUiMigration $web $iss } '*would delete a new app asset*'
    [IO.File]::Delete($collision)
    $assets = [ordered]@{ 'owl-tft-ui-12345678.js' = 'export const fixture = 1;'; 'owl-tft-ui-12345678.css' = '.fixture{display:block}' }
    $entry = @(foreach ($item in $assets.GetEnumerator()) {
        [byte[]]$bytes = $utf8.GetBytes($item.Value)
        @{
            path = "assets/tft-optional/$($item.Key)"; resource = "OwlRec.TftUi.Asset.$($item.Key)";
            contentType = if ($item.Key.EndsWith('.js')) { 'text/javascript; charset=utf-8' } else { 'text/css; charset=utf-8' };
            size = $bytes.Length; sha256 = [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($bytes)).ToLowerInvariant()
        }
    })
    $descriptor = Join-Path $web 'tft-ui-manifest.json'
    [IO.File]::WriteAllText($descriptor, (@{schema=1; appVersion='2.10.0'; files=$entry} | ConvertTo-Json -Depth 4), $utf8)
    $root = Join-Path $stage (Get-FileHash -LiteralPath $descriptor -Algorithm SHA256).Hash.ToLowerInvariant()
    [IO.Directory]::CreateDirectory($root) | Out-Null
    Copy-Item -LiteralPath $descriptor -Destination (Join-Path $root 'manifest.json')
    foreach ($item in $assets.GetEnumerator()) { [IO.File]::WriteAllText((Join-Path $root $item.Key), $item.Value, $utf8) }
    Get-VerifiedTftUiPackage $web $stage '2.10.0' | Out-Null
    Expect-Blocked { Get-VerifiedTftUiPackage $web $stage '2.9.22' } '*mismatched*'
    $leak = Join-Path $web 'assets/tft-optional'
    [IO.Directory]::CreateDirectory($leak) | Out-Null
    Expect-Blocked { Get-VerifiedTftUiPackage $web $stage '2.10.0' } '*leaked*'
    [IO.Directory]::Delete($leak)
    $unexpected = Join-Path $web 'assets/new-chunk-12345678.js'
    [IO.File]::WriteAllText($unexpected, 'fixture', $utf8)
    Expect-Blocked { Get-VerifiedTftUiPackage $web $stage '2.10.0' } '*Unexpected base web asset*'
    [IO.File]::Delete($unexpected)
    [IO.File]::WriteAllText((Join-Path $root 'owl-tft-ui-12345678.js'), 'changed', $utf8)
    Expect-Blocked { Get-VerifiedTftUiPackage $web $stage '2.10.0' } '*does not match descriptor*'
    'Verified package and exact legacy cleanup, version mismatch, base leak, route mismatch, mutated asset, and installer collision rejection.'
}
finally {
    if ((Test-Path -LiteralPath $scratch) -and
        (Resolve-Path -LiteralPath $scratch).Path -eq [IO.Path]::GetFullPath($scratch) -and
        [IO.Path]::GetDirectoryName([IO.Path]::GetFullPath($scratch)).TrimEnd('\','/') -eq $safeTemp.TrimEnd('\','/') -and
        -not (Get-Item -LiteralPath $scratch).LinkType) {
        Remove-Item -LiteralPath $scratch -Recurse -Force
    }
}
