; The Windows installer, built with Inno Setup 6 by installer/build.ps1 (which the release workflow runs).
; It installs the self-contained publish output for the current user only, so it needs no admin rights,
; and it's unsigned for now (see issue #22). build.ps1 passes AppVersion (the tag without its "v", such
; as 1.2.0 or 1.2.0-beta.1), NumericVersion (1.2.0, for the file's version resource), SourceDir and OutputDir.

#ifndef AppVersion
  #error Pass /DAppVersion=1.2.3 (build.ps1 does)
#endif
#ifndef NumericVersion
  #define NumericVersion AppVersion
#endif
#ifndef SourceDir
  #error Pass /DSourceDir=<the dotnet publish folder> (build.ps1 does)
#endif
#ifndef OutputDir
  #define OutputDir "."
#endif

#define AppName "Ancilla"
#define AppExe "Ancilla.App.exe"

[Setup]
; Never change AppId: Windows uses it to find an installed Ancilla to upgrade or uninstall.
AppId={{6F1D2C0B-8E54-4C3A-9B57-2A4E8D3F1C77}
AppName={#AppName}
AppVersion={#AppVersion}
AppVerName={#AppName} {#AppVersion}
AppPublisher=Ancilla (unofficial fan project)
AppPublisherURL=https://github.com/stuartmccoll/ancilla
AppSupportURL=https://github.com/stuartmccoll/ancilla/issues
AppUpdatesURL=https://github.com/stuartmccoll/ancilla/releases
VersionInfoVersion={#NumericVersion}
; Per user, in %LOCALAPPDATA%\Programs\Ancilla: no admin prompt, and the same for every user.
PrivilegesRequired=lowest
DefaultDirName={autopf}\{#AppName}
DisableProgramGroupPage=yes
; Always its own folder, since an upgrade clears it first (see [InstallDelete]).
DisableDirPage=yes
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
; Windows 10 version 1809, the app's TargetPlatformMinVersion.
MinVersion=10.0.17763
UninstallDisplayIcon={app}\{#AppExe}
; The installer's own icon (the app's comes from its MauiIcon). Made from the favicon suite's PNGs.
SetupIconFile=..\branding\favicon-suite\ancilla-app.ico
UninstallDisplayName={#AppName}
; Close a running Ancilla before upgrading it.
CloseApplications=yes
OutputDir={#OutputDir}
OutputBaseFilename=Ancilla-{#AppVersion}-win-x64-setup
Compression=lzma2/max
SolidCompression=yes
WizardStyle=modern

[Languages]
Name: "en"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"; Flags: unchecked

[Files]
Source: "{#SourceDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[InstallDelete]
; An upgrade replaces the app's files rather than mixing two versions' assemblies.
Type: filesandordirs; Name: "{app}\*"

[Icons]
Name: "{autoprograms}\{#AppName}"; Filename: "{app}\{#AppExe}"
Name: "{autodesktop}\{#AppName}"; Filename: "{app}\{#AppExe}"; Tasks: desktopicon

[Run]
Filename: "{app}\{#AppExe}"; Description: "{cm:LaunchProgram,{#AppName}}"; Flags: nowait postinstall skipifsilent

; Uninstalling leaves the archive, film cache, logs and kept sign-in in the user's data folders: the
; website's getting started guide says where to find them.
