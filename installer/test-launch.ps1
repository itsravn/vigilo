# Installs the built package silently and checks that Vigilo is running afterwards. For CI: it installs, stops and
# uninstalls Vigilo on this machine. Needs an elevated shell. Run installer/build.ps1 first.
param(
    [string]$Setup
)
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
if (-not $Setup) { $Setup = (Get-ChildItem (Join-Path $root 'artifacts/installer') -Filter '*-kurulum.exe' | Select-Object -First 1).FullName }
if (-not $Setup) { throw 'Installer not found; run installer/build.ps1 first' }
$programFiles = Join-Path $env:ProgramFiles 'Vigilo'
$cases = @(
    @{ Name = 'autostart'; Tasks = 'autostart'; Dir = $programFiles }
    @{ Name = 'no autostart'; Tasks = ''; Dir = $programFiles }
    # The autostart task cannot be created outside Program Files; the app must still start.
    @{ Name = 'other folder'; Tasks = 'autostart'; Dir = (Join-Path $env:SystemDrive 'VigiloTest') }
)
$failed = @()

foreach ($case in $cases) {
    $name = $case.Name
    $log = Join-Path $env:TEMP "vigilo-setup-$($name -replace ' ', '-').log"
    $p = Start-Process $Setup -ArgumentList '/VERYSILENT', '/SUPPRESSMSGBOXES', '/NORESTART', "/TASKS=`"$($case.Tasks)`"", "/DIR=`"$($case.Dir)`"", "/LOG=`"$log`"" -PassThru
    $null = $p.Handle # without this, ExitCode stays empty after WaitForExit
    if (-not $p.WaitForExit(180000)) { $p.Kill(); throw "Setup did not finish ($name)" }
    if ($p.ExitCode -ne 0) { Get-Content $log; throw "Setup failed with exit code $($p.ExitCode) ($name)" }

    # Still running after a few seconds, so an instance that crashes right after launch does not count.
    Start-Sleep -Seconds 8
    $running = @(Get-Process Vigilo.App -ErrorAction SilentlyContinue)
    Select-String -Path $log -Pattern 'Vigilo was started by|did not start Vigilo|Direct start failed|schtasks' | ForEach-Object { $_.Line }
    if ($running.Count -eq 1) {
        "OK: running after setup ($name)"
    }
    else {
        $failed += "$name ($($running.Count) instances)"
        Get-Content $log -Tail 60
        Get-Content (Join-Path $env:LOCALAPPDATA 'Vigilo/error.log') -ErrorAction SilentlyContinue
    }

    Start-Process (Join-Path $case.Dir 'unins000.exe') -ArgumentList '/VERYSILENT', '/SUPPRESSMSGBOXES', '/NORESTART' -Wait
}

if ($failed) { throw "Vigilo was not running after setup: $($failed -join ', ')" }
