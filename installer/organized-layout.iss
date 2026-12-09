
const
  LayoutInvalidAttributes = $FFFFFFFF;
  LayoutReparsePoint = $400;

function LayoutGetFileAttributes(const Path: string): Cardinal;
  external 'GetFileAttributesW@kernel32.dll stdcall';

function LayoutHasReparseComponent(Path: string): Boolean;
var
  Attr: Cardinal;
  Parent: string;
begin
  Result := True;
  while Path <> '' do
  begin
    Attr := LayoutGetFileAttributes(Path);
    if (Attr <> LayoutInvalidAttributes) and ((Attr and LayoutReparsePoint) <> 0) then Exit;
    Parent := ExtractFileDir(Path);
    if Parent = Path then Break;
    Path := Parent;
  end;
  Result := False;
end;

procedure RegisterOldExecutable(const OldExecutable: string);
begin
  if FileExists(OldExecutable) and not LayoutHasReparseComponent(OldExecutable) then
  begin
#if Ver < EncodeVer(7,0,0)
    RegisterExtraCloseApplicationsResource(False, OldExecutable);
#else
    RegisterExtraCloseApplicationsResource(OldExecutable);
#endif
  end;
end;

procedure RegisterExtraCloseApplicationsResources;
begin
  RegisterOldExecutable(ExpandConstant('{app}\OwlRec.exe'));
  RegisterOldExecutable(ExpandConstant('{app}\app\RecOwl.exe'));
end;

function SafeInstallLayout: Boolean;
var
  ProgramDirectory, Inventory: string;
begin
  ProgramDirectory := ExpandConstant('{app}\app');
  Inventory := AddBackslash(ProgramDirectory) + 'owlrec-install-layout.v1';
  Result := not LayoutHasReparseComponent(ProgramDirectory) and
            not LayoutHasReparseComponent(Inventory) and
            (not DirExists(ProgramDirectory) or FileExists(Inventory)) and
            not LayoutHasReparseComponent(ExpandConstant('{app}\Videos')) and
            not LayoutHasReparseComponent(ExpandConstant('{app}\tools\ffmpeg'));
end;

procedure ArchiveExactLegacyFile(const Root, RelativePath, ExpectedSha: string);
var
  Source, Destination, DestinationDir: string;
begin
  if (RelativePath = '') or (Length(ExpectedSha) <> 64) or
     (RelativePath[1] = '\') or (Pos(':', RelativePath) > 0) or
     (Pos('..', RelativePath) > 0) or (Pos('/', RelativePath) > 0) then Exit;

  Source := AddBackslash(Root) + RelativePath;
  if not FileExists(Source) or LayoutHasReparseComponent(Source) then Exit;

  Destination := AddBackslash(Root) + '.owlrec-retired\' + ExpectedSha + '\' + RelativePath;
  DestinationDir := ExtractFileDir(Destination);
  if LayoutHasReparseComponent(Destination) or FileExists(Destination) then Exit;
  try
    if (CompareText(GetSHA256OfFile(Source), ExpectedSha) = 0) and
       ForceDirectories(DestinationDir) and not LayoutHasReparseComponent(Destination) then
    begin
      if RenameFile(Source, Destination) then Log('Archived verified flat program file: ' + RelativePath)
      else Log('Retained flat program file: ' + RelativePath);
    end;
  except
    Log('Retained unreadable flat program file: ' + RelativePath);
  end;
end;

procedure ArchiveFlatProgramFiles();
var
  Root, NewExe, OldInventory, Line, Inventory: string;
  Items: TArrayOfString;
  I: Integer;
begin
  Root := ExpandConstant('{app}');
  NewExe := AddBackslash(Root) + 'app\OwlRec.exe';
  Inventory := AddBackslash(Root) + 'app\owlrec-install-layout.v1';
  if not FileExists(NewExe) or not FileExists(Inventory) or
     LayoutHasReparseComponent(NewExe) or LayoutHasReparseComponent(Inventory) then Exit;

  ExtractTemporaryFile('legacy-flat-files.txt');
  OldInventory := ExpandConstant('{tmp}\legacy-flat-files.txt');
  if LoadStringsFromFile(OldInventory, Items) then
    for I := 0 to GetArrayLength(Items) - 1 do
    begin
      Line := Items[I];
      if (Length(Line) > 66) and (Line[65] = ' ') then
        ArchiveExactLegacyFile(Root, Copy(Line, 66, Length(Line)), Copy(Line, 1, 64));
    end;
end;

{ Only repair an existing shortcut targeting a former executable at this exact installation. }
procedure RepairLegacyShortcut(const ShortcutPath: string);
var
  Shell, Link: Variant;
  Root, Target, OldFlat, OldApp, NewExecutable: string;
begin
  if not FileExists(ShortcutPath) or LayoutHasReparseComponent(ShortcutPath) then Exit;
  Root := ExpandConstant('{app}');
  NewExecutable := AddBackslash(Root) + 'app\OwlRec.exe';
  if not FileExists(NewExecutable) or LayoutHasReparseComponent(NewExecutable) then Exit;
  OldFlat := AddBackslash(Root) + 'OwlRec.exe';
  OldApp := AddBackslash(Root) + 'app\RecOwl.exe';
  try
    Shell := CreateOleObject('WScript.Shell');
    Link := Shell.CreateShortcut(ShortcutPath);
    Target := Link.TargetPath;
    if ((CompareText(Target, OldFlat) <> 0) and (CompareText(Target, OldApp) <> 0)) or FileExists(Target) then Exit;
    Link.TargetPath := NewExecutable;
    if (CompareText(Link.WorkingDirectory, Root) = 0) then Link.WorkingDirectory := ExtractFileDir(NewExecutable);
    if (CompareText(Link.IconLocation, Target + ',0') = 0) then Link.IconLocation := NewExecutable + ',0';
    Link.Save;
  except
    Log('Left legacy shortcut unchanged: ' + ShortcutPath);
  end;
end;
