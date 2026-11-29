; One-file installer, same style as SIKKHALOY Attendance Device.
; Build: SmsSenderApp\Installer\Build-Installer.ps1 -BumpVersion

#define MyAppName "SIKKHALOY SMS Sender"
#ifndef MyAppVersion
#define MyAppVersion "1.0.1"
#endif
#define MyAppPublisher "IT Genius"
#define MyAppURL "https://sikkhaloy.com"
#define MyAppExeName "SmsSenderApp.exe"
#define MySourceDir "..\bin\Release"

[Setup]
AppId={{B7E4D1A2-6C5E-4F80-8D21-9A0B1C2D3E4F}
AppName={#MyAppName}
AppVersion={#MyAppVersion}
AppVerName={#MyAppName} {#MyAppVersion}
AppPublisher={#MyAppPublisher}
AppPublisherURL={#MyAppURL}
AppSupportURL={#MyAppURL}
AppUpdatesURL={#MyAppURL}
DefaultDirName={autopf}\SIKKHALOY\SmsSenderApp
DefaultGroupName=SIKKHALOY
DisableProgramGroupPage=yes
OutputDir=Output
OutputBaseFilename=SIKKHALOY_SmsSender_Setup_{#MyAppVersion}
SetupIconFile=..\Resources\Sikkhaloy.ico
UninstallDisplayIcon={app}\{#MyAppExeName}
Compression=lzma2/ultra64
SolidCompression=yes
WizardStyle=modern
PrivilegesRequired=admin
CloseApplications=force
RestartApplications=no
ArchitecturesAllowed=x86compatible
MinVersion=6.1sp1

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"; Flags: checkedonce

[Files]
Source: "{#MySourceDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs; Excludes: "*.pdb,*.vshost.*,*.application,*.manifest,*.deploy,app.publish\*,Application Files\*,setup.exe,publish.htm"

[Icons]
Name: "{group}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"
Name: "{autodesktop}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"; Tasks: desktopicon
Name: "{commonstartup}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"
Name: "{group}\{cm:UninstallProgram,{#MyAppName}}"; Filename: "{uninstallexe}"

[Run]
Filename: "{app}\{#MyAppExeName}"; Description: "{cm:LaunchProgram,{#StringChange(MyAppName, '&', '&&')}}"; Flags: nowait postinstall skipifsilent

[Code]
function IsDotNet472Installed: Boolean;
var
  Release: Cardinal;
begin
  Result := RegQueryDWordValue(HKLM, 'SOFTWARE\Microsoft\NET Framework Setup\NDP\v4\Full', 'Release', Release)
    and (Release >= 461808);
  if not Result then
    Result := RegQueryDWordValue(HKLM, 'SOFTWARE\WOW6432Node\Microsoft\NET Framework Setup\NDP\v4\Full', 'Release', Release)
      and (Release >= 461808);
end;

function InitializeSetup: Boolean;
begin
  Result := True;
  if not IsDotNet472Installed then
  begin
    MsgBox(
      'This PC needs Microsoft .NET Framework 4.7.2 or newer before SIKKHALOY SMS Sender can run.',
      mbError, MB_OK);
    Result := False;
  end;
end;
