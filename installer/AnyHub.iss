; Optional Inno Setup script for building an Inno-based installer in CI or locally.
#define MyAppName "AnyHub"
#define MyAppVersion "1.0.0"
#define MyAppPublisher "AnyHub Open Source"
#define MyAppURL "https://github.com/Daynight2U/AnyHub"
#define MyAppExeName "AnyHub.exe"

[Setup]
AppId={{8D7F215E-9A5C-4D2E-B6D1-ANYHUB000100}
AppName={#MyAppName}
AppVersion={#MyAppVersion}
AppPublisher={#MyAppPublisher}
AppPublisherURL={#MyAppURL}
DefaultDirName={localappdata}\Programs\{#MyAppName}
PrivilegesRequired=lowest
OutputDir=..\dist
OutputBaseFilename=AnyHub-v{#MyAppVersion}-win-x64-InnoSetup
SetupIconFile=..\src\AnyHub\assets\app.ico
Compression=lzma2/ultra64
SolidCompression=yes
WizardStyle=modern

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "desktopicon"; Description: "Create a desktop shortcut"; GroupDescription: "Additional icons:"
Name: "autostart"; Description: "Launch AnyHub silently at Windows startup"; GroupDescription: "Startup:"; Flags: unchecked

[Files]
Source: "..\dist\portable\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{autoprograms}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"; IconFilename: "{app}\assets\app.ico"
Name: "{autodesktop}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"; IconFilename: "{app}\assets\app.ico"; Tasks: desktopicon

[Registry]
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Run"; ValueType: string; ValueName: "AnyHub"; ValueData: """{app}\{#MyAppExeName}"" --minimized"; Flags: uninsdeletevalue; Tasks: autostart

[Run]
Filename: "{app}\{#MyAppExeName}"; Description: "Launch AnyHub"; Flags: nowait postinstall skipifsilent
