#ifndef MyAppVersion
  #define MyAppVersion "1.0.10"
#endif

[Setup]
AppId={{A9C4F1E2-5B7D-4E81-9C3A-2D8F6E1B4C90}
AppName=Owl.Rec
AppVersion={#MyAppVersion}
AppVerName=Owl.Rec v{#MyAppVersion}
AppPublisher=XiaoMo
AppPublisherURL=https://github.com/XiaoMo-1119/Owl.Rec
AppSupportURL=https://github.com/XiaoMo-1119/Owl.Rec/issues
AppUpdatesURL=https://github.com/XiaoMo-1119/Owl.Rec/releases
PrivilegesRequired=admin
UsePreviousAppDir=yes
UsePreviousGroup=no
DisableDirPage=no
AlwaysShowDirOnReadyPage=yes
DefaultDirName={commonpf32}\Owl.Rec
DefaultGroupName=Owl.Rec
AllowNoIcons=yes
OutputDir=..\dist\releases
OutputBaseFilename=Owl.Rec-v{#MyAppVersion}-Setup
SetupIconFile=..\src\OwlRec.App\Assets\owlrec.ico
UninstallDisplayIcon={app}\app\OwlRec.exe
Compression=lzma2/ultra64
LZMAUseSeparateProcess=yes
SolidCompression=yes
WizardStyle=modern
ShowLanguageDialog=yes
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
CloseApplications=yes
RestartApplications=no
ChangesAssociations=yes

[Languages]
Name: "zh_tw"; MessagesFile: "Languages\ChineseTraditional.isl"
Name: "zh_cn"; MessagesFile: "Languages\ChineseSimplified.isl"
Name: "english"; MessagesFile: "compiler:Default.isl"

[CustomMessages]
english.UninstallApp=Uninstall Owl.Rec
english.UnsafeInstallLayout=Choose an installation folder that does not use junctions or symbolic links for the program, recordings, or FFmpeg folders.
zh_tw.UnsafeInstallLayout=請選擇未對程式、錄影或 FFmpeg 資料夾使用目錄連接或符號連結的安裝位置。
zh_cn.UnsafeInstallLayout=请选择未对程序、录像或 FFmpeg 文件夹使用目录联接或符号链接的安装位置。

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"

[Files]
Source: "legacy-flat-files.txt"; Flags: dontcopy
Source: "..\dist\Owl.Rec\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Dirs]
Name: "{app}\Videos"; Permissions: users-modify
Name: "{app}\tools\ffmpeg"; Permissions: users-modify

[Icons]
Name: "{group}\Owl.Rec"; Filename: "{app}\app\OwlRec.exe"; IconFilename: "{app}\app\OwlRec.exe"; WorkingDir: "{app}\app"
Name: "{group}\{cm:UninstallApp}"; Filename: "{uninstallexe}"
Name: "{autodesktop}\Owl.Rec"; Filename: "{app}\app\OwlRec.exe"; IconFilename: "{app}\app\OwlRec.exe"; WorkingDir: "{app}\app"; Tasks: desktopicon

[Run]
Filename: "{app}\app\OwlRec.exe"; Description: "{cm:LaunchProgram,Owl.Rec}"; Flags: nowait postinstall skipifsilent runasoriginaluser
Filename: "{app}\app\OwlRec.exe"; Flags: nowait postinstall skipifnotsilent runasoriginaluser

[Code]
#include "organized-layout.iss"
function PrepareToInstall(var NeedsRestart: Boolean): string;
begin
  Result := '';
  if not SafeInstallLayout then Result := ExpandConstant('{cm:UnsafeInstallLayout}');
end;

procedure CurStepChanged(CurStep: TSetupStep);
begin
  if CurStep = ssPostInstall then
  begin
    { Never scan or relocate another installation or its recordings. The shared AppId keeps the previous install directory by default. }
    ArchiveFlatProgramFiles();
    RepairLegacyShortcut(ExpandConstant('{commondesktop}\Owl.Rec.lnk'));
    RepairLegacyShortcut(ExpandConstant('{commondesktop}\RecOwl.lnk'));
    RepairLegacyShortcut(ExpandConstant('{commonprograms}\Owl.Rec\Owl.Rec.lnk'));
    RepairLegacyShortcut(ExpandConstant('{commonprograms}\RecOwl\RecOwl.lnk'));
  end;
end;
