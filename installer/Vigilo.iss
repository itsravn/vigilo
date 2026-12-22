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
Name: "autostart"; Description: "Windows açılınca Vigilo'yu başlat (tam sensör erişimiyle)"; Flags: checkedonce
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
Filename: "{sys}\schtasks.exe"; Parameters: "/Run /TN ""{#AppName}"""; Description: "Vigilo'yu şimdi başlat"; Flags: postinstall runhidden skipifsilent; Tasks: autostart
Filename: "{app}\{#AppExe}"; Description: "Vigilo'yu şimdi başlat"; Flags: postinstall nowait skipifsilent runasoriginaluser; Tasks: not autostart
; On silent in-app updates, relaunch automatically after the autostart task has been updated above.
Filename: "{sys}\schtasks.exe"; Parameters: "/Run /TN ""{#AppName}"""; Flags: runhidden; Tasks: autostart; Check: WizardSilent
Filename: "{app}\{#AppExe}"; Flags: nowait runasoriginaluser; Tasks: not autostart; Check: WizardSilent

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
