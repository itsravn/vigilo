<p align="center">
  <img src="docs/logo.png" width="112" alt="Vigilo logo">
</p>

<h1 align="center">Vigilo</h1>

<p align="center">
  <b>A system health monitor that lives in your Windows tray and stays out of your games.</b><br>
  Live temperatures and load, long-term history, game session summaries and health warnings,<br>
  in under 0.3&nbsp;% CPU and 60&nbsp;MB of memory. Fully local, no telemetry.
</p>

<p align="center">
  <a href="../../releases/latest"><img alt="Latest release" src="https://img.shields.io/github/v/release/itsravn/vigilo?label=download&color=2ea44f"></a>
  <img alt="Windows 10/11" src="https://img.shields.io/badge/Windows-10%20%7C%2011-0078D4">
  <img alt=".NET 10" src="https://img.shields.io/badge/.NET-10-512BD4">
  <img alt="No telemetry" src="https://img.shields.io/badge/telemetry-none-555">
</p>

<p align="center">
  <img src="docs/images/demo.gif" width="460" alt="Opening the Vigilo panel from the tray, then History and Settings">
</p>

## Why Vigilo

Most monitors either show a wall of live numbers or forget everything when you close them. Vigilo sits quietly in the
tray, records what your hardware does all day, and tells you when something is actually changing: a GPU that runs a few
degrees hotter than it did a month ago at the same load, a drive wearing out, memory that is always full.

- **One click away.** Click the tray icon and a compact panel opens above the clock. There is no main window.
- **Built for gaming.** No overlay, no injection, nothing hooks into your game. Warnings wait until you finish
  playing, and the tray icon slows down to one update every 10 seconds while a fullscreen game runs.
- **Light by contract.** Every change is measured against a hard budget. On an RTX 4050 laptop with an i7-13700H it
  averages 0.02 % CPU, 39 MB of memory and 0.73 MB of disk writes per hour.
- **Private.** No telemetry. Everything stays in `%LOCALAPPDATA%\Vigilo` on your PC; the only optional network request
  checks GitHub Releases for a newer version number (can be turned off in Settings).

## Screenshots

<table>
  <tr>
    <td align="center"><img src="docs/images/panel.png" width="300" alt="Vigilo panel with six live cards"><br><sub>Live panel: six cards with 10-minute charts</sub></td>
    <td align="center"><img src="docs/images/settings.png" width="300" alt="Vigilo settings"><br><sub>Settings: notifications, quiet hours, tray value</sub></td>
  </tr>
  <tr>
    <td align="center"><img src="docs/images/live.gif" width="300" alt="Live panel updating"><br><sub>Values and charts update every 2 seconds</sub></td>
    <td align="center"><img src="docs/images/tray.png" width="300" alt="Tray icon showing the GPU temperature"><br><sub>The tray icon shows the value you pick</sub></td>
  </tr>
</table>

> The app's interface is in Turkish for now. An English UI is on the roadmap.

## Features

- **Tray icon** with a live value of your choice (GPU/CPU temperature or load), colored by threshold.
- **Panel** with CPU, GPU, VRAM, RAM, disk and network cards and their last 10 minutes.
- **History** for the last 24 hours, 7 days and 30 days, plus game sessions and health events.
- **Game sessions** are detected automatically (fullscreen or sustained GPU load). Each one gets a summary: duration,
  average and peak temperature, load and throttling count.
- **Health warnings** as Windows notifications, with quiet hours and postponing while you play:
  - memory pressure
  - abnormal load while you are away from the PC
  - temperature drift over weeks at the same load
  - GPU throttling
  - NVMe wear, spare capacity and temperature
- **Copy diagnostics** puts a clean, data-only summary of the last 10 minutes and the top processes on your clipboard,
  ready to paste into a forum or chat. No user name or machine name.
- **Self-test** (tray menu) measures Vigilo's own CPU, memory, disk use and panel open time against its budget.

## Install

1. Download `Vigilo-<version>-kurulum.exe` (installer) from [Releases](../../releases/latest) and run it.
   No .NET install needed; the package carries its own runtime.
2. Keep "start with Windows" checked to have Vigilo start at logon with full sensor access, without a UAC prompt.
   This needs the default Program Files folder; setup does not offer it for other folders.
3. For CPU temperature, install [PawnIO](https://pawnio.eu/). Without it Vigilo runs in limited mode: GPU, load, memory,
   disk health and network still work, CPU temperature does not.

Prefer no installer? Use `Vigilo-<version>-tasinabilir.zip` (portable). "Start with Windows" is not available there,
because the elevated startup task is only created for a copy under Program Files.

To uninstall, use Settings > Apps > Vigilo. The startup task is removed and you are asked whether to delete the
recorded history.

## Performance budget

| Metric | Panel closed | Panel open |
| --- | --- | --- |
| Average CPU | < 0.3 % | < 2 % |
| Memory (Task Manager "Memory" column) | < 60 MB | < 120 MB |
| Disk writes | < 2 MB/hour | < 2 MB/hour |
| GPU | 0 % | 0 % except while drawing |

Vigilo never ships or loads the WinRing0 driver that Microsoft Defender flags; low-level access goes only through
[PawnIO](https://pawnio.eu/). CI fails the build if WinRing0 shows up anywhere. More in
[docs/ARCHITECTURE.md](docs/ARCHITECTURE.md) and [docs/KNOWN-ISSUES.md](docs/KNOWN-ISSUES.md).

## Build from source

Requirements: Windows 10/11 x64 and the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0).

```powershell
dotnet build -c Release
dotnet test

# Run the tray app (run as administrator for full sensor access)
dotnet run --project src/Vigilo.App -c Release

# Dump every sensor (--out file.txt to save it, --storage to include disks)
dotnet run --project src/Vigilo.App -- --dump

# Self-test: ~13 min of measurements, report copied to the clipboard
dotnet run --project src/Vigilo.App -c Release -- --selftest

# Measure a running Vigilo from outside
dotnet run --project tools/PerfProbe -- --minutes 5

# Build the installer (needs Inno Setup 6)
pwsh installer/build.ps1 -Version 1.0.0
```

Pushing a `v1.2.3` tag runs the release workflow: tests, installer build and a draft GitHub Release.

```
src/Vigilo.Core/      sensors, sampling, health rules (no dependencies)
src/Vigilo.Storage/   SQLite recording, rollup, retention (depends on Core)
src/Vigilo.App/       WPF tray app, panel, settings (depends on Core and Storage)
tests/Vigilo.Tests/   xUnit tests with fake sensors, no real hardware needed
tools/PerfProbe/      external CPU/memory probe
installer/            Inno Setup script and build script
```

## Built with

[LibreHardwareMonitorLib](https://github.com/LibreHardwareMonitor/LibreHardwareMonitor) ·
[PawnIO](https://pawnio.eu/) · [H.NotifyIcon](https://github.com/HavenDV/H.NotifyIcon) ·
[Microsoft.Data.Sqlite](https://learn.microsoft.com/dotnet/standard/data/sqlite/) · NVML · Windows PDH
