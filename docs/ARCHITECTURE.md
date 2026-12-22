# Vigilo architecture

Vigilo is a Windows system health monitor that lives in the notification area (system tray). It is built to be
invisible while you play: it samples hardware sensors, keeps a long-term history on disk and turns that history
into health warnings, all inside a strict CPU, memory and disk budget.

- **Lightweight:** under 0.3 % average CPU and 60 MB of memory in the background. No measurable FPS loss in games.
- **One click away:** clicking the tray icon opens a small panel above the clock. There is no main window.
- **Health, not just numbers:** long-term trends and warnings such as temperature drift, throttling, disk wear and
  memory pressure.
- **Private:** everything stays on your PC. No telemetry; optional daily version check queries GitHub Releases only (can be disabled in Settings).
- **Out of scope:** fan control, overclocking, RGB and in-game overlays. They are risky and heavy.

## Why another monitor?

Plenty of tools show live values. None of the free ones combine a light tray UI, long-term recording and health
interpretation. Vigilo aims at that gap:

1. It compares temperature **at the same load** across weeks to catch drift, instead of alerting on absolute values.
2. It detects game sessions and writes a short summary when each one ends.
3. It tracks NVMe wear, spare capacity and temperature.
4. It shows its own resource usage in the panel.

### Driver safety

