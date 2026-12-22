; Inno Setup script for Free Game Launcher. Built by publish.ps1, which passes the version and file paths:
;   ISCC /DAppVersion=0.1.0 /DAppExe=<published FreeGameLauncher.exe> /DLicense=<OFL.txt> setup-script\FreeGameLauncher.iss
#ifndef AppVersion
  #define AppVersion "0.0.0"
#endif
#ifndef AppExe
  #define AppExe "..\src\FreeGameLauncher.App\bin\Release\net10.0-windows\win-x64\publish\FreeGameLauncher.exe"
#endif
#ifndef License
  #define License "..\src\FreeGameLauncher.App\Fonts\OFL.txt"
#endif

[Setup]
; Never change AppId: Windows uses it to know a new setup is an update of the installed app.
AppId={{6B1E3F42-9C1D-4D7A-8E1B-2F5A7C3D9E10}
AppName=Free Game Launcher
AppVersion={#AppVersion}
AppVerName=Free Game Launcher {#AppVersion}
AppPublisher=Free Game Launcher
VersionInfoVersion={#AppVersion}
; Installs for the current user without asking for admin rights; the first page offers "all users" instead.
PrivilegesRequired=lowest
PrivilegesRequiredOverridesAllowed=dialog
DefaultDirName={autopf}\Free Game Launcher
DisableProgramGroupPage=yes
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0
OutputDir=..\installable
OutputBaseFilename=FreeGameLauncher-Setup-{#AppVersion}
SetupIconFile=..\src\FreeGameLauncher.App\Assets\app.ico
UninstallDisplayIcon={app}\FreeGameLauncher.exe
UninstallDisplayName=Free Game Launcher
WizardStyle=modern
Compression=lzma2/max
SolidCompression=yes
; The app's single-instance lock: setup asks to close a running copy before it replaces the exe.
AppMutex=FreeGameLauncher-SingleInstance
CloseApplications=yes

[Tasks]
Name: desktopicon; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"; Flags: unchecked

[Files]
Source: "{#AppExe}"; DestDir: "{app}"; DestName: "FreeGameLauncher.exe"; Flags: ignoreversion
Source: "{#License}"; DestDir: "{app}"; DestName: "OFL.txt"; Flags: ignoreversion

[Icons]
Name: "{autoprograms}\Free Game Launcher"; Filename: "{app}\FreeGameLauncher.exe"
Name: "{autodesktop}\Free Game Launcher"; Filename: "{app}\FreeGameLauncher.exe"; Tasks: desktopicon

[Run]
Filename: "{app}\FreeGameLauncher.exe"; Description: "{cm:LaunchProgram,Free Game Launcher}"; Flags: nowait postinstall skipifsilent

[Code]
procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
var
  Data: String;
begin
  // "Start with Windows" adds this value; it must not outlive the app.
  if CurUninstallStep = usUninstall then
    RegDeleteValue(HKCU, 'Software\Microsoft\Windows\CurrentVersion\Run', 'FreeGameLauncher');
  // The library, playtime and settings stay unless the user asks; the default answer keeps them.
  if (CurUninstallStep = usPostUninstall) and not UninstallSilent then
  begin
    Data := ExpandConstant('{localappdata}\FreeGameLauncher');
    if DirExists(Data) and (MsgBox('Also delete your library, playtime and settings?' + #13#10 + Data,
        mbConfirmation, MB_YESNO or MB_DEFBUTTON2) = IDYES) then
      DelTree(Data, True, True, True);
  end;
end;
