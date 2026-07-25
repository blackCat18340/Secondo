#ifndef MyAppVersion
  #define MyAppVersion "0.1.0"
#endif

#ifndef PayloadDir
  #define PayloadDir "..\artifacts\ScreenBridge-installer-payload"
#endif

#ifndef InstallerOutputDir
  #define InstallerOutputDir "..\artifacts\installer"
#endif

#define MyAppName "ScreenBridge"
#define MyAppExeName "ScreenBridge.App.exe"
#define ProjectRoot SourcePath + "\.."

[Setup]
AppId={{23860C53-12BE-417A-988D-A2C2FD9D7C35}
AppName={#MyAppName}
AppVersion={#MyAppVersion}
AppVerName={#MyAppName} {#MyAppVersion}
AppPublisher=ScreenBridge
AppReadmeFile={app}\QUICKSTART.txt
DefaultDirName={autopf}\ScreenBridge
DefaultGroupName=ScreenBridge
DisableProgramGroupPage=yes
PrivilegesRequired=admin
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0.22000
OutputDir={#InstallerOutputDir}
OutputBaseFilename=ScreenBridge-{#MyAppVersion}-win-x64-setup
SetupIconFile={#ProjectRoot}\windows\src\ScreenBridge.App\Assets\ScreenBridge-Windows.ico
UninstallDisplayIcon={app}\app\{#MyAppExeName}
Compression=lzma2/ultra64
SolidCompression=yes
LZMAUseSeparateProcess=yes
WizardStyle=modern
CloseApplications=force
RestartApplications=no
SetupLogging=yes
InfoBeforeFile={#ProjectRoot}\installer\ALPHA-NOTICE.txt
VersionInfoVersion={#MyAppVersion}
VersionInfoDescription=ScreenBridge Setup
VersionInfoProductName=ScreenBridge
VersionInfoProductVersion={#MyAppVersion}

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"

[CustomMessages]
DesktopIcon=Create a &desktop shortcut
StartWithWindows=Start ScreenBridge automatically with &Windows
InstallingDriver=Installing the ScreenBridge display driver...
DriverInstallFailed=The ScreenBridge display driver could not be installed. Setup cannot continue.
StoppingApplications=Stopping running ScreenBridge components...

[Tasks]
Name: "desktopicon"; Description: "{cm:DesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"
Name: "startup"; Description: "{cm:StartWithWindows}"; GroupDescription: "{cm:AdditionalIcons}"; Flags: unchecked

[Files]
Source: "{#PayloadDir}\app\*"; DestDir: "{app}\app"; Flags: ignoreversion recursesubdirs createallsubdirs
Source: "{#PayloadDir}\android\*"; DestDir: "{app}\android"; Flags: ignoreversion recursesubdirs createallsubdirs
Source: "{#PayloadDir}\driver\*"; DestDir: "{app}\driver"; Flags: ignoreversion recursesubdirs createallsubdirs
Source: "{#PayloadDir}\licenses\*"; DestDir: "{app}\licenses"; Flags: ignoreversion recursesubdirs createallsubdirs
Source: "{#PayloadDir}\QUICKSTART.txt"; DestDir: "{app}"; Flags: ignoreversion
Source: "{#PayloadDir}\THIRD_PARTY_NOTICES.md"; DestDir: "{app}"; Flags: ignoreversion
Source: "{#PayloadDir}\scripts\uninstall-driver.ps1"; DestDir: "{app}\scripts"; Flags: ignoreversion
Source: "{#PayloadDir}\scripts\install-driver.ps1"; DestDir: "{app}\scripts"; Flags: ignoreversion; AfterInstall: InstallDisplayDriver

[Icons]
Name: "{autoprograms}\ScreenBridge"; Filename: "{app}\app\{#MyAppExeName}"; WorkingDir: "{app}\app"
Name: "{autodesktop}\ScreenBridge"; Filename: "{app}\app\{#MyAppExeName}"; WorkingDir: "{app}\app"; Tasks: desktopicon
Name: "{commonstartup}\ScreenBridge"; Filename: "{app}\app\{#MyAppExeName}"; WorkingDir: "{app}\app"; Tasks: startup

[Run]
Filename: "{app}\app\{#MyAppExeName}"; Description: "{cm:LaunchProgram,ScreenBridge}"; WorkingDir: "{app}\app"; Flags: nowait postinstall skipifsilent

[UninstallRun]
Filename: "{sys}\WindowsPowerShell\v1.0\powershell.exe"; Parameters: "-NoLogo -NoProfile -NonInteractive -ExecutionPolicy Bypass -File ""{app}\scripts\uninstall-driver.ps1"""; Flags: runhidden waituntilterminated skipifdoesntexist; RunOnceId: "RemoveScreenBridgeDriver"

[Code]
procedure StopScreenBridgeProcess(const ImageName: String);
var
  ResultCode: Integer;
begin
  Exec(
    ExpandConstant('{sys}\taskkill.exe'),
    '/F /T /IM "' + ImageName + '"',
    '',
    SW_HIDE,
    ewWaitUntilTerminated,
    ResultCode);
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
var
  ResultCode: Integer;
  AdbPath: String;
begin
  WizardForm.StatusLabel.Caption := CustomMessage('StoppingApplications');

  StopScreenBridgeProcess('ScreenBridge.App.exe');
  StopScreenBridgeProcess('ScreenBridge.Host.exe');
  StopScreenBridgeProcess('ScreenBridge.Capture.exe');
  StopScreenBridgeProcess('ScreenBridge.DisplayAgent.exe');

  AdbPath := ExpandConstant('{app}\app\tools\adb\adb.exe');
  if FileExists(AdbPath) then
  begin
    Exec(
      AdbPath,
      'kill-server',
      ExtractFileDir(AdbPath),
      SW_HIDE,
      ewWaitUntilTerminated,
      ResultCode);
  end;

  Result := '';
end;

procedure InstallDisplayDriver;
var
  ResultCode: Integer;
  PowerShellPath: String;
  ScriptPath: String;
  Parameters: String;
begin
  WizardForm.StatusLabel.Caption := CustomMessage('InstallingDriver');
  PowerShellPath :=
    ExpandConstant('{sys}\WindowsPowerShell\v1.0\powershell.exe');
  ScriptPath :=
    ExpandConstant('{app}\scripts\install-driver.ps1');
  Parameters :=
    '-NoLogo -NoProfile -NonInteractive -ExecutionPolicy Bypass -File "' +
    ScriptPath + '"';

  if (not Exec(
      PowerShellPath,
      Parameters,
      ExpandConstant('{app}'),
      SW_HIDE,
      ewWaitUntilTerminated,
      ResultCode)) or (ResultCode <> 0) then
  begin
    RaiseException(CustomMessage('DriverInstallFailed'));
  end;
end;
