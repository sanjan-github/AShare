; AShare v1.0 Windows Installer (Inno Setup 6)
; Installs AShare desktop app, background service, and ADB platform-tools.

#define MyAppName "AShare"
#define MyAppVersion "1.0.0"
#define MyAppPublisher "AShare Contributors"
#define MyAppExeName "AShare.Windows.exe"
#define PublishDir "..\..\dist\publish"

[Setup]
AppId={{8F6C2B74-4E53-4E91-9A2D-1E7C3F6B9012}
AppName={#MyAppName}
AppVersion={#MyAppVersion}
AppPublisher={#MyAppPublisher}
DefaultDirName={autopf}\{#MyAppName}
DefaultGroupName={#MyAppName}
PrivilegesRequired=admin
OutputDir=..\..\dist
OutputBaseFilename=AShare-Setup-{#MyAppVersion}
Compression=lzma2
SolidCompression=yes
WizardStyle=modern
UninstallDisplayIcon={app}\{#MyAppExeName}
LicenseFile=..\..\LICENSE

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"

[Files]
Source: "{#PublishDir}\*"; DestDir: "{app}"; Excludes: "service\*"; Flags: ignoreversion recursesubdirs createallsubdirs
Source: "{#PublishDir}\service\*"; DestDir: "{commonappdata}\AShare\Service"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{group}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"
Name: "{group}\{cm:UninstallProgram,{#MyAppName}}"; Filename: "{uninstallexe}"
Name: "{autodesktop}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"; Tasks: desktopicon

[Run]
; Stop existing service before re-registering and starting
Filename: "sc.exe"; Parameters: "stop AShareService"; Flags: runhidden waituntilterminated; StatusMsg: "Preparing AShare background service..."
Filename: "sc.exe"; Parameters: "delete AShareService"; Flags: runhidden waituntilterminated
Filename: "sc.exe"; Parameters: "create AShareService binPath= ""{commonappdata}\AShare\Service\AShare.Service.exe"" start= auto DisplayName= ""AShare Display Service"""; Flags: runhidden waituntilterminated; StatusMsg: "Registering AShare background service..."
Filename: "sc.exe"; Parameters: "start AShareService"; Flags: runhidden waituntilterminated; StatusMsg: "Starting AShare background service..."
Filename: "{app}\{#MyAppExeName}"; Description: "{cm:LaunchProgram,{#StringChange(MyAppName, '&', '&&')}}"; Flags: nowait postinstall skipifsilent runasoriginaluser

[UninstallRun]
Filename: "sc.exe"; Parameters: "stop AShareService"; Flags: runhidden waituntilterminated; RunOnceId: "StopAShareService"
Filename: "sc.exe"; Parameters: "delete AShareService"; Flags: runhidden waituntilterminated; RunOnceId: "DeleteAShareService"
