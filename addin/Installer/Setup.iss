[Setup]
AppId=FRC6147.PDM
AppName=6147 PDM
AppVersion={#Version}
AppPublisher=FRC Team 6147
DefaultDirName={localappdata}\{#InstallName}
DisableDirPage=yes
DisableProgramGroupPage=yes
DisableReadyPage=yes
DisableWelcomePage=yes
DisableFinishedPage=yes
SetupArchitecture=x64
ArchitecturesAllowed=x64os
PrivilegesRequired=lowest
CloseApplications=no
RestartApplications=no
Compression=lzma2
SolidCompression=yes
OutputBaseFilename=6147-PDM-{#Version}-Setup
OutputDir={#PackageDir}
UninstallDisplayIcon={app}\app\pdm.exe
SetupMutex=Local\Frc6147PdmSetup

[Files]
Source: "{#StageDir}\*"; DestDir: "{app}\app"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{userprograms}\6147 PDM Tools"; Filename: "{app}\app\pdm.exe"; Parameters: "tools"

[Registry]
Root: HKCU; Subkey: "Software\Classes\CLSID\{{{#ComId}}"; ValueType: string; ValueName: ""; ValueData: "{#ClassName}"; Flags: uninsdeletekey
Root: HKCU; Subkey: "Software\Classes\CLSID\{{{#ComId}}\ProgId"; ValueType: string; ValueName: ""; ValueData: "{#ProgId}"
Root: HKCU; Subkey: "Software\Classes\CLSID\{{{#ComId}}\Implemented Categories\{{62C8FE65-4EBB-45E7-B440-6E39B2CDBF29}"; ValueType: string; ValueName: ""; ValueData: ""
Root: HKCU; Subkey: "Software\Classes\CLSID\{{{#ComId}}\InprocServer32"; ValueType: string; ValueName: ""; ValueData: "mscoree.dll"
Root: HKCU; Subkey: "Software\Classes\CLSID\{{{#ComId}}\InprocServer32"; ValueType: string; ValueName: "ThreadingModel"; ValueData: "Both"
Root: HKCU; Subkey: "Software\Classes\CLSID\{{{#ComId}}\InprocServer32"; ValueType: string; ValueName: "Class"; ValueData: "{#ClassName}"
Root: HKCU; Subkey: "Software\Classes\CLSID\{{{#ComId}}\InprocServer32"; ValueType: string; ValueName: "Assembly"; ValueData: "{#AssemblyName}"
Root: HKCU; Subkey: "Software\Classes\CLSID\{{{#ComId}}\InprocServer32"; ValueType: string; ValueName: "RuntimeVersion"; ValueData: "v4.0.30319"
Root: HKCU; Subkey: "Software\Classes\CLSID\{{{#ComId}}\InprocServer32"; ValueType: string; ValueName: "CodeBase"; ValueData: "{code:CodeBase}"
Root: HKCU; Subkey: "Software\Classes\CLSID\{{{#ComId}}\InprocServer32\{#AssemblyVersion}"; ValueType: string; ValueName: "Class"; ValueData: "{#ClassName}"
Root: HKCU; Subkey: "Software\Classes\CLSID\{{{#ComId}}\InprocServer32\{#AssemblyVersion}"; ValueType: string; ValueName: "Assembly"; ValueData: "{#AssemblyName}"
Root: HKCU; Subkey: "Software\Classes\CLSID\{{{#ComId}}\InprocServer32\{#AssemblyVersion}"; ValueType: string; ValueName: "RuntimeVersion"; ValueData: "v4.0.30319"
Root: HKCU; Subkey: "Software\Classes\CLSID\{{{#ComId}}\InprocServer32\{#AssemblyVersion}"; ValueType: string; ValueName: "CodeBase"; ValueData: "{code:CodeBase}"
Root: HKCU; Subkey: "Software\Classes\{#ProgId}"; ValueType: string; ValueName: ""; ValueData: "{#ClassName}"; Flags: uninsdeletekey
Root: HKCU; Subkey: "Software\Classes\{#ProgId}\CLSID"; ValueType: string; ValueName: ""; ValueData: "{{{#ComId}}"

[InstallDelete]
Type: filesandordirs; Name: "{app}\icons"

[UninstallDelete]
Type: filesandordirs; Name: "{app}\data"
Type: filesandordirs; Name: "{app}\logs"
Type: filesandordirs; Name: "{app}\icons"
Type: filesandordirs; Name: "{app}\updates"
Type: files; Name: "{app}\solidworks-settings.json"
Type: files; Name: "{app}\solidworks-settings.json.tmp"
Type: dirifempty; Name: "{app}\app"
Type: dirifempty; Name: "{app}"

[Code]
const
  MachineKey = 'SOFTWARE\SolidWorks\Addins\{{#ComId}}';
  StartupKey = 'Software\SolidWorks\AddInsStartup\{{#ComId}}';
  StateKey = 'Software\FRC 6147\PDM\Installer';

function OpenProcess(Access: Cardinal; InheritHandle: Boolean; ProcessId: Cardinal): THandle;
  external 'OpenProcess@kernel32.dll stdcall';
function WaitForSingleObject(Handle: THandle; Milliseconds: Cardinal): Cardinal;
  external 'WaitForSingleObject@kernel32.dll stdcall';
function CloseHandle(Handle: THandle): Boolean;
  external 'CloseHandle@kernel32.dll stdcall';

function SolidWorksOpen(): Boolean;
var
  Locator, Services, Processes: Variant;
begin
  Result := True;
  try
    Locator := CreateOleObject('WbemScripting.SWbemLocator');
    Services := Locator.ConnectServer('.', 'root\CIMV2');
    Processes := Services.ExecQuery('SELECT ProcessId FROM Win32_Process WHERE Name = ''SLDWORKS.exe''');
    Result := Processes.Count > 0;
  except
    Log('Could not check whether SOLIDWORKS is open.');
  end;
end;

function InstalledVersionPath(): String;
begin
  Result := ExpandConstant('{localappdata}\{#InstallName}\app\Frc6147.Pdm.AddIn.dll');
end;

function CodeBase(Param: String): String;
begin
  Result := ExpandConstant('{app}\app\Frc6147.Pdm.AddIn.dll');
  StringChangeEx(Result, '\', '/', True);
  Result := 'file:///' + Result;
end;

function InitializeSetup(): Boolean;
var
  Folder: String;
  Major, Minor, Revision, Build: Word;
  Framework: Cardinal;
  WorkerId: Integer;
  Worker: THandle;
  WaitResult: Cardinal;
begin
  Result := False;
  if IsAdmin then
  begin
    SuppressibleMsgBox('Open this setup with your usual Windows account.', mbError, MB_OK, IDOK);
    exit;
  end;

  WorkerId := StrToIntDef(ExpandConstant('{param:PDMWORKER|0}'), 0);
  if WorkerId > 0 then
  begin
    Worker := OpenProcess($00100000, False, WorkerId);
    if Worker <> 0 then
    begin
      WaitResult := WaitForSingleObject(Worker, 15000);
      CloseHandle(Worker);
      if WaitResult <> 0 then exit;
    end;
  end;

  if not RegQueryStringValue(HKLM64, 'SOFTWARE\SolidWorks\SOLIDWORKS {#SwYear}\Setup', 'SolidWorks Folder', Folder) or
     not GetVersionComponents(AddBackslash(Folder) + 'SLDWORKS.exe', Major, Minor, Revision, Build) or
     (Major <> {#SwMajor}) then
  begin
    SuppressibleMsgBox('This add-in needs SOLIDWORKS {#SwYear}. Ask an admin if you need help.', mbError, MB_OK, IDOK);
    exit;
  end;

  if not RegQueryDWordValue(HKLM32, 'SOFTWARE\Microsoft\NET Framework Setup\NDP\v4\Full', 'Release', Framework) or
     (Framework < 528040) then
  begin
    SuppressibleMsgBox('This add-in needs .NET Framework 4.8. Ask an admin for help.', mbError, MB_OK, IDOK);
    exit;
  end;
  Result := True;
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
var
  Installed: Int64;
begin
  Result := '';
  if CompareText(WizardDirValue(), ExpandConstant('{localappdata}\{#InstallName}')) <> 0 then
    Result := '6147 PDM must be installed in your Windows account.'
  else if SolidWorksOpen() then
    Result := 'Save your work and close SOLIDWORKS, then try again.'
  else if GetPackedVersion(InstalledVersionPath(), Installed) and
    (ComparePackedVersion(Installed, PackVersionComponents({#VersionMajor}, {#VersionMinor}, {#VersionPatch}, 0)) > 0) then
    Result := 'A newer version of 6147 PDM is already installed.';
end;

procedure CurStepChanged(Step: TSetupStep);
var
  OldStartup: Cardinal;
begin
  if Step <> ssPostInstall then exit;
  if not RegValueExists(HKCU, StateKey, 'StartupKey') then
  begin
    if RegQueryDWordValue(HKCU, StartupKey, '', OldStartup) then
      RegWriteDWordValue(HKCU, StateKey, 'StartupBefore', OldStartup);
    RegWriteStringValue(HKCU, StateKey, 'StartupKey', StartupKey);
    RegWriteDWordValue(HKCU, StartupKey, '', 1);
  end;
  if not RegKeyExists(HKLM64, MachineKey) then
    SuppressibleMsgBox('6147 PDM is installed. Ask an admin to run the 6147 PDM machine setup from the portal once on this PC.',
      mbInformation, MB_OK, IDOK);
end;

function InitializeUninstall(): Boolean;
var
  ExitCode: Integer;
  Parameters: String;
begin
  Result := False;
  if SolidWorksOpen() then
  begin
    SuppressibleMsgBox('Save your work and close SOLIDWORKS, then try again.', mbError, MB_OK, IDOK);
    exit;
  end;

  Parameters := 'check-uninstall';
  if UninstallSilent then Parameters := Parameters + ' --silent';
  if not Exec(ExpandConstant('{app}\app\pdm.exe'), Parameters, '', SW_HIDE, ewWaitUntilTerminated, ExitCode) then
  begin
    SuppressibleMsgBox('Could not check your vault. Ask an admin for help.', mbError, MB_OK, IDOK);
    exit;
  end;
  if ExitCode <> 0 then
  begin
    if ExitCode <> 2 then
      SuppressibleMsgBox('Could not finish preparing removal. Ask an admin for help.', mbError, MB_OK, IDOK);
    exit;
  end;

  Result := True;
end;

procedure CurUninstallStepChanged(Step: TUninstallStep);
var
  ExitCode: Integer;
  OldStartup: Cardinal;
begin
  if Step <> usUninstall then exit;
  if not Exec(ExpandConstant('{app}\app\pdm.exe'), 'cleanup-uninstall', '', SW_HIDE, ewWaitUntilTerminated, ExitCode) or
     (ExitCode <> 0) then
    RaiseException('Could not restore your settings. Close SOLIDWORKS and try again.');

  if RegQueryDWordValue(HKCU, StateKey, 'StartupBefore', OldStartup) then
    RegWriteDWordValue(HKCU, StartupKey, '', OldStartup)
  else
    RegDeleteKeyIncludingSubkeys(HKCU, StartupKey);
  RegDeleteKeyIncludingSubkeys(HKCU, StateKey);
end;
