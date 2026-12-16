; Build the payload first: powershell -File ..\tools\Publish.ps1
; Inno Setup 6.3 or later. All source paths are relative to this script.
#define ApplicationName "AudioSwitch"
#define PublishDirectory AddBackslash(SourcePath) + "..\artifacts\publish\win-x64"
#if !FileExists(PublishDirectory + "\AudioSwitch.exe")
  #error Run tools\Publish.ps1 before compiling the installer.
#endif
#define ApplicationVersion GetStringFileInfo(PublishDirectory + "\AudioSwitch.exe", "ProductVersion")
#define ApplicationFileVersion GetVersionNumbersString(PublishDirectory + "\AudioSwitch.exe")

[Setup]
AppId={#ApplicationName}
AppName={#ApplicationName}
AppVerName={#ApplicationName} {#ApplicationVersion}
AppVersion={#ApplicationVersion}
VersionInfoVersion={#ApplicationFileVersion}
AppPublisher=Tanel Teede
AppMutex=Local\AudioSwitch.Tray
DefaultDirName={localappdata}\{#ApplicationName}
DefaultGroupName={#ApplicationName}
UninstallDisplayIcon={app}\AudioSwitch.exe
OutputDir=..\artifacts\installer
OutputBaseFilename=AudioSwitchSetup-{#ApplicationVersion}-win-x64
SetupIconFile=AudioSwitchIcon.ico
WizardImageFile=SideImage.bmp
WizardSmallImageFile=SmallImage.bmp
WizardStyle=modern
DisableWelcomePage=no
DisableReadyPage=yes
PrivilegesRequired=lowest
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0.14393
SolidCompression=yes
Compression=lzma2/ultra64
CloseApplications=yes
CloseApplicationsFilter=AudioSwitch.exe,audioswitch-cli.exe
RestartApplications=no

[Files]
Source: "{#PublishDirectory}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Tasks]
Name: "startupicon"; Description: "Start AudioSwitch when I log in to Windows"; GroupDescription: "Additional options:"
Name: "showtrayicon"; Description: "Show the AudioSwitch icon in the Windows system tray"; GroupDescription: "Additional options:"; MinVersion: 10.0.22621

[Icons]
Name: "{group}\AudioSwitch"; Filename: "{app}\AudioSwitch.exe"
Name: "{group}\Uninstall"; Filename: "{uninstallexe}"

[Registry]
; Match the application's General settings instead of creating a second startup mechanism.
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Run"; ValueType: string; ValueName: "AudioSwitch"; ValueData: """{app}\AudioSwitch.exe"" --startup"; Flags: uninsdeletevalue; Tasks: startupicon; Check: not IsAutomatic
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Run"; ValueName: "AudioSwitch"; Flags: deletevalue; Tasks: not startupicon; Check: not IsAutomatic

[InstallDelete]
; Replace the legacy startup shortcut with the shared Run entry.
Type: files; Name: "{userstartup}\AudioSwitch.lnk"; Check: not IsAutomatic

[Run]
Filename: "{app}\AudioSwitch.exe"; Parameters: "{code:AudioSwitchParameters}"; Description: "Run AudioSwitch"; Flags: runasoriginaluser postinstall nowait skipifsilent; AfterInstall: MarkAudioSwitchLaunched
Filename: "https://www.paypal.com/donate/?hosted_button_id=2KV5RQBSB8Z9A"; Description: "Go and donate a small amount :)"; Flags: shellexec runasoriginaluser postinstall skipifsilent

[Code]
var
  AudioSwitchLaunched, RestartPending: Boolean;

function IsAutomatic: Boolean;
begin
  Result := WizardSilent and (ExpandConstant('{param:AUTOUPDATE|}') <> '');
end;

function OpenEvent(Access: Cardinal; Inherit: Boolean; Name: String): THandle;
  external 'OpenEventW@kernel32.dll stdcall';
function SetEvent(Event: THandle): Boolean;
  external 'SetEvent@kernel32.dll stdcall';
function ResetEvent(Event: THandle): Boolean;
  external 'ResetEvent@kernel32.dll stdcall';
function CloseHandle(Handle: THandle): Boolean;
  external 'CloseHandle@kernel32.dll stdcall';

function StopInstalledProfiles: Boolean;
var
  Signal: THandle;
  I: Integer;
begin
  Result := False;
  CreateMutex('Local\AudioSwitch.Updating');
  if CheckForMutexes('Local\AudioSwitch.Editing') then Exit;
  Signal := OpenEvent(2, False, 'Local\AudioSwitch.StopForUpdate');
  if Signal = 0 then Exit;
  try
    if not SetEvent(Signal) then Exit;
    RestartPending := True;
    for I := 1 to 150 do
    begin
      if not CheckForMutexes('Local\AudioSwitch.Installed') then
      begin
        Result := True;
        Exit;
      end;
      Sleep(100);
    end;
  finally
    ResetEvent(Signal);
    CloseHandle(Signal);
  end;
end;

procedure RestartAudioSwitch(Status: String);
var
  ResultCode: Integer;
  Dir: String;
begin
  Dir := ExpandConstant('{param:DIR|}');
  RestartPending := False;
  if not Exec(AddBackslash(Dir) + 'AudioSwitch.exe',
    Status + ' {#ApplicationFileVersion} ' + ExpandConstant('{param:AUTOUPDATE|}'),
    Dir, SW_SHOWNORMAL, ewNoWait, ResultCode) then
    Log('Could not restart AudioSwitch.');
end;

procedure DeinitializeSetup();
begin
  if RestartPending then RestartAudioSwitch('--update-failed');
end;

function AudioSwitchParameters(Param: String): String;
begin
  Result := '';
  if WizardIsTaskSelected('showtrayicon') then
    Result := '--show-tray-icon';
end;

procedure MarkAudioSwitchLaunched;
begin
  AudioSwitchLaunched := True;
end;

procedure CurStepChanged(CurStep: TSetupStep);
var
  ResultCode: Integer;
begin
  if IsAutomatic then
  begin
    if CurStep = ssDone then RestartAudioSwitch('--updated');
    Exit;
  end;
  { Run after the optional launch entries, including during silent setup. }
  if (CurStep = ssDone) and not AudioSwitchLaunched and
    WizardIsTaskSelected('showtrayicon') then
  begin
    if not ExecAsOriginalUser(ExpandConstant('{app}\AudioSwitch.exe'),
      '--show-tray-icon --exit', ExpandConstant('{app}'), SW_HIDE,
      ewWaitUntilTerminated, ResultCode) then
      Log('Could not start AudioSwitch to configure tray visibility.')
    else if ResultCode <> 0 then
      Log(Format('AudioSwitch tray configuration failed (exit code %d).', [ResultCode]));
  end;
end;

function HasDesktopRuntimeInRegistry(RootKey: Integer): Boolean;
var
  Versions: TArrayOfString;
  I: Integer;
  Installed: Cardinal;
  Key: String;
begin
  Result := False;
  Key := 'SOFTWARE\dotnet\Setup\InstalledVersions\x64\sharedfx\Microsoft.WindowsDesktop.App';
  if RegGetValueNames(RootKey, Key, Versions) then
    for I := 0 to GetArrayLength(Versions) - 1 do
      if (Copy(Versions[I], 1, 5) = '11.0.') and (Pos('-', Versions[I]) = 0) then
        if RegQueryDWordValue(RootKey, Key, Versions[I], Installed) and (Installed = 1) then
        begin
          Result := True;
          Exit;
        end;
end;

function InitializeSetup(): Boolean;
var
  ErrorCode: Integer;
begin
  { Modern .NET is registered in the 32-bit view, even for the x64 runtime.
    Check both views; .NET Framework, ASP.NET-only and x86 installs do not qualify. }
  Result := HasDesktopRuntimeInRegistry(HKLM32) or HasDesktopRuntimeInRegistry(HKLM64);
  if Result and IsAutomatic then
  begin
    Result := StopInstalledProfiles;
    Exit;
  end;
  if not Result then
  begin
    if WizardSilent then
      Log('AudioSwitch requires Microsoft .NET 11 Desktop Runtime (x64).')
    else if MsgBox('AudioSwitch requires Microsoft .NET 11 Desktop Runtime (x64).'#13#10#13#10 +
      'Install the Desktop Runtime, then run setup again. Open the download page now?',
      mbConfirmation, MB_YESNO) = IDYES then
      ShellExec('open', 'https://dotnet.microsoft.com/download/dotnet/11.0',
        '', '', SW_SHOWNORMAL, ewNoWait, ErrorCode);
  end;
end;
