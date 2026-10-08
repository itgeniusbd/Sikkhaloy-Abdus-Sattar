; SIKKHALOY Hybrid — installs to Program Files with Start Menu / Desktop shortcuts
; and Add/Remove Programs uninstall. Requires Inno Setup 6.
;
; Background auto-sync: SikkhaloyHybrid.SyncAgent.exe (published into the same folder) starts at Windows logon from
; the per-user Run key (HKCU\...\Run, value SikkhaloyHybridSync). It is added after an interactive install (as the
; logged-in user, not the admin) and by the app on every start; setup stops the agent before replacing files, and
; uninstall stops it and removes the Run value for every loaded user profile. Local data is never touched.
;
; Build:  Hybrid\Installer\Build-Installer.ps1

#define MyAppName "SIKKHALOY Hybrid"
#ifndef MyAppVersion
#define MyAppVersion "1.0.0"
#endif
#define MyAppPublisher "IT Genius"
#define MyAppURL "https://sikkhaloy.com"
#define MyAppExeName "SikkhaloyHybrid.exe"
#define MyAgentExeName "SikkhaloyHybrid.SyncAgent.exe"
#define MySourceDir "..\dist\SikkhaloyHybrid"

[Setup]
AppId={{9C4E2B71-6A18-4D5F-B8E3-2F7A1C0D9E54}
AppName={#MyAppName}
AppVersion={#MyAppVersion}
AppVerName={#MyAppName} {#MyAppVersion}
AppPublisher={#MyAppPublisher}
AppPublisherURL={#MyAppURL}
AppSupportURL={#MyAppURL}
AppUpdatesURL={#MyAppURL}
DefaultDirName={autopf}\SIKKHALOY\Hybrid
DefaultGroupName=SIKKHALOY
DisableProgramGroupPage=yes
OutputDir=Output
OutputBaseFilename=SIKKHALOY_Hybrid_Setup_{#MyAppVersion}
SetupIconFile=..\src\Sikkhaloy.Client\Assets\app.ico
UninstallDisplayIcon={app}\{#MyAppExeName}
UninstallDisplayName={#MyAppName}
Compression=lzma2/ultra64
SolidCompression=yes
WizardStyle=modern
PrivilegesRequired=admin
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=6.1sp1
CloseApplications=yes
CloseApplicationsFilter=SikkhaloyHybrid.exe,SikkhaloyHybrid.SyncAgent.exe
RestartApplications=no

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"; Flags: checkedonce

[Files]
Source: "{#MySourceDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs; Excludes: "*.pdb,*.xml,_buildcheck\*"

[Icons]
Name: "{group}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"; IconFilename: "{app}\{#MyAppExeName}"; Comment: "SIKKHALOY Hybrid school management"
Name: "{autodesktop}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"; IconFilename: "{app}\{#MyAppExeName}"; Tasks: desktopicon; Comment: "SIKKHALOY Hybrid school management"
Name: "{group}\{cm:UninstallProgram,{#MyAppName}}"; Filename: "{uninstallexe}"; IconFilename: "{app}\{#MyAppExeName}"

[Run]
; background auto-sync: start-at-logon entry + start, as the user who ran setup (silent updates: the app does it on restart)
Filename: "{app}\{#MyAgentExeName}"; Parameters: "--install"; Flags: runasoriginaluser nowait skipifsilent runhidden
Filename: "{app}\{#MyAppExeName}"; Description: "{cm:LaunchProgram,{#StringChange(MyAppName, '&', '&&')}}"; Flags: nowait postinstall skipifsilent

[UninstallDelete]
Type: filesandordirs; Name: "{app}\wwwroot"
Type: filesandordirs; Name: "{app}\runtimes"

[Code]
const
  RunKey = 'Software\Microsoft\Windows\CurrentVersion\Run';
  RunValue = 'SikkhaloyHybridSync';

{ Stop the background agent so its files can be replaced / removed: ask it nicely (it finishes the write in
  progress), then make sure. Local data in %LOCALAPPDATA% is not touched. }
procedure StopSyncAgent();
var
  Agent: String;
  Code: Integer;
begin
  Agent := ExpandConstant('{app}\{#MyAgentExeName}');
  if FileExists(Agent) then
    Exec(Agent, '--stop --wait 20', '', SW_HIDE, ewWaitUntilTerminated, Code);
  Exec(ExpandConstant('{sys}\taskkill.exe'), '/F /IM {#MyAgentExeName}', '', SW_HIDE, ewWaitUntilTerminated, Code);
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
begin
  StopSyncAgent();
  Result := '';
end;

{ Remove the start-at-logon value from every loaded user profile (the uninstaller runs as admin, so HKCU alone
  could be the wrong user). }
procedure RemoveRunValues();
var
  Users: TArrayOfString;
  I: Integer;
begin
  RegDeleteValue(HKEY_CURRENT_USER, RunKey, RunValue);
  if RegGetSubkeyNames(HKEY_USERS, '', Users) then
    for I := 0 to GetArrayLength(Users) - 1 do
      RegDeleteValue(HKEY_USERS, Users[I] + '\' + RunKey, RunValue);
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
begin
  if CurUninstallStep = usUninstall then
  begin
    StopSyncAgent();
    RemoveRunValues();
  end;
end;
