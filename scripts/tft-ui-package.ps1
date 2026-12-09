# Shared build/verification invariants. Loading this file has no side effects.
function Get-TftReviewToolPublicKey([string]$RepoRoot) {
    # No private signing material is read by the base release, and an
    # unprovisioned repository builds with independent updates disabled.
    $path = Join-Path $RepoRoot 'installer/trust/tft-review-tool-update.spki'
    if (-not (Test-Path -LiteralPath $path)) { return $null }
    $file = Get-Item -LiteralPath $path
    if ($file.PSIsContainer -or $file.LinkType -or $file.Length -le 0 -or $file.Length -gt 512) {
        throw 'Invalid repository-pinned TFT Review Tool public key.'
    }
    node -e 'const fs=require("node:fs"),c=require("node:crypto");const b=fs.readFileSync(process.argv[1]);const k=c.createPublicKey({key:b,format:"der",type:"spki"});if(k.asymmetricKeyType!=="ec"||k.asymmetricKeyDetails.namedCurve!=="prime256v1"||!k.export({format:"der",type:"spki"}).equals(b))process.exit(1)' $file.FullName
    if ($LASTEXITCODE -ne 0) { throw 'Review Tool trust root must be one canonical DER ECDSA P-256 public key.' }
    return $file
}
function Assert-TftReviewToolEmbeddedTrust([string]$CoreDll, $ExpectedKey) {
    $stream = [IO.File]::OpenRead($CoreDll)
    $pe = $null
    try {
        $pe = [Reflection.PortableExecutable.PEReader]::new($stream)
        $metadata = [Reflection.Metadata.PEReaderExtensions]::GetMetadataReader($pe)
        $found = 0
        foreach ($id in $metadata.ManifestResources) {
            $resource = $metadata.GetManifestResource($id)
            if ($metadata.GetString($resource.Name) -cne 'OwlRec.TftReviewTool.UpdateSpki') { continue }
            $found++
            $header = $pe.PEHeaders.CorHeader.ResourcesDirectory
            if (!$ExpectedKey -or !$resource.Implementation.IsNil -or $resource.Offset -lt 0 -or
                $header.RelativeVirtualAddress -le 0 -or $resource.Offset -gt ($header.Size - 4)) {
                throw 'Unexpected or invalid embedded Review Tool trust key.'
            }
            $section = $pe.GetSectionData($header.RelativeVirtualAddress)
            $reader = $section.GetReader([int]$resource.Offset, [int]($header.Size - $resource.Offset))
            $length = $reader.ReadInt32()
            if ($length -ne $ExpectedKey.Length -or $length -gt $reader.RemainingBytes) {
                throw 'Embedded Review Tool trust key size mismatch.'
            }
            $sha = [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($reader.ReadBytes($length)))
            if ($sha -ne (Get-FileHash -LiteralPath $ExpectedKey.FullName).Hash) {
                throw 'Embedded Review Tool trust key digest mismatch.'
            }
        }
        $required = if ($ExpectedKey) { 1 } else { 0 }
        if ($found -ne $required) { throw 'Wrong number of protected Review Tool public keys in Core.' }
    }
    finally {
        if ($null -ne $pe) { $pe.Dispose() }
        $stream.Dispose()
    }
}

function Write-TftModulePin([string]$DistRoot, [string]$DllSha256) {
    if ($DllSha256 -cnotmatch '\A[0-9A-Fa-f]{64}\z') { throw 'Invalid TFT Helper DLL SHA-256.' }
    [IO.File]::WriteAllText((Join-Path $DistRoot 'tft-helper.sha256'), $DllSha256.ToUpperInvariant() + "`n", [Text.Encoding]::ASCII)
}

function Assert-TftModulePin([string]$DistRoot, [string]$DllSha256) {
    $pin = Get-Item -LiteralPath (Join-Path $DistRoot 'tft-helper.sha256') -ErrorAction Stop
    if ($DllSha256 -cnotmatch '\A[0-9A-Fa-f]{64}\z' -or $pin.PSIsContainer -or $pin.LinkType -or
        $pin.Length -ne 65 -or [Text.Encoding]::ASCII.GetString([IO.File]::ReadAllBytes($pin.FullName)) -cne ($DllSha256.ToUpperInvariant() + "`n")) {
        throw 'Protected TFT Helper module pin does not match the independently distributed DLL.'
    }
    return $pin
}

