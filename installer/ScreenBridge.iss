#ifndef MyAppVersion
  #define MyAppVersion "0.9.0"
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
DefaultDirName={autopf}\ScreenBridge
DefaultGroupName=ScreenBridge
DisableProgramGroupPage=yes
PrivilegesRequired=admin
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0.22000
OutputDir={#InstallerOutputDir}
OutputBaseFilename=ScreenBridge-{#MyAppVersion}-win-x64-setup
SetupIconFile={#ProjectRoot}\windows\src\ScreenBridge.App\Assets\ScreenBridge.ico
UninstallDisplayIcon={app}\app\{#MyAppExeName}
Compression=lzma2/ultra64
SolidCompression=yes
LZMAUseSeparateProcess=yes
WizardStyle=modern
SetupMutex=ScreenBridge.Setup.23860C53-12BE-417A-988D-A2C2FD9D7C35
CloseApplications=force
RestartApplications=no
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
InstallingDriver=Installing the ScreenBridge display and input drivers...
DriverInstallFailed=A ScreenBridge driver could not be installed or started. Setup cannot continue.

[Tasks]
Name: "desktopicon"; Description: "{cm:DesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"
Name: "startup"; Description: "{cm:StartWithWindows}"; GroupDescription: "{cm:AdditionalIcons}"; Flags: unchecked

[InstallDelete]
Type: filesandordirs; Name: "{app}\vb-cable"
; Every program used to carry its own .NET; they now share app\dotnet. A
; launcher that still finds an old hostfxr.dll beside it would run that
; instead, so the old folder goes before the new one is written. Everything
; that runs from it was stopped in PrepareToInstall.
Type: filesandordirs; Name: "{app}\app"

[Files]
Source: "{#PayloadDir}\package-manifest.json"; DestDir: "{app}"; Flags: ignoreversion
Source: "{#PayloadDir}\app\*"; DestDir: "{app}\app"; Flags: ignoreversion recursesubdirs createallsubdirs
Source: "{#PayloadDir}\android\*"; DestDir: "{app}\android"; Flags: ignoreversion recursesubdirs createallsubdirs
Source: "{#PayloadDir}\driver\*"; DestDir: "{app}\driver"; Flags: ignoreversion recursesubdirs createallsubdirs
Source: "{#PayloadDir}\licenses\*"; DestDir: "{app}\licenses"; Flags: ignoreversion recursesubdirs createallsubdirs
Source: "{#PayloadDir}\THIRD_PARTY_NOTICES.md"; DestDir: "{app}"; Flags: ignoreversion
Source: "{#PayloadDir}\scripts\uninstall-driver.ps1"; DestDir: "{app}\scripts"; Flags: ignoreversion
Source: "{#PayloadDir}\scripts\install-driver.ps1"; DestDir: "{app}\scripts"; Flags: ignoreversion
Source: "{#PayloadDir}\scripts\install-mic-apo.ps1"; DestDir: "{app}\scripts"; Flags: ignoreversion

[Registry]
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Run"; ValueType: string; ValueName: "ScreenBridge"; ValueData: """{app}\app\{#MyAppExeName}"""; Flags: uninsdeletevalue; Tasks: startup
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Run"; ValueType: string; ValueName: "ScreenBridge"; Flags: deletevalue uninsdeletevalue; Check: not WantsStartup

[Icons]
Name: "{autoprograms}\ScreenBridge"; Filename: "{app}\app\{#MyAppExeName}"; WorkingDir: "{app}\app"
Name: "{autodesktop}\ScreenBridge"; Filename: "{app}\app\{#MyAppExeName}"; WorkingDir: "{app}\app"; Tasks: desktopicon

[Run]
Filename: "{sys}\netsh.exe"; Parameters: "advfirewall firewall delete rule name=""ScreenBridge APK Transfer"""; Flags: runhidden waituntilterminated
Filename: "{sys}\netsh.exe"; Parameters: "advfirewall firewall add rule name=""ScreenBridge APK Transfer"" dir=in action=allow protocol=TCP localport=28185 program=""{app}\app\{#MyAppExeName}"" profile=any remoteip=localsubnet enable=yes"; Flags: runhidden waituntilterminated
Filename: "{sys}\schtasks.exe"; Parameters: "/delete /f /tn ""ScreenBridge Autostart"""; Flags: runhidden waituntilterminated skipifdoesntexist
Filename: "{app}\app\{#MyAppExeName}"; Description: "{cm:LaunchProgram,ScreenBridge}"; WorkingDir: "{app}\app"; Flags: nowait postinstall skipifsilent

[UninstallRun]
Filename: "{sys}\netsh.exe"; Parameters: "advfirewall firewall delete rule name=""ScreenBridge APK Transfer"""; Flags: runhidden waituntilterminated; RunOnceId: "RemoveScreenBridgeApkTransferFirewallRule"
Filename: "{sys}\schtasks.exe"; Parameters: "/delete /f /tn ""ScreenBridge Autostart"""; Flags: runhidden waituntilterminated; RunOnceId: "RemoveScreenBridgeAutostartTask"
Filename: "{sys}\WindowsPowerShell\v1.0\powershell.exe"; Parameters: "-NoLogo -NoProfile -NonInteractive -ExecutionPolicy Bypass -File ""{app}\scripts\uninstall-driver.ps1"""; Flags: runhidden waituntilterminated skipifdoesntexist; RunOnceId: "RemoveScreenBridgeDriver"

[Code]
var
  InstallationVerified: Boolean;

function GetCustomSetupExitCode: Integer;
begin
  if InstallationVerified then
    Result := 0
  else
    Result := 7;
end;

function WantsStartup: Boolean;
begin
  Result := WizardIsTaskSelected('startup');
end;

function RunAudioSetup(const ActionName: String): Boolean;
var
  ScriptPath: String;
  ResultCode: Integer;
begin
  ScriptPath := ExpandConstant('{app}\scripts\install-mic-apo.ps1');
  if not FileExists(ScriptPath) then
  begin
    Result := ActionName = 'PrepareUpgrade';
    exit;
  end;
  Result := Exec(ExpandConstant('{sys}\WindowsPowerShell\v1.0\powershell.exe'),
    '-NoLogo -NoProfile -NonInteractive -ExecutionPolicy Bypass -File "' + ScriptPath + '" -Action ' + ActionName,
    ExpandConstant('{app}'), SW_HIDE, ewWaitUntilTerminated, ResultCode) and (ResultCode = 0);
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
begin
  if CurUninstallStep = usUninstall then
  begin
    if not RunAudioSetup('Remove') then
    begin
      MsgBox('Microphone audio could not be restored. Repair ScreenBridge Setup before uninstalling; the recovery files have been preserved.', mbError, MB_OK);
      Abort;
    end;
  end;
end;

procedure StopScreenBridgeProcess(const ImageName: String);
var
  ResultCode: Integer;
begin
  { First request a normal close so the application can save display state
    and stop its child streams. A GUI process may accept that request while
    remaining alive in the notification area, so always follow it with a
    forced termination before Setup starts replacing the .NET
    runtime files. }
  Exec(
    ExpandConstant('{sys}\taskkill.exe'),
    '/T /IM "' + ImageName + '"',
    '',
    SW_HIDE,
    ewWaitUntilTerminated,
    ResultCode);
  Sleep(500);
  Exec(
    ExpandConstant('{sys}\taskkill.exe'),
    '/F /T /IM "' + ImageName + '"',
    '',
    SW_HIDE,
    ewWaitUntilTerminated,
    ResultCode);
  Sleep(250);
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
var
  AdbPath: String;
  ResultCode: Integer;
begin
  { Let the app close its display-control handle and monitor objects before
    replacing files. Force termination is only the fallback for a process
    that cannot close normally. The driver adapter remains installed and is
    never rebound during a routine application upgrade. }
  StopScreenBridgeProcess('ScreenBridge.App.exe');
  StopScreenBridgeProcess('ScreenBridge.Host.exe');
  StopScreenBridgeProcess('ScreenBridge.Capture.exe');
  StopScreenBridgeProcess('ScreenBridge.DisplayAgent.exe');
  StopScreenBridgeProcess('ScreenBridge.MonitorAgent.exe');
  if not RunAudioSetup('PrepareUpgrade') then
  begin
    Result := 'Could not safely stop microphone audio. The recovery journal has been preserved.';
    exit;
  end;

  { The ADB server forks away from the app and keeps adb.exe mapped after
    its parent exits, so ask it to stop separately. }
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
  StatusPath: String;
  DriverStatusRaw: AnsiString;
  DriverStatus: String;
  Parameters: String;
begin
  WizardForm.StatusLabel.Caption :=
    CustomMessage('InstallingDriver');
  PowerShellPath :=
    ExpandConstant('{sys}\WindowsPowerShell\v1.0\powershell.exe');
  ScriptPath :=
    ExpandConstant('{app}\scripts\install-driver.ps1');
  StatusPath :=
    ExpandConstant('{tmp}\ScreenBridge-driver-install-status.txt');
  DeleteFile(StatusPath);
  Parameters :=
    '-NoLogo -NoProfile -NonInteractive -ExecutionPolicy Bypass -File "' +
    ScriptPath + '" -StatusPath "' + StatusPath + '"';
  if (not Exec(
      PowerShellPath,
      Parameters,
      ExpandConstant('{app}'),
      SW_HIDE,
      ewWaitUntilTerminated,
      ResultCode)) or (ResultCode <> 0) then
  begin
    if LoadStringFromFile(StatusPath, DriverStatusRaw) then
      DriverStatus := Trim(UTF8Decode(DriverStatusRaw))
    else
      DriverStatus := '';
    if DriverStatus <> '' then
      RaiseException(
        CustomMessage('DriverInstallFailed') + #13#10#13#10 +
        DriverStatus)
    else
      RaiseException(
        CustomMessage('DriverInstallFailed') + #13#10#13#10 +
        'PowerShell exit code: ' + IntToStr(ResultCode));
  end;
  DeleteFile(StatusPath);
end;

procedure CurStepChanged(CurStep: TSetupStep);
begin
  { ssPostInstall runs after Inno Setup has finalized the uninstaller data.
    A driver failure is therefore reported without leaving a zero-byte
    unins000.dat, which happened when this check ran from [Files]. }
  if CurStep = ssPostInstall then
  begin
    InstallDisplayDriver();
    if not RunAudioSetup('Install') then
      RaiseException('ScreenBridge microphone audio could not start. Run Setup again to repair it.');
    InstallationVerified := True;
  end;
end;
