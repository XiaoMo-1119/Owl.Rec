param([Parameter(Mandatory)][string]$InnoCompiler)
$ErrorActionPreference = 'Stop'
$compiler = (Resolve-Path -LiteralPath $InnoCompiler).Path
$releaseInstaller = Get-Content -Raw -LiteralPath (Join-Path $PSScriptRoot '../installer/Owl.Rec.iss')
if ($releaseInstaller -notmatch '(?m)^DisableDirPage=no\r?$' -or $releaseInstaller -notmatch '(?m)^UsePreviousAppDir=yes\r?$' -or
    $releaseInstaller -notmatch '(?m)^Name: "\{app\}\\Videos"; Permissions: users-modify\r?$') {
    throw 'Setup must show the directory chooser, keep the previous path, and create Videos in the selected directory.'
}
$layoutCode = (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot '../installer/organized-layout.iss')).Path
$temp = [IO.Path]::GetFullPath([IO.Path]::GetTempPath()).TrimEnd('\')
$scratch = Join-Path $temp ('owlrec-layout-test-' + [guid]::NewGuid().ToString('N'))
$target = Join-Path $scratch '自訂 影片錄製安裝位置'
$out = Join-Path $scratch 'output'

function Write-Fixture([string]$root, [string]$relative, [string]$content) {
    $path = Join-Path $root $relative
    [IO.Directory]::CreateDirectory((Split-Path -Parent $path)) | Out-Null
    [IO.File]::WriteAllText($path, $content)
    return (Get-FileHash -LiteralPath $path).Hash.ToLowerInvariant()
}

try {
    $old = Write-Fixture $target 'System.Example.dll' 'known old program bytes'
    $oldExe = Write-Fixture $target 'OwlRec.exe' 'old program entrypoint'
    $same = Write-Fixture $target 'Microsoft.Example.dll' 'same distributed bytes'
    $preserved = @{
        'UserOnly.dll' = 'unknown dll'
        'Modified.dll' = 'user changed the old DLL'
        'Videos\my recording.mp4' = 'recording fixture'
        'Config\darktide_patterns.json' = 'custom patterns fixture'
        'Plugins\tft-augments\user.cache' = 'plugin data fixture'
        'tools\ffmpeg\pair-pointer.txt' = 'ffmpeg fixture'
    }
    foreach ($file in $preserved.Keys) { $null = Write-Fixture $target $file $preserved[$file] }
    $null = Write-Fixture $scratch 'legacy-flat-files.txt' "$old System.Example.dll$([char]10)$oldExe OwlRec.exe$([char]10)$old Modified.dll$([char]10)$same Microsoft.Example.dll"
    $null = Write-Fixture $scratch 'payload\app\OwlRec.exe' 'new program entrypoint'
    $null = Write-Fixture $scratch 'payload\app\Microsoft.Example.dll' 'same distributed bytes'
    $null = Write-Fixture $scratch 'payload\app\owlrec-install-layout.v1' 'app'
    $null = Write-Fixture $scratch 'payload\app\wwwroot\index.html' 'new content'

    # Real migration code; disposable AppId, no production registry, launch, or Windows shortcuts.
    $iss = @'
[Setup]
AppId=OwlRec.OrganizedLayout.Fixture
AppName=Owl.Rec Layout Fixture
AppVersion=1.0
DefaultDirName={tmp}\OwlRecLayoutFixture
PrivilegesRequired=lowest
Uninstallable=no
CreateUninstallRegKey=no
DisableProgramGroupPage=yes
OutputBaseFilename=fixture-setup
[Dirs]
Name: "{app}\Videos"
[Files]
Source: "legacy-flat-files.txt"; Flags: dontcopy
Source: "payload\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs
[Icons]
Name: "{app}\Owl.Rec fixture"; Filename: "{app}\app\OwlRec.exe"; WorkingDir: "{app}\app"
[Code]
#include "LAYOUT_CODE_PATH"
function PrepareToInstall(var NeedsRestart: Boolean): string;
begin
  Result := '';
  if not SafeInstallLayout then Result := 'Unsafe fixture location';
end;
procedure CurStepChanged(CurStep: TSetupStep);
begin
  if CurStep = ssPostInstall then ArchiveFlatProgramFiles();
end;
'@
    $null = Write-Fixture $scratch 'fixture.iss' $iss.Replace('LAYOUT_CODE_PATH', $layoutCode)
    & $compiler /Qp "/O$out" (Join-Path $scratch 'fixture.iss')
    if ($LASTEXITCODE) { throw 'Fixture installer compilation failed.' }

    foreach ($attempt in 1..2) {
        $log = Join-Path $scratch "setup-$attempt.log"
        $args = '/VERYSILENT /SUPPRESSMSGBOXES /NORESTART /DIR="' + $target + '" /LOG="' + $log + '"'
        $process = Start-Process -FilePath (Join-Path $out 'fixture-setup.exe') -ArgumentList $args -PassThru -WindowStyle Hidden
        if (-not $process.WaitForExit(30000)) { $process.Kill($true); throw 'Setup fixture timed out.' }
        if ($process.ExitCode) {
            Get-Content -LiteralPath $log | Select-Object -Last 25 | Write-Host
            throw "Setup fixture exited $($process.ExitCode)."
        }
    }

    foreach ($removed in @('System.Example.dll', 'Microsoft.Example.dll', 'OwlRec.exe')) {
        if (Test-Path -LiteralPath (Join-Path $target $removed)) { throw "Verified flat program file remained: $removed" }
    }
    $preserved[".owlrec-retired\$old\System.Example.dll"] = 'known old program bytes'
    $preserved[".owlrec-retired\$oldExe\OwlRec.exe"] = 'old program entrypoint'
    $preserved[".owlrec-retired\$same\Microsoft.Example.dll"] = 'same distributed bytes'
    $preserved['app\OwlRec.exe'] = 'new program entrypoint'
    $preserved['app\wwwroot\index.html'] = 'new content'
    foreach ($file in $preserved.Keys) {
        if ([IO.File]::ReadAllText((Join-Path $target $file)) -cne $preserved[$file]) { throw "Unexpected bytes: $file" }
    }
    $shell = New-Object -ComObject WScript.Shell
    $link = $shell.CreateShortcut((Join-Path $target 'Owl.Rec fixture.lnk'))
    if ($link.TargetPath -ne (Join-Path $target 'app\OwlRec.exe') -or $link.WorkingDirectory -ne (Join-Path $target 'app')) {
        throw 'The shortcut does not target the organized application.'
    }
    'Verified install and reinstall, exact-hash legacy archival, custom data preservation, and the new shortcut.'
}
finally {
    if ((Test-Path -LiteralPath $scratch) -and
        (Resolve-Path -LiteralPath $scratch).Path -eq [IO.Path]::GetFullPath($scratch) -and
        [IO.Path]::GetDirectoryName($scratch) -eq $temp -and
        -not (Get-Item -LiteralPath $scratch).LinkType) {
        Remove-Item -LiteralPath $scratch -Recurse -Force
    }
}
