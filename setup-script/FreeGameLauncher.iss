; Inno Setup script for Free Game Launcher. Built by publish.ps1, which passes the version and paths:
;   ISCC /DAppVersion=1.0.0 /DAppDir=<folder build> /DLicense=<OFL.txt> setup-script\FreeGameLauncher.iss
; It installs the normal folder build, not the single-file exe: the single file unpacks its SQLite library into a
; temp folder at every start, which Smart App Control blocks and antivirus heuristics distrust. With a certificate,
; publish.ps1 signs every file first and passes /DSign plus /Sfgl=..., which signs this setup and its uninstaller.
#ifndef AppVersion
  #define AppVersion "0.0.0"
#endif
#ifndef AppDir
  #define AppDir "..\src\FreeGameLauncher.App\bin\Release\net10.0-windows\win-x64\setup-build"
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
AppPublisher=Ashak Zahin Hasan
AppCopyright=Copyright (c) 2026 Ashak Zahin Hasan
VersionInfoVersion={#AppVersion}
VersionInfoProductName=Free Game Launcher
VersionInfoDescription=Free Game Launcher Setup
VersionInfoCompany=Ashak Zahin Hasan
#ifdef Sign
SignTool=fgl
SignedUninstaller=yes
#endif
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
Source: "{#AppDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs
Source: "{#License}"; DestDir: "{app}"; DestName: "OFL.txt"; Flags: ignoreversion

[Icons]
Name: "{autoprograms}\Free Game Launcher"; Filename: "{app}\FreeGameLauncher.exe"
Name: "{autodesktop}\Free Game Launcher"; Filename: "{app}\FreeGameLauncher.exe"; Tasks: desktopicon

[Run]
Filename: "{app}\FreeGameLauncher.exe"; Description: "{cm:LaunchProgram,Free Game Launcher}"; Flags: nowait postinstall skipifsilent
; An update from inside the app runs setup quietly: open the app again when it is done.
Filename: "{app}\FreeGameLauncher.exe"; Flags: nowait runasoriginaluser; Check: WizardSilent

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
