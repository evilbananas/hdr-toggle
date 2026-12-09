; Inno Setup script for HDR Toggle. Based on Color Profile Keeper's installer.
; Don't compile this directly: run build-installer.ps1, which publishes the app into dist\app first.

#define AppName "HDR Toggle"
#define AppExe "HdrToggle.exe"
#define AppDir "..\dist\app"
; The app's AppUserModelID (see Toast.cs). On the Start menu shortcut, it lets Windows tie notifications to the app.
#define AppUserModelId "HDRToggle"
; build-installer.ps1 passes <Version> from the csproj as /DAppVersion=...
; Compiling by hand falls back to the built exe's four-part version.
#ifndef AppVersion
  #define AppVersion GetVersionNumbersString(AppDir + "\" + AppExe)
#endif

[Setup]
; Identifies the app to Windows across versions, so a new installer upgrades the old install.
; Keep it the same forever. Never copy it into a different app.
AppId={{3D4B39FC-B6E8-4D39-9ADE-8C4B3F5B384C}
AppName={#AppName}
AppVersion={#AppVersion}
AppVerName={#AppName} {#AppVersion}
; Name in Settings > Apps. Windows already shows the version beside it, so leave it out here.
UninstallDisplayName={#AppName}
AppPublisher=evilbananas
; The setup file's own version resource needs the four-part form.
VersionInfoVersion={#GetVersionNumbersString(AppDir + "\" + AppExe)}

; Per-user install: no admin prompt. {autopf} becomes %LOCALAPPDATA%\Programs here.
; The app keeps all its state under the current user anyway (HKCU Run key, %APPDATA%).
PrivilegesRequired=lowest
DefaultDirName={autopf}\HDRToggle
DisableProgramGroupPage=yes
DisableDirPage=yes

; The app targets Windows 11, and the publish is x64 only.
MinVersion=10.0.22000
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible

OutputDir=..\dist
OutputBaseFilename=HDRToggle-Setup-{#AppVersion}
SetupIconFile=..\src\app.ico
UninstallDisplayIcon={app}\{#AppExe}
Compression=lzma2/ultra64
SolidCompression=yes
WizardStyle=modern
; PrepareToInstall below stops the running app, so no "files in use" page is needed.
CloseApplications=no

[Tasks]
Name: "startup"; Description: "Start {#AppName} when I sign in to Windows"
[Files]
; Everything dotnet publish produced. The .NET runtime isn't in here; [Code] installs it if needed.
Source: "{#AppDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[InstallDelete]
; Clear out files from an older version that this one no longer ships.
Type: filesandordirs; Name: "{app}\*"

[Icons]
; Straight in the Start menu's program list, not in a folder of its own: there's only one shortcut.
; Starting it while the app runs opens the settings window (see Program.cs).
Name: "{autoprograms}\{#AppName}"; Filename: "{app}\{#AppExe}"; AppUserModelID: "{#AppUserModelId}"
[Registry]
; The same value Startup.cs writes, so the app's "Start with Windows" option shows it as on.
; Uninstall deletes it in [Code], since the app may have created it even if this task was unchecked.
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Run"; ValueType: string; \
  ValueName: "HDRToggle"; ValueData: """{app}\{#AppExe}"""; Tasks: startup

[Run]
Filename: "{app}\{#AppExe}"; Description: "Start {#AppName} now"; Flags: postinstall nowait skipifsilent

[UninstallRun]
; Stop the tray app so its files can be deleted.
Filename: "{sys}\taskkill.exe"; Parameters: "/f /im {#AppExe}"; Flags: runhidden; RunOnceId: "StopApp"

[Code]
const
  // Keep the major version in step with <TargetFramework> in the csproj.
  // This aka.ms link always points at the newest 10.0.x Desktop Runtime.
  DotNetMajor = '10';
  DotNetUrl = 'https://aka.ms/dotnet/10.0/windowsdesktop-runtime-win-x64.exe';
  DotNetFile = 'windowsdesktop-runtime-win-x64.exe';

var
  DownloadPage: TDownloadWizardPage;

// The app rolls forward to any 10.x runtime, so any 10.* folder will do.
function IsDotNetInstalled: Boolean;
var
  FindRec: TFindRec;
begin
  Result := FindFirst(ExpandConstant('{commonpf64}\dotnet\shared\Microsoft.WindowsDesktop.App\' + DotNetMajor + '.*'), FindRec);
  if Result then
    FindClose(FindRec);
end;

procedure InitializeWizard;
begin
  DownloadPage := CreateDownloadPage(SetupMessage(msgWizardPreparing), 'Downloading the .NET Desktop Runtime...', nil);
end;

function InstallDotNet: Boolean;
var
  ResultCode: Integer;
begin
  DownloadPage.Clear;
  DownloadPage.Add(DotNetUrl, DotNetFile, '');
  DownloadPage.Show;
  try
    try
      DownloadPage.Download;
    except
      if not DownloadPage.AbortedByUser then
        SuppressibleMsgBox('Could not download the .NET Desktop Runtime:' + #13#10 + GetExceptionMessage,
          mbCriticalError, MB_OK, IDOK);
      Result := False;
      Exit;
    end;

    DownloadPage.SetText('Installing the .NET Desktop Runtime...', '');
    // The runtime installs machine-wide, so Windows shows its own admin prompt here
    // even though this setup runs without one. ShellExec lets that prompt appear.
    if not ShellExec('', ExpandConstant('{tmp}\' + DotNetFile), '/install /passive /norestart', '',
                     SW_SHOW, ewWaitUntilTerminated, ResultCode) then
      ResultCode := -1;
    // 0 = installed, 3010 = installed but wants a reboot (the app runs fine without one).
    Result := (ResultCode = 0) or (ResultCode = 3010);
    if not Result then
      SuppressibleMsgBox('The .NET Desktop Runtime was not installed (code ' + IntToStr(ResultCode) + ').' + #13#10#13#10 +
        'You can install it yourself from https://dotnet.microsoft.com/download/dotnet/' + DotNetMajor + '.0 and run this setup again.',
        mbCriticalError, MB_OK, IDOK);
  finally
    DownloadPage.Hide;
  end;
end;

function NextButtonClick(CurPageID: Integer): Boolean;
begin
  Result := True;
  if (CurPageID = wpReady) and not IsDotNetInstalled then
    Result := InstallDotNet;
end;

procedure StopRunningApp;
var
  ResultCode: Integer;
begin
  // The app lives in the tray, with no main window to close politely, so end it. Its tray icon
  // can linger until the mouse passes over it; that's Windows, not a leftover process.
  Exec(ExpandConstant('{sys}\taskkill.exe'), '/f /im {#AppExe}', '', SW_HIDE, ewWaitUntilTerminated, ResultCode);
  Sleep(500);
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
begin
  StopRunningApp;
  Result := '';
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
var
  DataDir: String;
begin
  if CurUninstallStep = usPostUninstall then
  begin
    RegDeleteValue(HKCU, 'Software\Microsoft\Windows\CurrentVersion\Run', 'HDRToggle');
    // Written by Toast.cs so notifications show the app's name and icon.
    RegDeleteKeyIncludingSubkeys(HKCU, 'Software\Classes\AppUserModelId\{#AppUserModelId}');

    DataDir := ExpandConstant('{userappdata}\HDRToggle');
    if DirExists(DataDir) and not UninstallSilent then
      if MsgBox('Also delete your saved settings and the log file?' + #13#10#13#10 +
                'Choose No to keep them for a future install.', mbConfirmation, MB_YESNO or MB_DEFBUTTON2) = IDYES then
        DelTree(DataDir, True, True, True);
  end;
end;
