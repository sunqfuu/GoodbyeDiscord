#define SourceRoot GetEnv("GODBYEDISCORD_SOURCE_DIR")
#ifndef SourceRoot
  #define SourceRoot "."
#endif

#ifndef AppVersion
  #define AppVersion "2.1.2"
#endif

[Setup]
AppId={{B6AF09A5-45E9-4F3A-9E74-7EB8C7D4E9B1}}
AppName=Goodbye Discord
AppVersion={#AppVersion}
VersionInfoVersion={#AppVersion}.0
VersionInfoProductVersion={#AppVersion}
AppPublisher=sunqfu
AppCopyright=MIT License
DefaultDirName={autopf}\Goodbye Discord
DefaultGroupName=Goodbye Discord
UninstallDisplayName=Goodbye Discord {#AppVersion}
UninstallDisplayIcon={app}\GoodbyeDiscord.exe
OutputDir={#SourceRoot}\publish
OutputBaseFilename=GoodbyeDiscord-v{#AppVersion}-Setup-win-x64
Compression=lzma2/ultra
SolidCompression=yes
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
PrivilegesRequired=admin
SetupIconFile={#SourceRoot}\favicon.ico
LicenseFile={#SourceRoot}\..\..\LICENSE
UsePreviousAppDir=yes

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "desktopicon"; Description: "Create a desktop shortcut"; GroupDescription: "Shortcuts:"

[Files]
Source: "{#SourceRoot}\publish\GoodbyeDiscord-v{#AppVersion}-win-x64\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{autoprograms}\Goodbye Discord"; Filename: "{app}\GoodbyeDiscord.exe"
Name: "{autodesktop}\Goodbye Discord"; Filename: "{app}\GoodbyeDiscord.exe"; Tasks: desktopicon

[Run]
Filename: "{app}\GoodbyeDiscord.exe"; Description: "Launch Goodbye Discord"; Flags: nowait postinstall skipifsilent

[UninstallDelete]
Type: files; Name: "{app}\setup.install"

[Code]
procedure CurStepChanged(CurStep: TSetupStep);
begin
  if CurStep = ssPostInstall then
    SaveStringToFile(ExpandConstant('{app}\setup.install'), 'setup', False);
end;
