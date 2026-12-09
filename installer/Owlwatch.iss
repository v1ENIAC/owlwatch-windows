#ifndef MyAppVersion
  #define MyAppVersion "1.7.9"
#endif
#ifndef PublishDir
  #define PublishDir "..\publish"
#endif
#ifndef OutputDirPath
  #define OutputDirPath "..\artifacts"
#endif

#define MyAppName "Owlwatch"
#define MyAppPublisher "ProjectTieneDiaga"
#define MyAppURL "https://projecttienediagadv.net.tr/projects/owlwatch/"
#define MyAppExeName "Owlwatch.exe"

[Setup]
AppId={{7B6F9F2C-5E4A-4C91-9A63-9C84E1D0E418}
AppName={#MyAppName}
AppVersion={#MyAppVersion}
AppVerName={#MyAppName} {#MyAppVersion}
AppPublisher={#MyAppPublisher}
AppPublisherURL={#MyAppURL}
AppSupportURL={#MyAppURL}
AppUpdatesURL=https://github.com/v1ENIAC/owlwatch-windows/releases
DefaultDirName={autopf}\{#MyAppName}
DefaultGroupName={#MyAppName}
DisableProgramGroupPage=yes
LicenseFile=..\LICENSE
SetupIconFile=..\src\Owlwatch.Desktop\Assets\owlwatch.ico
UninstallDisplayIcon={app}\{#MyAppExeName}
UninstallDisplayName={#MyAppName}
OutputDir={#OutputDirPath}
OutputBaseFilename=Owlwatch-Setup-x64
PrivilegesRequired=lowest
PrivilegesRequiredOverridesAllowed=dialog
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
Compression=lzma2/max
SolidCompression=yes
WizardStyle=modern
CloseApplications=force
RestartApplications=no

[Languages]
Name: "turkish"; MessagesFile: "compiler:Languages\Turkish.isl"
Name: "english"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "desktopicon"; Description: "Masaüstü kısayolu oluştur"; GroupDescription: "{cm:AdditionalIcons}"
Name: "autostart"; Description: "Windows başlangıcında otomatik çalıştır"; GroupDescription: "Başlangıç Seçenekleri:"; Flags: unchecked

[InstallDelete]
Type: files; Name: "{app}\Owlwatch.Desktop.exe"
Type: filesandordirs; Name: "{app}\wwwroot"
Type: filesandordirs; Name: "{localappdata}\Owlwatch\ui"

[UninstallDelete]
Type: files; Name: "{app}\Owlwatch.Desktop.exe"
Type: filesandordirs; Name: "{app}\wwwroot"
Type: dirifempty; Name: "{app}"

[Files]
Source: "{#PublishDir}\{#MyAppExeName}"; DestDir: "{app}"; DestName: "Owlwatch.exe"; Flags: ignoreversion
Source: "..\LICENSE"; DestDir: "{app}"; DestName: "LICENSE.txt"; Flags: ignoreversion

[Icons]
Name: "{autoprograms}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"
Name: "{autodesktop}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"; Tasks: desktopicon
Name: "{autoprograms}\{#MyAppName} Kaldır"; Filename: "{uninstallexe}"

[Registry]
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Run"; ValueType: string; ValueName: "Owlwatch"; ValueData: """{app}\{#MyAppExeName}"""; Flags: uninsdeletevalue; Tasks: autostart

[Run]
Filename: "{app}\{#MyAppExeName}"; Description: "Owlwatch'ı şimdi başlat"; Flags: nowait postinstall skipifsilent

[Code]
const
  ProcessSynchronizeAccess = $00100000;

function OpenProcess(DesiredAccess: LongWord; InheritHandle: Boolean; ProcessId: LongWord): LongWord;
  external 'OpenProcess@kernel32.dll stdcall';
function WaitForSingleObject(Handle, Milliseconds: LongWord): LongWord;
  external 'WaitForSingleObject@kernel32.dll stdcall';
function CloseHandle(Handle: LongWord): Boolean;
  external 'CloseHandle@kernel32.dll stdcall';

function InitializeSetup(): Boolean;
var
  AppPid: Integer;
  AppHandle: LongWord;
begin
  Result := True;
  AppPid := StrToIntDef(ExpandConstant('{param:OWLUPDATEPID|0}'), 0);
  if AppPid <= 0 then
    exit;
  AppHandle := OpenProcess(ProcessSynchronizeAccess, False, AppPid);
  if AppHandle <> 0 then
  begin
    WaitForSingleObject(AppHandle, 15000);
    CloseHandle(AppHandle);
  end;
end;

function PowerShellLiteral(Value: String): String;
begin
  StringChangeEx(Value, #39, #39 + #39, True);
  Result := #39 + Value + #39;
end;

function CloseInstalledOwlwatch(): Boolean;
var
  Script: String;
  ResultCode: Integer;
begin
  if not FileExists(ExpandConstant('{app}\{#MyAppExeName}')) and
     not FileExists(ExpandConstant('{app}\Owlwatch.Desktop.exe')) then
  begin
    Result := True;
    exit;
  end;
  { Match the installation path so a portable copy elsewhere is unaffected. }
  Script := '$ErrorActionPreference = ''Stop''; $paths = @(' +
    PowerShellLiteral(ExpandConstant('{app}\{#MyAppExeName}')) + ', ' +
    PowerShellLiteral(ExpandConstant('{app}\Owlwatch.Desktop.exe')) + '); ' +
    '$apps = Get-Process -Name Owlwatch,Owlwatch.Desktop -ErrorAction SilentlyContinue; ' +
    'foreach ($app in $apps) { if ($app.Path -and $app.Path -in $paths) { ' +
    'if (-not $app.WaitForExit(2500)) { ' +
    'try { Stop-Process -InputObject $app -Force } catch { if (-not $app.HasExited) { throw } }; ' +
    'if (-not $app.WaitForExit(10000)) { exit 1 } } } }; exit 0';
  Result := Exec(ExpandConstant('{sys}\WindowsPowerShell\v1.0\powershell.exe'),
    '-NoProfile -NonInteractive -Command "' + Script + '"', '', SW_HIDE,
    ewWaitUntilTerminated, ResultCode) and (ResultCode = 0);
  Log(Format('Owlwatch process shutdown result: %d', [ResultCode]));
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
begin
  Result := '';
  if not CloseInstalledOwlwatch() then
    Result := ExpandConstant('{cm:OwlwatchCloseFailed}');
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
var
  StartupCommand: String;
begin
  if (CurUninstallStep = usAppMutexCheck) and not CloseInstalledOwlwatch() then
    RaiseException(ExpandConstant('{cm:OwlwatchCloseFailed}'));

  if CurUninstallStep = usUninstall then
  begin
    if RegQueryStringValue(HKCU, 'Software\Microsoft\Windows\CurrentVersion\Run',
      'OwlwatchDesktop', StartupCommand) and
      (CompareText(StartupCommand, '"' + ExpandConstant('{app}\{#MyAppExeName}') + '"') = 0) then
      RegDeleteValue(HKCU, 'Software\Microsoft\Windows\CurrentVersion\Run', 'OwlwatchDesktop');
  end;
end;

[CustomMessages]
turkish.OwlwatchCloseFailed=Owlwatch kapatılamadı. Sistem tepsisinden Çıkış seçeneğini kullanıp tekrar deneyin.
english.OwlwatchCloseFailed=Owlwatch could not be closed. Exit it from the system tray and try again.
