; Installer for Lupa. Build it with package.cmd (requires Inno Setup 6).

#define AppName "Lupa"
#define AppExe "Lupa.exe"
; Built by package.cmd. The version comes from Cargo.toml.
#define BuiltExe AddBackslash(SourcePath) + "..\target\release\lupa.exe"
#define AppVersion GetVersionNumbersString(BuiltExe)

[Setup]
AppId={{5DC86003-5741-4CE2-A25E-5DED0357E5D9}
AppName={#AppName}
AppVersion={#AppVersion}
AppVerName={#AppName} {#AppVersion}
VersionInfoVersion={#AppVersion}
UninstallDisplayName={#AppName}
UninstallDisplayIcon={app}\{#AppExe}
; Per-user install into %LOCALAPPDATA%\Programs, so no admin prompt.
PrivilegesRequired=lowest
DefaultDirName={autopf}\{#AppName}
DisableProgramGroupPage=yes
DisableReadyPage=yes
; Lupa uses per-monitor DPI APIs that need Windows 10 version 1703 or later.
MinVersion=10.0.15063
SetupIconFile=..\Lupa.ico
WizardStyle=modern
Compression=lzma2
SolidCompression=yes
OutputDir=..\dist
OutputBaseFilename=LupaSetup-{#AppVersion}

[Tasks]
Name: "startup"; Description: "Start {#AppName} when I sign in to Windows"
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"; Flags: unchecked

[Files]
Source: "{#BuiltExe}"; DestDir: "{app}"; DestName: "{#AppExe}"; Flags: ignoreversion

[Icons]
Name: "{autoprograms}\{#AppName}"; Filename: "{app}\{#AppExe}"
Name: "{autodesktop}\{#AppName}"; Filename: "{app}\{#AppExe}"; Tasks: desktopicon

[Registry]
; The same value the app's "Start with Windows" tray option writes. Removed on uninstall either way.
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Run"; ValueType: string; ValueName: "{#AppName}"; ValueData: """{app}\{#AppExe}"" --startup"; Flags: uninsdeletevalue; Tasks: startup
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Run"; ValueType: none; ValueName: "{#AppName}"; Flags: deletevalue uninsdeletevalue; Tasks: not startup

[UninstallDelete]
; The settings. Updating doesn't uninstall first, so they survive updates.
Type: filesandordirs; Name: "{userappdata}\{#AppName}"

[Run]
Filename: "{app}\{#AppExe}"; Description: "{cm:LaunchProgram,{#AppName}}"; Flags: nowait postinstall skipifsilent

[Code]
const
  WM_CLOSE = $0010;
  // Must match the names in src\main.rs and src\win\app.rs.
  AppMutexName = 'Lupa-SingleInstance';
  AppWindowTitle = 'LupaMessageWindow';
  StillRunningMessage = 'Lupa is still running. Exit it from its tray icon, then try again.';

// Asks a running Lupa to exit through its normal shutdown (which undoes any zoom),
// then waits up to 5 seconds for it to go away.
function CloseRunningApp(): Boolean;
var
  Wnd: HWND;
  I: Integer;
begin
  Wnd := FindWindowByWindowName(AppWindowTitle);
  if Wnd <> 0 then
    PostMessage(Wnd, WM_CLOSE, 0, 0);

  I := 0;
  while CheckForMutexes(AppMutexName) and (I < 50) do
  begin
    Sleep(100);
    I := I + 1;
  end;
  Result := not CheckForMutexes(AppMutexName);
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
begin
  if CloseRunningApp() then
    Result := ''
  else
    Result := StillRunningMessage;
end;

function InitializeUninstall(): Boolean;
begin
  Result := CloseRunningApp();
  if not Result then
    MsgBox(StillRunningMessage, mbError, MB_OK);
end;