function Assert-TftUiBaseInventory([string]$WebRoot) {
    $dir = (Resolve-Path -LiteralPath $WebRoot).Path
    $paths = @(Get-ChildItem -LiteralPath $dir -Recurse -File -Force | ForEach-Object {
        if ($_.LinkType) { throw 'Unexpected link in shipped base wwwroot.' }
        $_.FullName.Substring($dir.Length).TrimStart('\', '/').Replace('\', '/')
    })
    $allowed = '^(?:index\.html|owlrec-logo\.png|tft-ui-manifest\.json|assets/(?:(?:index|dices)-[A-Za-z0-9_-]{8,32}\.js|index-[A-Za-z0-9_-]{8,32}\.css))$'
    foreach ($path in $paths) {
        if ($path -cnotmatch $allowed) { throw "Unexpected base web asset (not supported by the native static route): $path" }
    }
    foreach ($path in @('index.html', 'owlrec-logo.png', 'tft-ui-manifest.json')) {
        if ($paths -cnotcontains $path) { throw "Missing required base web asset: $path" }
    }
    if (@($paths | Where-Object { $_ -cmatch '^assets/index-[A-Za-z0-9_-]{8,32}\.js$' }).Count -ne 1 -or
        @($paths | Where-Object { $_ -cmatch '^assets/index-[A-Za-z0-9_-]{8,32}\.css$' }).Count -ne 1) {
        throw 'Expected exactly one base Vite entry script and stylesheet.'
    }
}

function Assert-TftLegacyUiMigration([string]$WebRoot, [string]$InnoScript) {
    # Exact v2.9.22 published paths, not a wildcard; full installer over-install does not use the delta pruning list.
    $old = @('assets/index-D51R49Uo.js', 'assets/index-zfN-MfmH.css')
    $iss = Get-Content -LiteralPath $InnoScript -Raw -Encoding UTF8
    $section = [regex]::Match($iss, '(?ms)^\[InstallDelete\][^\S\n]*\n(?<body>.*?)(?=^\[|\z)')
    if (-not $section.Success) { throw 'Missing the installer cleanup section.' }
    $rules = @($section.Groups['body'].Value -split '\r?\n' | Where-Object {
        $_ -match '^\s*Type:' -and $_ -match '\{app\}\\wwwroot(?:\\|")'
    } | ForEach-Object { $_.Trim() })
    if ($rules.Count -ne $old.Count) { throw 'Unexpected installer wwwroot cleanup rules.' }
    foreach ($path in $old) {
        $exact = 'Type: files; Name: "{app}\wwwroot\' + $path.Replace('/', '\') + '"'
        if ($rules -cnotcontains $exact) { throw "Missing exact installer cleanup rule for $path." }
        if (Test-Path -LiteralPath (Join-Path $WebRoot $path)) { throw "Legacy cleanup would delete a new app asset: $path" }
    }
}

function Get-VerifiedTftUiPackage([string]$WebRoot, [string]$StageRoot, [string]$AppVersion) {
    $descriptorPath = Join-Path $WebRoot 'tft-ui-manifest.json'
    $hash = (Get-FileHash -LiteralPath $descriptorPath -Algorithm SHA256).Hash.ToLowerInvariant()
    $descriptor = Get-Content -LiteralPath $descriptorPath -Raw -Encoding UTF8 | ConvertFrom-Json
    if ($descriptor.schema -ne 1 -or $descriptor.appVersion -cne $AppVersion -or @($descriptor.files).Count -ne 2) {
        throw 'Missing or mismatched same-build TFT UI descriptor.'
    }
    if (Test-Path -LiteralPath (Join-Path $WebRoot 'assets/tft-optional')) { throw 'Optional TFT assets leaked into base wwwroot.' }
    Assert-TftUiBaseInventory $WebRoot
    $selected = Join-Path $StageRoot $hash
    if ((Get-FileHash -LiteralPath (Join-Path $selected 'manifest.json') -Algorithm SHA256).Hash -ne $hash) {
        throw 'Embedded TFT UI descriptor would not match base descriptor.'
    }
    $exts = @{}
    foreach ($asset in $descriptor.files) {
        if ($asset.path -cnotmatch '^assets/tft-optional/(owl-tft-ui-[A-Za-z0-9_-]{8,32}\.(js|css))$') {
            throw 'Invalid TFT UI path.'
        }
        $leaf = $Matches[1]
        $extension = $Matches[2]
        if ($exts.ContainsKey($extension)) { throw 'Duplicate TFT UI extension.' }
        $exts.Add($extension, $true)
        $type = if ($extension -eq 'css') { 'text/css; charset=utf-8' } else { 'text/javascript; charset=utf-8' }
        if ($asset.resource -cne "OwlRec.TftUi.Asset.$leaf" -or $asset.contentType -cne $type -or
            $asset.sha256 -notmatch '^[0-9a-f]{64}$' -or $asset.size -lt 1 -or $asset.size -gt 5000000) {
            throw "Invalid optional asset metadata: $leaf"
        }
        $file = Get-Item -LiteralPath (Join-Path $selected $leaf)
        if ($file.PSIsContainer -or $file.LinkType -or $file.Length -ne $asset.size -or
            (Get-FileHash -LiteralPath $file.FullName -Algorithm SHA256).Hash -ne $asset.sha256) {
            throw "Optional asset file does not match descriptor: $leaf"
        }
    }
    if (@(Get-ChildItem -LiteralPath $selected -Force).Count -ne 3) { throw 'Unexpected files in TFT UI stage.' }
    [pscustomobject]@{ Directory = $selected; Hash = $hash; Descriptor = $descriptor }
}

function Get-TftLegacyPackageSpec {
    # v2.9.22 and older poll this compatibility feed regardless of any new manifest fields.
    # Keep the exact last published, working DLL for them; do not build it from the new host ABI.
    [ordered]@{
        version = '2.9.22'
        fileName = 'OwlRec.Plugin.TftAugments.dll'
        size = 193024
        sha256 = 'C034E585EFA6C72F8EC6214821D3B6D57089B869BD4CD8D6EFB21F8087B05807'
        downloadUrl = 'https://raw.githubusercontent.com/XiaoMo-1119/Owl.Rec/updates/plugins/tft-augments/OwlRec.Plugin.TftAugments.dll'
    }
}

function Write-TftLegacyPackage([string]$Directory) {
    $spec = Get-TftLegacyPackageSpec
    New-Item -ItemType Directory -Force -Path $Directory | Out-Null
    $file = Join-Path $Directory $spec.fileName
    $pinned = 'https://raw.githubusercontent.com/XiaoMo-1119/Owl.Rec/ee9c5dc0ffa4dccd44343d981aeaac7ef4f4162c/plugins/tft-augments/OwlRec.Plugin.TftAugments.dll'
    Invoke-WebRequest -UseBasicParsing -Uri $pinned -MaximumRedirection 0 -TimeoutSec 60 -OutFile $file
    if ((Get-Item -LiteralPath $file).Length -ne $spec.size -or
        (Get-FileHash -LiteralPath $file -Algorithm SHA256).Hash -ne $spec.sha256) {
        throw 'The pinned v2.9.22 compatibility DLL could not be verified.'
    }
    [IO.File]::WriteAllText((Join-Path $Directory 'manifest.json'), ($spec | ConvertTo-Json -Depth 4), [Text.UTF8Encoding]::new($false))
}

function Assert-TftUiEmbeddedPackage([string]$AssemblyPath, $Package) {
    # Read managed resources directly from the PE, never load or execute the optional DLL.
    $stream = [IO.File]::OpenRead($AssemblyPath)
    $pe = $null
    try {
        $pe = [Reflection.PortableExecutable.PEReader]::new($stream)
        $header = $pe.PEHeaders.CorHeader.ResourcesDirectory
        if ($header.RelativeVirtualAddress -le 0 -or $header.Size -le 0) { throw 'TFT UI DLL has no managed resources.' }
        $section = $pe.GetSectionData($header.RelativeVirtualAddress)
        $metadata = [Reflection.Metadata.PEReaderExtensions]::GetMetadataReader($pe)
        $manifestPath = if ($Package.ManifestPath) { $Package.ManifestPath } else { Join-Path $Package.Directory 'manifest.json' }
        $required = @{ 'OwlRec.TftUi.Manifest.json' = @{ sha256 = $Package.Hash; size = (Get-Item -LiteralPath $manifestPath).Length } }
        foreach ($asset in $Package.Descriptor.files) { $required.Add($asset.resource, $asset) }
        foreach ($handle in $metadata.ManifestResources) {
            $resource = $metadata.GetManifestResource($handle)
            $name = $metadata.GetString($resource.Name)
            if (-not $name.StartsWith('OwlRec.TftUi.', [StringComparison]::Ordinal)) { continue }
            if (-not $required.ContainsKey($name) -or -not $resource.Implementation.IsNil -or
                $resource.Offset -lt 0 -or $resource.Offset -gt ($header.Size - 4)) { throw "Unlisted or invalid embedded resource: $name" }
            $reader = $section.GetReader([int]$resource.Offset, [int]($header.Size - $resource.Offset))
            $length = $reader.ReadInt32()
            $entry = $required[$name]
            if ($length -ne $entry.size -or $length -gt $reader.RemainingBytes) { throw "Embedded resource size mismatch: $name" }
            [byte[]]$bytes = $reader.ReadBytes($length)
            $sha = [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($bytes))
            if ($sha -ne $entry.sha256) { throw "Embedded resource digest mismatch: $name" }
            $required.Remove($name)
        }
        if ($required.Count -ne 0) { throw 'Missing expected TFT UI embedded resource(s).' }
    }
    finally {
        if ($null -ne $pe) { $pe.Dispose() }
        $stream.Dispose()
    }
}
