; Vigilo installer script (Inno Setup 6). Called by installer/build.ps1; by hand: iscc /DAppVersion=1.2.3 /DSourceDir=... Vigilo.iss
; Installs into Program Files: for security, the "start with Windows" task is only created for the exe there.

#ifndef AppVersion
  #define AppVersion "0.0.0"
#endif
#ifndef SourceDir
  #define SourceDir "..\artifacts\publish"
#endif
#ifndef OutputDir
  #define OutputDir "..\artifacts\installer"
#endif

#define AppName "Vigilo"
#define AppExe "Vigilo.App.exe"

[Setup]
AppId={{6B0B4C2E-7E1D-4C5B-9C3A-5F2A1E8D9B47}
AppName={#AppName}
AppVersion={#AppVersion}
AppVerName={#AppName} {#AppVersion}
AppPublisher=Vigilo
DefaultDirName={autopf}\{#AppName}
DisableProgramGroupPage=yes
DisableDirPage=auto
PrivilegesRequired=admin
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0.17763
OutputDir={#OutputDir}
OutputBaseFilename=Vigilo-{#AppVersion}-kurulum
Compression=lzma2/max
SolidCompression=yes
WizardStyle=modern
SetupIconFile=..\src\Vigilo.App\Assets\vigilo.ico
UninstallDisplayIcon={app}\{#AppExe}
UninstallDisplayName={#AppName}
CloseApplications=force
RestartApplications=no
ShowLanguageDialog=no

[Languages]
Name: "tr"; MessagesFile: "compiler:Languages\Turkish.isl"

[Tasks]
Name: "autostart"; Description: "Windows açılınca Vigilo'yu başlat (tam sensör erişimiyle)"; Flags: checkedonce; Check: InstallsToProgramFiles
Name: "desktopicon"; Description: "Masaüstü kısayolu oluştur"; Flags: unchecked

[Files]
Source: "{#SourceDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{autoprograms}\{#AppName}"; Filename: "{app}\{#AppExe}"
Name: "{autodesktop}\{#AppName}"; Filename: "{app}\{#AppExe}"; Tasks: desktopicon

[Run]
; Setup already runs as administrator, so the task is created without a UAC prompt.
Filename: "{app}\{#AppExe}"; Parameters: "--autostart on"; Flags: runhidden waituntilterminated; Tasks: autostart; StatusMsg: "Windows ile başlatma ayarlanıyor..."
Filename: "{app}\{#AppExe}"; Parameters: "--autostart off"; Flags: runhidden waituntilterminated; Tasks: not autostart
; If start-at-logon was chosen, start now through the same task (full access); otherwise as the normal user.
; These also run on silent in-app updates (no skipifsilent), so the updated app relaunches itself.
; schtasks runs hidden and its failure is invisible, so EnsureStarted checks that the app really came up.
Filename: "{sys}\schtasks.exe"; Parameters: "/Run /TN ""{#AppName}"""; Description: "Vigilo'yu şimdi başlat"; Flags: postinstall runhidden runascurrentuser; Tasks: autostart; AfterInstall: EnsureStarted
Filename: "{app}\{#AppExe}"; Description: "Vigilo'yu şimdi başlat"; Flags: postinstall nowait runasoriginaluser; Tasks: not autostart

[UninstallRun]
Filename: "{sys}\taskkill.exe"; Parameters: "/IM {#AppExe} /F"; Flags: runhidden; RunOnceId: "KillVigilo"
Filename: "{app}\{#AppExe}"; Parameters: "--autostart off"; Flags: runhidden waituntilterminated; RunOnceId: "AutostartOff"
; Fallback if the app cannot delete the task (e.g. a corrupted file): Task Scheduler directly.
Filename: "{sys}\schtasks.exe"; Parameters: "/Delete /TN ""{#AppName}"" /F"; Flags: runhidden; RunOnceId: "DeleteTask"

[Code]
function PrepareToInstall(var NeedsRestart: Boolean): String;
var
  ResultCode: Integer;
begin
  // Ensure any running tray-only Vigilo instance is closed cleanly before replacing files during an upgrade.
  Exec(ExpandConstant('{sys}\taskkill.exe'), '/IM {#AppExe} /F', '', SW_HIDE, ewWaitUntilTerminated, ResultCode);
  Result := '';
end;

// The app refuses to create the start-at-logon task outside Program Files (AutostartTask.IsTrustedLocation: the task runs
// elevated, so its exe must not be user-writable). Setup must not offer the task there: it would be missing, and starting
// the app through it after setup would silently do nothing.
function InstallsToProgramFiles: Boolean;
var
  Dir: String;
begin
  Dir := Lowercase(AddBackslash(WizardDirValue));
  Result := (Pos(Lowercase(AddBackslash(ExpandConstant('{commonpf64}'))), Dir) = 1)
    or (Pos(Lowercase(AddBackslash(ExpandConstant('{commonpf32}'))), Dir) = 1);
end;

function NextButtonClick(CurPageID: Integer): Boolean;
begin
  Result := True;
  if (CurPageID = wpSelectDir) and not WizardSilent and not InstallsToProgramFiles then
    Result := MsgBox('Vigilo bu klasöre kurulursa Windows açılınca kendiliğinden başlayamaz.' + #13#10 +
                     'Güvenlik nedeniyle bu özellik yalnızca Program Files altında çalışır.' + #13#10#13#10 +
                     'Yine de bu klasöre kurulsun mu?', mbConfirmation, MB_YESNO or MB_DEFBUTTON2) = IDYES;
end;

// Fallback for when the task exists but does not start the app, or could not be created. The app holds this mutex while it
// runs (TrayApp.MutexName); if it does not appear in time, start the exe directly as the normal user. If both end up
// starting, the second instance exits by itself.
procedure EnsureStarted;
var
  Attempt, ResultCode: Integer;
begin
  for Attempt := 1 to 40 do
  begin
    if CheckForMutexes('Local\Vigilo.SingleInstance') then
    begin
      Log('Vigilo was started by the scheduled task.');
      Exit;
    end;
    Sleep(250);
  end;

  Log('The scheduled task did not start Vigilo; starting it directly.');
  if not ExecAsOriginalUser(ExpandConstant('{app}\{#AppExe}'), '', '', SW_SHOWNORMAL, ewNoWait, ResultCode) then
    Log('Direct start failed: ' + SysErrorMessage(ResultCode));
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
var
  DataDir: string;
begin
  if CurUninstallStep = usPostUninstall then
  begin
    DataDir := ExpandConstant('{localappdata}\Vigilo');
    if DirExists(DataDir) and not UninstallSilent then
    begin
      if MsgBox('Vigilo''nun kayıtlı geçmişi ve ayarları da silinsin mi?' + #13#10 + DataDir,
                mbConfirmation, MB_YESNO or MB_DEFBUTTON2) = IDYES then
        DelTree(DataDir, True, True, True);
    end;
  end;
end;
