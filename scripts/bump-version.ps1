param(
    [ValidateSet("patch", "minor", "major")]
    [string]$Type = "patch",
    [string]$SetVersion = ""
)

$ErrorActionPreference = "Stop"

$repoRoot = Split-Path -Parent $PSScriptRoot
$appProj = Join-Path $repoRoot "src\OwlRec.App\OwlRec.App.csproj"
$pkgJson = Join-Path $repoRoot "src\frontend\package.json"
$issFile = Join-Path $repoRoot "installer\Owl.Rec.iss"
$bridgeCs = Join-Path $repoRoot "src\OwlRec.App\Services\WebBridgeService.cs"
$appTsx = Join-Path $repoRoot "src\frontend\src\App.tsx"
$bridgeTs = Join-Path $repoRoot "src\frontend\src\api\bridge.ts"

[xml]$projXml = Get-Content $appProj
$currentStr = ($projXml.Project.PropertyGroup | Where-Object { $_.Version } | Select-Object -First 1).Version
if ([string]::IsNullOrWhiteSpace($currentStr)) { $currentStr = "1.0.0" }

if (-not [string]::IsNullOrWhiteSpace($SetVersion)) {
    $nextVer = $SetVersion.Trim().TrimStart('v', 'V')
}
else {
    $parts = $currentStr.Split('.')
    $maj = [int]$parts[0]
    $min = if ($parts.Count -gt 1) { [int]$parts[1] } else { 0 }
    $pat = if ($parts.Count -gt 2) { [int]$parts[2] } else { 0 }

    switch ($Type) {
        "major" { $maj++; $min = 0; $pat = 0 }
        "minor" { $min++; $pat = 0 }
        default { $pat++ }
    }
    $nextVer = "$maj.$min.$pat"
}

Write-Host "[Owl.Rec] 版本迭代：$currentStr -> $nextVer ($Type)" -ForegroundColor Cyan

function Update-TextFile([string]$path, [scriptblock]$replacer) {
    if (-not (Test-Path $path)) { return }
    $raw = [System.IO.File]::ReadAllText($path, [System.Text.UTF8Encoding]::new($false))
    $updated = & $replacer $raw
    [System.IO.File]::WriteAllText($path, $updated, [System.Text.UTF8Encoding]::new($false))
}

Update-TextFile $appProj {
    param($s)
    $s = [regex]::Replace($s, '<Version>[^<]+</Version>', "<Version>$nextVer</Version>")
    $s = [regex]::Replace($s, '<AssemblyVersion>[^<]+</AssemblyVersion>', "<AssemblyVersion>$nextVer.0</AssemblyVersion>")
    $s = [regex]::Replace($s, '<FileVersion>[^<]+</FileVersion>', "<FileVersion>$nextVer.0</FileVersion>")
    $s
}

Update-TextFile $pkgJson {
    param($s)
    [regex]::Replace($s, '"version"\s*:\s*"[^"]+"', "`"version`": `"$nextVer`"")
}

Update-TextFile $issFile {
    param($s)
    [regex]::Replace($s, '#define\s+MyAppVersion\s+"[^"]+"', "#define MyAppVersion `"$nextVer`"")
}

Update-TextFile $bridgeCs {
    param($s)
    [regex]::Replace($s, 'return v is not null \? \$"\{v\.Major\}\.\{v\.Minor\}\.\{v\.Build\}" : "[^"]+";', "return v is not null ? `$`"{{v.Major}}.{{v.Minor}}.{{v.Build}}`" : `"$nextVer`";") -replace '\{\{', '{' -replace '\}\}', '}'
}

Update-TextFile $appTsx {
    param($s)
    $s = [regex]::Replace($s, "useState\('[\d\.]+'\)", "useState('$nextVer')")
    $s = [regex]::Replace($s, "setAppVersion\(boot\.appVersion \|\| '[\d\.]+'\)", "setAppVersion(boot.appVersion || '$nextVer')")
    $s
}

Update-TextFile $bridgeTs {
    param($s)
    [regex]::Replace($s, "appVersion:\s*'[\d\.]+'", "appVersion: '$nextVer'")
}

Write-Output $nextVer