Tools that ship the old WinRing0 driver get quarantined by Microsoft Defender (the driver is a known vulnerable
driver, CVE-2020-14979). Vigilo never ships or loads WinRing0. Low-level access goes only through
[PawnIO](https://pawnio.eu/), which exposes hardware access through signed modules, via LibreHardwareMonitorLib.
Without PawnIO Vigilo runs in a limited mode and never crashes. CI fails the build if any WinRing0 file ends up in the
output or any source file references it.

## Technology

A single process collects data in the background and owns the tray icon. The panel window is created only when it
is opened and destroyed completely when it closes.

| Layer | Choice | Why |
| --- | --- | --- |
| Runtime | .NET 10 (LTS), x64 | Long support window, supported by LibreHardwareMonitorLib |
| Sensors | LibreHardwareMonitorLib (PawnIO), NVML, Windows PDH counters, iphlpapi | Temperatures from LHM, NVIDIA directly from NVML, load/disk counters from PDH, network from iphlpapi |
| Tray | H.NotifyIcon.Wpf | Dynamic icon rendering, Efficiency Mode |
| Panel UI | WPF with a small hand-made chart control | No heavy charting library; charts are drawn with `StreamGeometry` |
| Storage | SQLite (Microsoft.Data.Sqlite), WAL mode | Single file, no server, easy to query |
| Startup | Task Scheduler: at logon, highest privileges | Full sensor access without a UAC prompt on every boot |
| Distribution | Self-contained, ReadyToRun folder + Inno Setup | Fast start, no .NET install needed. Not single-file: an elevated process must not load native DLLs from `%TEMP%` |

## Components

1. **`SamplerService`:** timer-driven collector with three tiers. Fast (2 s: load, temperature, clock, power),
   medium (30 s: top 5 processes, only while the panel is open or a threshold is crossed) and slow (10 min: NVMe health).
2. **`ISensorSource`:** source abstraction. `LhmSource`, `NvmlSource`, `PdhSource`, `NetSource`.
3. **`RingBuffer`:** keeps the last 10 minutes in memory, so the panel draws its charts instantly when it opens.
4. **`BatchWriter`:** writes to SQLite once every 60 seconds in a single transaction.
5. **Rollup and retention:** hourly jobs. Raw data is kept for 7 days, per-minute aggregates for 90 days, hourly
   aggregates forever.
6. **`HealthEngine`:** builds per-load-bucket baselines and produces drift warnings and events.
7. **Tray icon and `FlyoutWindow`:** the icon, the right-click menu and the panel (dashboard, history, settings).
8. **`GameSessionDetector`:** starts a session when a fullscreen app or sustained high GPU load is detected and
   writes a summary when it ends.

Layering is strict: `Vigilo.Core` depends on nothing, `Vigilo.Storage` depends on Core, `Vigilo.App` depends on Core
and Storage.

### Database schema (summary)

```
sensors(id, key, hw_type, hw_name, sensor_type, name, unit)  -- only sensors that are recorded to disk
layouts(id, sensor_ids BLOB)                                   -- column layout of a raw row
samples_raw(ts INTEGER PK, layout_id, data BLOB)               -- 7 days; one row per tick, float32 array
samples_min(sensor_id, hour_ts, data BLOB)                     -- 90 days; per sensor-hour, 60 x (avg, min, max)
samples_hour(ts, sensor_id, avg, min, max)                     -- forever
events(id, ts, kind, severity, sensor_id, message, rule_key, end_ts, value, reference, notified) -- health events
health_state(rule_key, active, since_ts, last_fired_ts, inactive_since)                          -- persistent rule states
sessions(id, start_ts, end_ts, process_name, cpu_*, gpu_*, throttles, incomplete)                -- game sessions
```

The first design (one row per sensor, keyed by `(sensor_id, ts)`) caused about 44 MB of disk writes per hour with
60 sensors because of WAL and checkpoints. Packing raw data into one row per tick and minute aggregates into one row
per sensor-hour brought that down to about 1.8 MB per hour. Per-core sensors and voltages are never written to disk;
they live only in the in-memory ring buffer.

## Health rules

Rules run on the low-priority storage thread, never on the sampling thread, and at a different moment than
maintenance. Every rule is unit-tested with recorded synthetic data; no test depends on real hardware. The target is
at most one warning in a normal week.

| Rule | Condition |
| --- | --- |
| Memory pressure | Physical RAM or commit use at or above 90 % in at least 80 % of the last 10 minutes (min 5 min of data) |
| Abnormal idle load | User idle for at least 10 minutes (and no fullscreen app) while the GPU stays at or above 30 % in at least 80 % of the last 10 minutes |
| Temperature drift | Same load bucket (50–100 %), last 7 days vs. the previous 4 weeks: more than 5 °C warmer, with at least 3 hours of data on both sides. Evaluated once a day |
| GPU throttling | GPU clock drops below 85 % of normal for at least 20 s while load is at or above 90 % (thermal / power / other). Recorded as Info, no notification by default |
| Disk health | NVMe wear at 70 / 90 / 100 %, spare capacity below the drive's own critical threshold, temperature at or above the drive's warning threshold (fallback 70 °C SSD / 55 °C HDD) for 3 consecutive readings |

- Cooldown prevents repeat alerts for the same key (24 hours for RAM pressure, idle load and disk temperature; ~6.5 days for temperature drift; 7 days for disk spare; 30 days for disk wear).
- Quiet hours (default 23:00-08:00) and fullscreen apps postpone notifications; they are shown afterwards.
- Rules are evaluated every 10 minutes (drift once a day).

## Performance budget

The budget is an acceptance criterion, not a wish. A change that exceeds any value is not merged.

| Metric | Panel closed | Panel open | How it is measured |
| --- | --- | --- | --- |
| Average CPU | < 0.3 % | < 2 % | Self-test and PerfProbe, `Process.TotalProcessorTime` |
| CPU peak | < 1 % of one core in a 2 s window | < 5 % | Self-test |
| Memory (private working set, the Task Manager "Memory" column) | < 60 MB | < 120 MB | Self-test (`--selftest`) |
| Disk writes | < 2 MB/hour | same | Database file growth |
| GPU | 0 % | 0 % except while drawing the panel | Task Manager, GPU engine |
| FPS difference in games | within measurement noise (< 1 %) | n/a | Same scene, 3 runs, on and off |

Measured on an RTX 4050 Laptop with an i7-13700H: 0.02 % average CPU, 39 MB memory, 0.73 MB/hour disk writes.

### Implementation rules

- No `async` chains, LINQ, allocations, WMI or `Process.Start` in the sampling loop. Arrays are allocated up front.
- LHM only enables the hardware types that are needed, and only fast-tier hardware is updated every tick.
- Process priority is `BelowNormal`, the collector thread is `Lowest`, and EcoQoS (Efficiency Mode) is enabled on
  Windows 11.
- When the panel closes, its window is destroyed so no UI tree remains in memory (the working set is not artificially trimmed).
- While a fullscreen app is running, the tray icon refreshes every 10 seconds instead of every 2. Recording continues.

## Risks

| Risk | Impact | Mitigation |
| --- | --- | --- |
| PawnIO not installed | CPU temperature and some motherboard sensors cannot be read | Limited mode. GPU data is still read through driver APIs |
| Anti-cheat software (Vanguard, EAC) | A game might refuse to start | No overlay, no injection |
| Runs with administrator rights | A vulnerability would have a bigger impact | No telemetry, installed under `Program Files`, OS DLLs locked to `System32`, updates require user click + SHA-256 verification |
| LHM pre-release API changes | Build breaks or sensor names change | Versions are pinned centrally in `Directory.Packages.props` |
| Sensors differ between motherboards | False alarms | Baselines are computed from your own history, not from absolute thresholds |
| No code signing | SmartScreen warning | Acceptable for now |

## Roadmap

- CSV and JSON export.
- Optional HWiNFO shared-memory source.
- Weekly one-page HTML health report.
- Windows 11 Mica and English UI (light/dark themes already follow Windows' taskbar theme).
- SATA SSD and HDD health.
