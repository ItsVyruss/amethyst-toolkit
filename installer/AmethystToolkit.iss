; Inno Setup script for the Amethyst Toolkit installer.
; Built by .github/workflows/release.yml:
;   ISCC.exe /DAppVersion=1.2.3 /DSourceDir=<publish folder> /DOutputDir=<dist folder> installer\AmethystToolkit.iss
; Per-user install: no admin rights needed to install, and the app can update itself silently.

#ifndef AppVersion
  #define AppVersion "0.0.0"
#endif
#ifndef SourceDir
  #define SourceDir "..\publish\app"
#endif
#ifndef OutputDir
  #define OutputDir "..\dist"
#endif

[Setup]
AppId={{6E1B2C7A-4F0D-4C8B-9A71-3D2E5F6A8B90}
AppName=Amethyst Toolkit
AppVersion={#AppVersion}
AppVerName=Amethyst Toolkit {#AppVersion}
AppPublisher=Amethyst OC
AppPublisherURL=https://amethystoc.net
AppSupportURL=https://github.com/ItsVyruss/amethyst-toolkit/issues
AppUpdatesURL=https://github.com/ItsVyruss/amethyst-toolkit/releases
DefaultDirName={localappdata}\Programs\Amethyst Toolkit
DisableDirPage=yes
DisableProgramGroupPage=yes
DisableReadyPage=yes
PrivilegesRequired=lowest
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0.19041
OutputDir={#OutputDir}
OutputBaseFilename=AmethystToolkit-{#AppVersion}-setup-win-x64
SetupIconFile=..\src\Amethyst.App\Assets\amethyst.ico
UninstallDisplayIcon={app}\AmethystToolkit.exe
UninstallDisplayName=Amethyst Toolkit
LicenseFile=..\LICENSE
Compression=lzma2/max
SolidCompression=yes
WizardStyle=modern
CloseApplications=yes
RestartApplications=no

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "desktopicon"; Description: "Create a desktop shortcut"; Flags: unchecked

[Files]
Source: "{#SourceDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{userprograms}\Amethyst Toolkit"; Filename: "{app}\AmethystToolkit.exe"
Name: "{userdesktop}\Amethyst Toolkit"; Filename: "{app}\AmethystToolkit.exe"; Tasks: desktopicon

[Run]
; Interactive install: offer to launch. Silent install (self-update): relaunch automatically.
Filename: "{app}\AmethystToolkit.exe"; Description: "Open Amethyst Toolkit"; Flags: nowait postinstall skipifsilent
Filename: "{app}\AmethystToolkit.exe"; Flags: nowait; Check: WizardSilent

; Settings, backups and imported profiles in %LOCALAPPDATA%\AmethystToolkit are deliberately left on uninstall,
; so undo data survives a reinstall. The uninstaller says where they are.
[Code]
procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
begin
  if (CurUninstallStep = usPostUninstall) and not UninstallSilent then
    MsgBox('Amethyst Toolkit has been removed. Tweaks you applied are still in place.' + #13#10 + #13#10 +
      'Your settings and undo backups were kept in:' + #13#10 + ExpandConstant('{localappdata}\AmethystToolkit') + #13#10 + #13#10 +
      'Reinstall to undo changes, or delete that folder if you no longer need it.', mbInformation, MB_OK);
end;
