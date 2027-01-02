; Inno Setup Script for Shuzuko Control Installer (ShuzukoControl-Setup.exe)
; Self-contained Windows x64 installer with bundled PawnIO driver & Colorful GPU LED libraries.

#define MyAppName "Shuzuko Control"
#define MyAppVersion "1.5.6"
#define MyAppPublisher "Shuzuko"
#define MyAppExeName "ShuzukoControl.exe"

[Setup]
AppId={{8E94A2F7-4B31-4E5D-9C12-7F6A3B90D215}
AppName={#MyAppName}
AppVersion={#MyAppVersion}
AppPublisher={#MyAppPublisher}
DefaultDirName={autopf}\Shuzuko Control
DefaultGroupName={#MyAppName}
SetupIconFile=..\ShuzukoControl.App\Assets\shuzuko.ico
UninstallDisplayIcon={app}\{#MyAppExeName}
OutputDir=..\dist
OutputBaseFilename=ShuzukoControl-Setup
Compression=lzma2/ultra64
SolidCompression=yes
ArchitecturesInstallIn64BitMode=x64compatible
PrivilegesRequired=admin
CloseApplications=yes
WizardStyle=modern

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"
Name: "autostart"; Description: "Start Shuzuko Control automatically with Windows"; GroupDescription: "System Integration:"

[Files]
Source: "..\ShuzukoControl.App\bin\Publish\win-x64\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{group}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"; IconFilename: "{app}\Assets\shuzuko.ico"
Name: "{group}\Uninstall {#MyAppName}"; Filename: "{uninstallexe}"
Name: "{autodesktop}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"; IconFilename: "{app}\Assets\shuzuko.ico"; Tasks: desktopicon

[Run]
Filename: "{app}\Drivers\PawnIO_setup.exe"; Parameters: "-install -silent"; StatusMsg: "Installing Microsoft-signed PawnIO hardware driver..."; Flags: runhidden waituntilterminated
Filename: "schtasks.exe"; Parameters: "/Create /TN ""ShuzukoControlAutostart"" /TR ""\""{app}\{#MyAppExeName}\"""" /SC ONLOGON /RL HIGHEST /F"; StatusMsg: "Registering Windows startup task..."; Flags: runhidden waituntilterminated; Tasks: autostart
Filename: "{app}\{#MyAppExeName}"; Description: "{cm:LaunchProgram,{#StringChange(MyAppName, '&', '&&')}}"; Flags: nowait postinstall skipifsilent runascurrentuser

[UninstallRun]
Filename: "schtasks.exe"; Parameters: "/Delete /TN ""ShuzukoControlAutostart"" /F"; RunOnceId: "RemoveAutostartTask"; Flags: runhidden waituntilterminated
