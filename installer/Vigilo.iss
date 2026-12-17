; Vigilo kurulum betiği (Inno Setup 6). installer/build.ps1 çağırır; elle: iscc /DAppVersion=1.2.3 /DSourceDir=... Vigilo.iss
; Kurulum Program Files'a yapılır: "Windows ile başlat" görevi güvenlik gereği yalnızca buradaki exe için kurulur.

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
; Kurulum zaten yönetici olarak çalışıyor: görev UAC sorusu olmadan kurulur.
Filename: "{app}\{#AppExe}"; Parameters: "--autostart on"; Flags: runhidden waituntilterminated; Tasks: autostart; StatusMsg: "Windows ile başlatma ayarlanıyor..."
Filename: "{app}\{#AppExe}"; Parameters: "--autostart off"; Flags: runhidden waituntilterminated; Tasks: not autostart
; Açılışta başlat seçildiyse şimdi de aynı görevle (tam erişim) başlatılır; değilse normal kullanıcı olarak.
Filename: "{sys}\schtasks.exe"; Parameters: "/Run /TN ""{#AppName}"""; Description: "Vigilo'yu şimdi başlat"; Flags: postinstall runhidden skipifsilent; Tasks: autostart
Filename: "{app}\{#AppExe}"; Description: "Vigilo'yu şimdi başlat"; Flags: postinstall nowait skipifsilent runasoriginaluser; Tasks: not autostart

[UninstallRun]
Filename: "{sys}\taskkill.exe"; Parameters: "/IM {#AppExe} /F"; Flags: runhidden; RunOnceId: "KillVigilo"
Filename: "{app}\{#AppExe}"; Parameters: "--autostart off"; Flags: runhidden waituntilterminated; RunOnceId: "AutostartOff"
; Uygulama görevi silemezse (ör. dosya bozuk) yedek: doğrudan Görev Zamanlayıcı.
Filename: "{sys}\schtasks.exe"; Parameters: "/Delete /TN ""{#AppName}"" /F"; Flags: runhidden; RunOnceId: "DeleteTask"

[Code]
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
