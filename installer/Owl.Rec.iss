#ifndef MyAppVersion
  #define MyAppVersion "2.10.21"
#endif

[Setup]
AppId={{A9C4F1E2-5B7D-4E81-9C3A-2D8F6E1B4C90}
AppName=Owl.Rec
AppVersion={#MyAppVersion}
AppVerName=Owl.Rec beta {#MyAppVersion}
AppPublisher=XiaoMo
AppPublisherURL=https://github.com/XiaoMo-1119/Owl.Rec
AppSupportURL=https://github.com/XiaoMo-1119/Owl.Rec/issues
AppUpdatesURL=https://github.com/XiaoMo-1119/Owl.Rec/releases
PrivilegesRequired=admin
UsePreviousAppDir=yes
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
var
  LegacyDirResolved: string;
  PrevUserOwlRecDir: string;
  LegacyCustomInstall: Boolean;
  ExistingInstall: Boolean;

procedure ResolveLegacyInstallDir();
var
  UninstKey, RegDir: string;
begin
  LegacyDirResolved := '';
  LegacyCustomInstall := False;
  UninstKey := 'Software\Microsoft\Windows\CurrentVersion\Uninstall\{7E8E1E6B-8C43-4D6B-9E88-7F2B41C5A901}_is1';

  if RegQueryStringValue(HKEY_CURRENT_USER, UninstKey, 'InstallLocation', RegDir) or
     RegQueryStringValue(HKEY_CURRENT_USER, UninstKey, 'Inno Setup: App Path', RegDir) then
  begin
    RegDir := RemoveBackslash(Trim(RegDir));
    if (RegDir <> '') and (CompareText(RegDir, RemoveBackslash(ExpandConstant('{localappdata}\Programs\OWLREC'))) <> 0) then
    begin
      LegacyCustomInstall := True;
    end;
    LegacyDirResolved := RegDir;
  end;

  if LegacyDirResolved = '' then
  begin
    LegacyDirResolved := RemoveBackslash(ExpandConstant('{localappdata}\Programs\OWLREC'));
  end;

  PrevUserOwlRecDir := RemoveBackslash(ExpandConstant('{localappdata}\Programs\Owl.Rec'));
end;

function MoveDirectoryContentsSafe(const SrcDir, DstDir: string): Boolean;
var
  FindRec: TFindRec;
  SrcPath, DstPath: string;
begin
  Result := True;
  if not DirExists(SrcDir) then Exit;
  if LayoutHasReparseComponent(SrcDir) or LayoutHasReparseComponent(DstDir) then
  begin
    Result := False;
    Exit;
  end;
  if not DirExists(DstDir) then
  begin
    if not ForceDirectories(DstDir) then
    begin
      Result := False;
      Exit;
    end;
  end;

  if FindFirst(AddBackslash(SrcDir) + '*', FindRec) then
  begin
    try
      repeat
        if (FindRec.Name = '.') or (FindRec.Name = '..') then Continue;
        SrcPath := AddBackslash(SrcDir) + FindRec.Name;
        DstPath := AddBackslash(DstDir) + FindRec.Name;

        if (FindRec.Attributes and FILE_ATTRIBUTE_DIRECTORY) <> 0 then
        begin
          if not MoveDirectoryContentsSafe(SrcPath, DstPath) then
            Result := False;
        end
        else
        begin
          if LayoutHasReparseComponent(SrcPath) or LayoutHasReparseComponent(DstPath) or FileExists(DstPath) then
          begin
            { Never overwrite or delete an existing file in destination on collision }
            Result := False;
          end
          else if not RenameFile(SrcPath, DstPath) then
          begin
            if FileCopy(SrcPath, DstPath, False) and FileExists(DstPath) then
              DeleteFile(SrcPath)
            else
              Result := False;
          end;
        end;
      until not FindNext(FindRec);
    finally
      FindClose(FindRec);
    end;
  end;
end;

procedure CleanupLegacyOwlRecInstall();
begin
  { Do not recursively delete any separate installation. It can contain user
    data not listed in its installer, even when its Videos directory moved. }
  if (LegacyDirResolved <> '') and not DirExists(LegacyDirResolved) then
  begin
    DeleteFile(ExpandConstant('{userdesktop}\OWLREC.lnk'));
    DeleteFile(ExpandConstant('{commondesktop}\OWLREC.lnk'));
    RegDeleteValue(HKEY_CURRENT_USER, 'Software\Microsoft\Windows\CurrentVersion\Run', 'OWLREC');
    RegDeleteKeyIncludingSubkeys(HKEY_CURRENT_USER, 'Software\Microsoft\Windows\CurrentVersion\Uninstall\{7E8E1E6B-8C43-4D6B-9E88-7F2B41C5A901}_is1');
  end;
end;

function PrepareToInstall(var NeedsRestart: Boolean): string;
begin
  Result := '';
  if not SafeInstallLayout then Result := ExpandConstant('{cm:UnsafeInstallLayout}');
end;

procedure CurStepChanged(CurStep: TSetupStep);
var
  OldVideos, PrevUserVideos, NewVideos: string;
begin
  if CurStep = ssInstall then
  begin
    ResolveLegacyInstallDir();
    ExistingInstall := FileExists(ExpandConstant('{app}\OwlRec.exe')) or
                       FileExists(ExpandConstant('{app}\app\OwlRec.exe')) or
                       FileExists(ExpandConstant('{app}\unins000.exe'));
    if ExistingInstall then Exit;

    if (LegacyDirResolved <> '') and
       (CompareText(LegacyDirResolved, RemoveBackslash(ExpandConstant('{app}'))) <> 0) and
       DirExists(LegacyDirResolved) then
    begin
      OldVideos := AddBackslash(LegacyDirResolved) + 'Videos';
      NewVideos := AddBackslash(ExpandConstant('{app}')) + 'Videos';
      if DirExists(OldVideos) then
      begin
        if not LayoutHasReparseComponent(OldVideos) then MoveDirectoryContentsSafe(OldVideos, NewVideos);
      end;
    end;

    if (PrevUserOwlRecDir <> '') and
       (CompareText(PrevUserOwlRecDir, RemoveBackslash(ExpandConstant('{app}'))) <> 0) and
       DirExists(PrevUserOwlRecDir) then
    begin
      PrevUserVideos := AddBackslash(PrevUserOwlRecDir) + 'Videos';
      NewVideos := AddBackslash(ExpandConstant('{app}')) + 'Videos';
      if DirExists(PrevUserVideos) then
      begin
        if not LayoutHasReparseComponent(PrevUserVideos) then MoveDirectoryContentsSafe(PrevUserVideos, NewVideos);
      end;
    end;
  end
  else if CurStep = ssPostInstall then
  begin
    if not ExistingInstall then CleanupLegacyOwlRecInstall();
    ArchiveFlatProgramFiles();
  end;
end;
