#ifndef MyAppVersion
  #define MyAppVersion "1.3.0"
#endif

[Setup]
AppId={{7E8E1E6B-8C43-4D6B-9E88-7F2B41C5A901}
AppName=OWLREC
AppVersion={#MyAppVersion}
AppVerName=OWLREC beta {#MyAppVersion}
AppPublisher=Kaice_TW
AppPublisherURL=https://github.com/Kaice1119/OWLREC
AppSupportURL=https://github.com/Kaice1119/OWLREC/issues
AppUpdatesURL=https://github.com/Kaice1119/OWLREC/releases
PrivilegesRequired=lowest
DefaultDirName={localappdata}\Programs\OWLREC
DefaultGroupName=OWLREC
AllowNoIcons=yes
OutputDir=..\dist\releases
OutputBaseFilename=OWLREC-v{#MyAppVersion}-Setup
SetupIconFile=..\src\OwlRec.App\Assets\owlrec.ico
UninstallDisplayIcon={app}\OwlRec.exe
Compression=lzma2/max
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
english.UninstallApp=Uninstall OWLREC

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"

[Files]
Source: "..\dist\OWLREC\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{group}\OWLREC"; Filename: "{app}\OwlRec.exe"; IconFilename: "{app}\OwlRec.exe"
Name: "{group}\{cm:UninstallApp}"; Filename: "{uninstallexe}"
Name: "{autodesktop}\OWLREC"; Filename: "{app}\OwlRec.exe"; IconFilename: "{app}\OwlRec.exe"; Tasks: desktopicon

[Run]
Filename: "{app}\OwlRec.exe"; Description: "{cm:LaunchProgram,OWLREC}"; Flags: nowait postinstall skipifsilent
