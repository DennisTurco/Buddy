; Windows installer for Buddy (Inno Setup 6). Built by .github/workflows/release.yml from the self-contained publish
; in out\Buddy: iscc /DAppVersion=1.4.0 /DSource=out\Buddy packaging\windows\buddy.iss
; Per-user (no administrator rights): the program goes to %LOCALAPPDATA%\Programs\Buddy; settings, logs and
; conversations stay in %APPDATA%\Buddy and are kept when Buddy is uninstalled.

#ifndef AppVersion
  #define AppVersion "0.0.0"
#endif
#ifndef Source
  #define Source "..\..\out\Buddy"
#endif

[Setup]
AppId={{6F1B3E2A-6C1D-4E59-9A0B-8B6A2C7D4E10}
AppName=Buddy
AppVersion={#AppVersion}
AppPublisher=Buddy
DefaultDirName={localappdata}\Programs\Buddy
DefaultGroupName=Buddy
DisableProgramGroupPage=yes
PrivilegesRequired=lowest
OutputBaseFilename=Buddy-{#AppVersion}-setup
OutputDir=..\..\out
SetupIconFile=..\..\src\Buddy.App\buddy.ico
UninstallDisplayIcon={app}\Buddy.App.exe
Compression=lzma2
SolidCompression=yes
WizardStyle=modern
CloseApplications=yes
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible

[Languages]
Name: "italian"; MessagesFile: "compiler:Languages\Italian.isl"

[Tasks]
Name: "desktopicon"; Description: "Icona sul desktop"; GroupDescription: "Icone:"; Flags: unchecked

[Files]
Source: "{#Source}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{group}\Buddy"; Filename: "{app}\Buddy.App.exe"
Name: "{userdesktop}\Buddy"; Filename: "{app}\Buddy.App.exe"; Tasks: desktopicon

[Run]
Filename: "{app}\Buddy.App.exe"; Description: "Avvia Buddy"; Flags: nowait postinstall skipifsilent