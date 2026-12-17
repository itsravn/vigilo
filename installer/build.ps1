# Vigilo yayın paketi: bağımsız (self-contained) ve ReadyToRun derlenmiş dosyalar + Inno Setup kurulumu.
# Kullanım (repo kökünde): pwsh installer/build.ps1 [-Version 1.2.3]
# Çıktı: artifacts/installer/Vigilo-<sürüm>-kurulum.exe ve artifacts/Vigilo-<sürüm>-tasinabilir.zip
param(
    [string]$Version
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
Set-Location $root

if (-not $Version) {
    $Version = ([xml](Get-Content Directory.Build.props)).Project.PropertyGroup.Version | Where-Object { $_ } | Select-Object -First 1
}
if ($Version -notmatch '^\d+\.\d+\.\d+$') { throw "Geçersiz sürüm: $Version" }

$publish = Join-Path $root 'artifacts/publish'
$installerOut = Join-Path $root 'artifacts/installer'
Remove-Item -Recurse -Force $publish, $installerOut -ErrorAction SilentlyContinue

# Tek dosya değil, klasör: tek dosyalı WPF yerel DLL'leri %TEMP%'e açar; yükseltilmiş çalışan bir uygulama için
# kullanıcının yazabildiği klasörden DLL yüklemek istemiyoruz. ReadyToRun: açılışta ve ilk turlarda JIT maliyeti yok.
dotnet publish src/Vigilo.App -c Release -r win-x64 --self-contained true `
    -p:PublishReadyToRun=true -p:Version=$Version -p:SatelliteResourceLanguages=tr -p:DebugType=none -o $publish
if ($LASTEXITCODE -ne 0) { throw 'dotnet publish başarısız' }

# WinRing0 asla: pakette sürücü dosyası olmamalı.
$bad = Get-ChildItem -Recurse -File $publish -Filter '*WinRing0*'
if ($bad) { throw "Pakette WinRing0 dosyası var: $($bad.FullName -join ', ')" }

$zip = Join-Path $root "artifacts/Vigilo-$Version-tasinabilir.zip"
Remove-Item -Force $zip -ErrorAction SilentlyContinue
Compress-Archive -Path (Join-Path $publish '*') -DestinationPath $zip

$iscc = Get-Command iscc.exe -ErrorAction SilentlyContinue | Select-Object -ExpandProperty Source
if (-not $iscc) {
    $iscc = @("${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe", "$env:ProgramFiles\Inno Setup 6\ISCC.exe", "$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe") |
        Where-Object { Test-Path $_ } | Select-Object -First 1
}
if (-not $iscc) { throw 'Inno Setup 6 bulunamadı (https://jrsoftware.org/isdl.php veya: winget install JRSoftware.InnoSetup)' }

& $iscc "/DAppVersion=$Version" "/DSourceDir=$publish" "/DOutputDir=$installerOut" (Join-Path $PSScriptRoot 'Vigilo.iss')
if ($LASTEXITCODE -ne 0) { throw 'Inno Setup derlemesi başarısız' }

Get-ChildItem $installerOut, $zip | ForEach-Object { "{0}  {1:N1} MB" -f $_.FullName, ($_.Length / 1MB) }
