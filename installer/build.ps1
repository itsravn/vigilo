# Vigilo release package: self-contained, ReadyToRun-compiled files + Inno Setup installer.
# Usage (from the repo root): pwsh installer/build.ps1 [-Version 1.2.3]
# Output: artifacts/installer/Vigilo-<version>-kurulum.exe and artifacts/Vigilo-<version>-tasinabilir.zip
param(
    [string]$Version
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
Set-Location $root

if (-not $Version) {
    $Version = ([xml](Get-Content Directory.Build.props)).Project.PropertyGroup.Version | Where-Object { $_ } | Select-Object -First 1
}
if ($Version -notmatch '^\d+\.\d+\.\d+$') { throw "Invalid version: $Version" }

$publish = Join-Path $root 'artifacts/publish'
$installerOut = Join-Path $root 'artifacts/installer'
Remove-Item -Recurse -Force $publish, $installerOut -ErrorAction SilentlyContinue

# A folder, not a single file: single-file WPF extracts native DLLs to %TEMP%, and an elevated app must not load
# DLLs from a user-writable folder. ReadyToRun: no JIT cost at startup and in the first ticks.
dotnet publish src/Vigilo.App -c Release -r win-x64 --self-contained true `
    -p:PublishReadyToRun=true -p:Version=$Version -p:SatelliteResourceLanguages=tr -p:DebugType=none -o $publish
if ($LASTEXITCODE -ne 0) { throw 'dotnet publish failed' }

# Never WinRing0: the package must not contain the driver file.
$bad = Get-ChildItem -Recurse -File $publish -Filter '*WinRing0*'
if ($bad) { throw "Package contains a WinRing0 file: $($bad.FullName -join ', ')" }

$zip = Join-Path $root "artifacts/Vigilo-$Version-tasinabilir.zip"
Remove-Item -Force $zip -ErrorAction SilentlyContinue
Compress-Archive -Path (Join-Path $publish '*') -DestinationPath $zip

$iscc = Get-Command iscc.exe -ErrorAction SilentlyContinue | Select-Object -ExpandProperty Source
if (-not $iscc) {
    $iscc = @("${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe", "$env:ProgramFiles\Inno Setup 6\ISCC.exe", "$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe") |
        Where-Object { Test-Path $_ } | Select-Object -First 1
}
if (-not $iscc) { throw 'Inno Setup 6 not found (https://jrsoftware.org/isdl.php or: winget install JRSoftware.InnoSetup)' }

& $iscc "/DAppVersion=$Version" "/DSourceDir=$publish" "/DOutputDir=$installerOut" (Join-Path $PSScriptRoot 'Vigilo.iss')
if ($LASTEXITCODE -ne 0) { throw 'Inno Setup build failed' }

$checksums = Join-Path $root 'artifacts/SHA256SUMS.txt'
$releaseFiles = @(Get-ChildItem $installerOut -Filter '*.exe') + @(Get-Item $zip)
$lines = foreach ($f in $releaseFiles) {
    $hash = (Get-FileHash -Path $f.FullName -Algorithm SHA256).Hash.ToLowerInvariant()
    "$hash  $($f.Name)"
}
[System.IO.File]::WriteAllLines($checksums, $lines, [System.Text.UTF8Encoding]::new($false))

Get-ChildItem $installerOut, $zip, $checksums | ForEach-Object { "{0}  {1:N1} MB" -f $_.FullName, ($_.Length / 1MB) }
