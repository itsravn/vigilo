# Known issues

## CPU peaks while the panel is closed

Budget: a single-core peak below 1 % over a 2 s window (at most 20 ms of CPU time in 2 s). Every other self-test item
passes.

Early measurements (RTX 4050 Laptop, i7-13700H, no PawnIO, `--cputest`):

| Setup | Peak | 95th percentile window | GPU read (largest CPU cost) |
|---|---|---|---|
| Tiered compilation on | 4.7 % (71 ms of the peak was JIT) | 2.33 % | 30.7 ms |
| Tiered compilation off | 3.9 % (no JIT) | 2.32 % | 36.1 ms |
| + `--no-nvml` experiment | 2.3 % | 1.55 % | 14.5 ms |

Cause: LibreHardwareMonitor's NVIDIA path. With NVML it measures PCIe traffic twice per tick (each is a 20 ms sample
according to NVIDIA's documentation), and NVAPI and D3DKMT calls account for the remaining ~14 ms.

Fix: a lightweight `NvmlSource` that reads NVIDIA cards directly through NVML (temperature, GPU/memory load, memory
used/total, graphics/memory clocks, power; no PCIe counters). `nvml.dll` is loaded only from `System32` by full path.
LHM skips NVIDIA hardware; AMD and Intel stay on LHM.

Result with the NVML reader and the NVMe disk reader:

- 0.02 % average CPU, 39 MB memory, 0.73 MB/hour disk writes. The NVIDIA read takes 0.5 ms per tick (was ~39 ms).
- 95 % of the 2 s windows stay at or below 0.78 %. The only window over budget was the first run of the health
  evaluation (one-off JIT cost), which is now moved into the startup warm-up. ReadyToRun in the release package
  removes most of that compile cost as well.

Diagnostics: `--cputest [minutes]` (short CPU test), `--no-nvml` (experiment flag), and the "peak window" and
"sampling parts" lines of the report.

## Disk health: limits

- LHM's storage support is not used because it breaks the budget (70 MB memory and a 9.3 % peak in a short test:
  PCI ID list, background threads, JIT). Instead the standard NVMe health log is read every 10 minutes through
  Windows' own driver (`IOCTL_STORAGE_QUERY_PROPERTY`, protocol-specific query). No extra library.
- Only NVMe drives are monitored. Wear attributes on SATA SSDs and HDDs are vendor specific and not tracked yet.
  HDDs are never queried, so they are never woken up.
- Without administrator rights the disk cannot be opened, and disk health stays off silently.
