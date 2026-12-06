; Omega Ground Control Station installer.
; Build the publish output first:
;   .\scripts\publish.ps1 -Runtime win-x64 -Mode framework-dependent -Version 1.2.0
; Then compile this file with the helper (recommended) or Inno Setup 6 directly:
;   .\scripts\build-installer.ps1 -Mode framework-dependent -Version 1.2.0
;   iscc /DMyAppVersion=1.2.0 installer\OmegaGCS.iss
;
; The station writes settings, logs, sessions, routes and crash reports under
; %LOCALAPPDATA%\OmegaGCS, so the install directory can stay read-only. A first run
; migrates the old app-directory settings and moves the legacy LogDataFile when possible.
;
; The result is unsigned. Sign it and the published binaries with a CA-issued
; code-signing certificate before deploying to a Smart App Control host.

#define MyAppName "Omega Ground Control Station"
#ifndef MyAppVersion
  #define MyAppVersion "1.0.0"
#endif
#ifndef PublishDir
  #define PublishDir "..\artifacts\publish\win-x64-framework-dependent"
#endif
#define MyAppPublisher "Omega GCS"
#define MyAppExeName "Omega Ground Control Station.exe"

[Setup]
AppId={{5E7E2F1A-4C57-4A0B-9C3D-8A7B6C5D4E3F}
AppName={#MyAppName}
AppVersion={#MyAppVersion}
AppPublisher={#MyAppPublisher}
DefaultDirName={autopf}\Omega GCS
DefaultGroupName={#MyAppName}
OutputDir=..\artifacts\installer
OutputBaseFilename=OmegaGCS-Setup-{#MyAppVersion}
Compression=lzma2
SolidCompression=yes
WizardStyle=modern
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
UninstallDisplayIcon={app}\{#MyAppExeName}
PrivilegesRequired=lowest
PrivilegesRequiredOverridesAllowed=dialog

[Tasks]
Name: "desktopicon"; Description: "Create a desktop shortcut"; GroupDescription: "Additional icons:"

[Files]
Source: "{#PublishDir}\*"; DestDir: "{app}"; Flags: recursesubdirs createallsubdirs ignoreversion

[Icons]
Name: "{group}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"
Name: "{group}\Uninstall {#MyAppName}"; Filename: "{uninstallexe}"
Name: "{autodesktop}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"; Tasks: desktopicon

[Run]
Filename: "{app}\{#MyAppExeName}"; Description: "Launch {#MyAppName}"; Flags: nowait postinstall skipifsilent

[Code]
// WebView2 is required for the 3D globe. The runtime is present on most Windows 11
// machines and is a documented prerequisite; the app still starts without the globe.
