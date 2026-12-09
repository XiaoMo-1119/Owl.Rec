#ifndef MyAppVersion
  #define MyAppVersion "2.10.10"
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
UsePreviousAppDir=no
DefaultDirName={commonpf32}\Owl.Rec
DefaultGroupName=Owl.Rec
AllowNoIcons=yes
OutputDir=..\dist\releases
OutputBaseFilename=Owl.Rec-v{#MyAppVersion}-Setup
SetupIconFile=..\src\OwlRec.App\Assets\owlrec.ico
UninstallDisplayIcon={app}\OwlRec.exe
Compression=lzma2/ultra64
LZMAUseSeparateProcess=yes
SolidCompression=yes
WizardStyle=modern
ShowLanguageDialog=yes
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
CloseApplications=yes
RestartApplications=yes
ChangesAssociations=yes

[Languages]
Name: "zh_tw"; MessagesFile: "Languages\ChineseTraditional.isl"
Name: "zh_cn"; MessagesFile: "Languages\ChineseSimplified.isl"
Name: "english"; MessagesFile: "compiler:Default.isl"

[CustomMessages]
english.UninstallApp=Uninstall Owl.Rec

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"

[Files]
Source: "..\dist\Owl.Rec\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Dirs]
Name: "{app}\Videos"; Permissions: users-modify
Name: "{app}\tools\ffmpeg"; Permissions: users-modify

[InstallDelete]
; Exact app-owned assets shipped in v2.9.22 before splitting TFT UI out of wwwroot.
Type: files; Name: "{app}\wwwroot\assets\index-D51R49Uo.js"
Type: files; Name: "{app}\wwwroot\assets\index-zfN-MfmH.css"
Type: filesandordirs; Name: "{app}\cs"
Type: filesandordirs; Name: "{app}\de"
Type: filesandordirs; Name: "{app}\es"
Type: filesandordirs; Name: "{app}\fr"
Type: filesandordirs; Name: "{app}\it"
Type: filesandordirs; Name: "{app}\ja"
Type: filesandordirs; Name: "{app}\ko"
Type: filesandordirs; Name: "{app}\pl"
Type: filesandordirs; Name: "{app}\pt-BR"
Type: filesandordirs; Name: "{app}\ru"
Type: filesandordirs; Name: "{app}\tr"

[Icons]
Name: "{group}\Owl.Rec"; Filename: "{app}\OwlRec.exe"; IconFilename: "{app}\OwlRec.exe"
Name: "{group}\{cm:UninstallApp}"; Filename: "{uninstallexe}"
Name: "{autodesktop}\Owl.Rec"; Filename: "{app}\OwlRec.exe"; IconFilename: "{app}\OwlRec.exe"; Tasks: desktopicon

[Run]
Filename: "{app}\OwlRec.exe"; Description: "{cm:LaunchProgram,Owl.Rec}"; Flags: nowait postinstall skipifsilent runasoriginaluser
Filename: "{app}\OwlRec.exe"; Flags: nowait postinstall skipifnotsilent runasoriginaluser

[Code]
var
  LegacyDirResolved: string;
  PrevUserOwlRecDir: string;
  LegacyCustomInstall: Boolean;
  VideosMigratedSafely: Boolean;
  PrevUserVideosMigratedSafely: Boolean;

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

procedure CloseRunningOwlRecProcess();
var
  ResultCode: Integer;
begin
  { Ask any running legacy OwlRec instance to exit cleanly so files & single-instance mutex are free }
  Exec(ExpandConstant('{sys}\taskkill.exe'), '/IM OwlRec.exe /T', '', SW_HIDE, ewWaitUntilTerminated, ResultCode);
  Sleep(600);
  Exec(ExpandConstant('{sys}\taskkill.exe'), '/F /IM OwlRec.exe /T', '', SW_HIDE, ewWaitUntilTerminated, ResultCode);
  Sleep(250);
end;

function MoveDirectoryContentsSafe(const SrcDir, DstDir: string): Boolean;
var
  FindRec: TFindRec;
  SrcPath, DstPath: string;
begin
  Result := True;
  if not DirExists(SrcDir) then Exit;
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
          if FileExists(DstPath) then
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
var
  OldVideos, OldProgramsGroup, UninstExe: string;
  OldDirRemoved: Boolean;
begin
  OldDirRemoved := False;

  if (LegacyDirResolved <> '') and
     (CompareText(LegacyDirResolved, RemoveBackslash(ExpandConstant('{app}'))) <> 0) and
     DirExists(LegacyDirResolved) then
  begin
    OldVideos := AddBackslash(LegacyDirResolved) + 'Videos';
    { Only remove the whole legacy folder if either there was no Videos folder or every video moved safely }
    if (not DirExists(OldVideos)) or VideosMigratedSafely then
    begin
      UninstExe := AddBackslash(LegacyDirResolved) + 'unins000.exe';
      if DelTree(LegacyDirResolved, True, True, True) then
      begin
        OldDirRemoved := True;
      end;
    end;
  end
  else if LegacyDirResolved = '' then
  begin
    OldDirRemoved := True;
  end;

  { Always clean up legacy shortcuts and Run entry only when old install was removed (or default OWLREC dir is gone) }
  if OldDirRemoved or (not DirExists(LegacyDirResolved)) then
  begin
    OldProgramsGroup := ExpandConstant('{userprograms}\OWLREC');
    if DirExists(OldProgramsGroup) then
      DelTree(OldProgramsGroup, True, True, True);

    if FileExists(ExpandConstant('{userdesktop}\OWLREC.lnk')) then
      DeleteFile(ExpandConstant('{userdesktop}\OWLREC.lnk'));

    if FileExists(ExpandConstant('{commondesktop}\OWLREC.lnk')) then
      DeleteFile(ExpandConstant('{commondesktop}\OWLREC.lnk'));

    RegDeleteValue(HKEY_CURRENT_USER, 'Software\Microsoft\Windows\CurrentVersion\Run', 'OWLREC');
    RegDeleteKeyIncludingSubkeys(HKEY_CURRENT_USER, 'Software\Microsoft\Windows\CurrentVersion\Uninstall\{7E8E1E6B-8C43-4D6B-9E88-7F2B41C5A901}_is1');
  end;

  if (PrevUserOwlRecDir <> '') and
     (CompareText(PrevUserOwlRecDir, RemoveBackslash(ExpandConstant('{app}'))) <> 0) and
     DirExists(PrevUserOwlRecDir) then
  begin
    OldVideos := AddBackslash(PrevUserOwlRecDir) + 'Videos';
    if (not DirExists(OldVideos)) or PrevUserVideosMigratedSafely then
    begin
      if DelTree(PrevUserOwlRecDir, True, True, True) then
      begin
        OldProgramsGroup := ExpandConstant('{userprograms}\Owl.Rec');
        if DirExists(OldProgramsGroup) then
          DelTree(OldProgramsGroup, True, True, True);
        if FileExists(ExpandConstant('{userdesktop}\Owl.Rec.lnk')) then
          DeleteFile(ExpandConstant('{userdesktop}\Owl.Rec.lnk'));
        RegDeleteKeyIncludingSubkeys(HKEY_CURRENT_USER, 'Software\Microsoft\Windows\CurrentVersion\Uninstall\{A9C4F1E2-5B7D-4E81-9C3A-2D8F6E1B4C90}_is1');
      end;
    end;
  end;
end;

procedure CurStepChanged(CurStep: TSetupStep);
var
  OldVideos, PrevUserVideos, NewVideos: string;
begin
  if CurStep = ssInstall then
  begin
    ResolveLegacyInstallDir();
    CloseRunningOwlRecProcess();
    VideosMigratedSafely := True;
    PrevUserVideosMigratedSafely := True;

    if (LegacyDirResolved <> '') and
       (CompareText(LegacyDirResolved, RemoveBackslash(ExpandConstant('{app}'))) <> 0) and
       DirExists(LegacyDirResolved) then
    begin
      OldVideos := AddBackslash(LegacyDirResolved) + 'Videos';
      NewVideos := AddBackslash(ExpandConstant('{app}')) + 'Videos';
      if DirExists(OldVideos) then
      begin
        VideosMigratedSafely := MoveDirectoryContentsSafe(OldVideos, NewVideos);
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
        PrevUserVideosMigratedSafely := MoveDirectoryContentsSafe(PrevUserVideos, NewVideos);
      end;
    end;
  end
  else if CurStep = ssPostInstall then
  begin
    CleanupLegacyOwlRecInstall();
  end;
end;
