using System.Diagnostics;
using Vigilo.Core.Platform;
using Vigilo.Core.SelfTest;

namespace Vigilo.App.SelfTest;

/// <summary>
/// Measures Vigilo's own CPU, memory, disk and GDI usage during one self-test phase.
/// Sampling happens every 2 s on a separate low-priority thread; its cost is included in the results
/// (so the report may make Vigilo look slightly worse than it is, never better).
/// </summary>
internal sealed class PhaseRecorder(Func<bool> isPaused, Func<long> flushes, Func<long> maintenances) : IDisposable
{
    private static readonly TimeSpan Interval = TimeSpan.FromSeconds(2);

    private readonly ManualResetEventSlim _stop = new(false);
    private Thread? _thread;
    private TimeSpan _startCpu;
    private long _startStamp;
    private ulong? _startWritten;
    private volatile bool _interrupted;
    private int _startGdi;
    private double _peakCore;
    private double _wsSum;
    private double _peakWs;
    private double _peakPrivateWs;
    private int _samples;
    private int _fullScreenSamples;
    private readonly List<double> _windows = [];
    private PeakWindow? _peak;

    public void Start()
    {
        if (s_cyclesPerMs <= 0)
        {
            // Before measuring starts: keep the ~50 ms calibration out of the first window and the average.
            s_cyclesPerMs = ThreadCpu.CalibrateCyclesPerMs();
        }

        _stop.Reset();
        _startCpu = Environment.CpuUsage.TotalTime;
        _startStamp = Stopwatch.GetTimestamp();
        _startWritten = NativeMethods.WrittenBytes();
        _startGdi = NativeMethods.GdiObjects();
        _peakCore = 0;
        _wsSum = 0;
        _peakWs = 0;
        _peakPrivateWs = double.NaN;
        _samples = 0;
        _fullScreenSamples = 0;
        _windows.Clear();
        _peak = null;
        _interrupted = isPaused();
        _thread = new Thread(Loop) { Name = "Vigilo.SelfTest", IsBackground = true, Priority = ThreadPriority.BelowNormal };
        _thread.Start();
    }

    /// <summary>An event that invalidates the phase, such as the panel closing early.</summary>
    public void MarkInterrupted() => _interrupted = true;

    /// <summary>Ends the phase. fullScreenMinutes: how long a fullscreen app was open during the phase.</summary>
    /// <param name="peakBudgetPercent">Single-core peak budget; windows above it are counted.</param>
    public PhaseMeasurement Stop(out double fullScreenMinutes, double peakBudgetPercent)
    {
        _stop.Set();
        _thread?.Join();
        _thread = null;

        double elapsedMs = Stopwatch.GetElapsedTime(_startStamp).TotalMilliseconds;
        double cpuMs = (Environment.CpuUsage.TotalTime - _startCpu).TotalMilliseconds;
        double hours = elapsedMs / 3_600_000.0;
        ulong? endWritten = NativeMethods.WrittenBytes();
        double writtenMb = _startWritten is { } w0 && endWritten is { } w1 && w1 >= w0 ? (w1 - w0) / 1024.0 / 1024.0 : double.NaN;
        long privateBytes;
        using (var self = Process.GetCurrentProcess())
        {
            privateBytes = self.PrivateMemorySize64;
        }

        fullScreenMinutes = _fullScreenSamples * Interval.TotalMinutes;
        return new PhaseMeasurement(
            Minutes: elapsedMs / 60_000.0,
            AverageCpuPercent: elapsedMs <= 0 ? double.NaN : cpuMs / elapsedMs / Environment.ProcessorCount * 100.0,
            PeakCorePercent: _samples == 0 ? double.NaN : _peakCore,
            AverageWorkingSetMb: _samples == 0 ? double.NaN : _wsSum / _samples,
            PeakWorkingSetMb: _samples == 0 ? double.NaN : _peakWs,
            PrivateMb: privateBytes / 1024.0 / 1024.0,
            DiskWriteMbPerHour: hours <= 0 ? double.NaN : writtenMb / hours,
            GdiStart: _startGdi,
            GdiEnd: NativeMethods.GdiObjects(),
            Interrupted: _interrupted || isPaused(),
            PeakPrivateWorkingSetMb: _peakPrivateWs,
            ManagedHeapMb: GC.GetGCMemoryInfo().HeapSizeBytes / 1024.0 / 1024.0)
        {
            Peak = _peak,
            Percentile95CorePercent = Percentile95(_windows),
            WindowsOverPeakBudget = _windows.Count(w => w >= peakBudgetPercent),
            Windows = _windows.Count,
        };
    }

    private static double Percentile95(List<double> windows)
    {
        if (windows.Count == 0)
        {
            return double.NaN;
        }

        var sorted = windows.ToArray();
        Array.Sort(sorted);
        return sorted[Math.Min(sorted.Length - 1, (int)Math.Ceiling(sorted.Length * 0.95) - 1)];
    }

    /// <summary>Ratio for converting process cycles to milliseconds; computed once before the first measurement (~50 ms).</summary>
    private static double s_cyclesPerMs;

    private void Loop()
    {
        long lastCycles = ThreadCpu.ProcessCycles();
        var lastCpu = Environment.CpuUsage.TotalTime;
        long lastStamp = Stopwatch.GetTimestamp();
        var lastJit = System.Runtime.JitInfo.GetCompilationTime(currentThread: false);
        int lastGc = GcCount();
        long lastFlushes = flushes(), lastMaintenances = maintenances();
        while (!_stop.Wait(Interval))
        {
            var cpu = Environment.CpuUsage.TotalTime;
            long cycles = ThreadCpu.ProcessCycles();
            long stamp = Stopwatch.GetTimestamp();
            double ms = Stopwatch.GetElapsedTime(lastStamp, stamp).TotalMilliseconds;
            var jit = System.Runtime.JitInfo.GetCompilationTime(currentThread: false);
            int gc = GcCount();
            long f = flushes(), m = maintenances();
            if (ms > 0)
            {
                // Process CPU time is counted in 15.6 ms steps: when two steps landed in one window, ~10 ms of real work showed up
                // as 1.56 %. The cycle counter is not affected by this quantization.
                double cpuMs = ThreadCpu.WindowMs(cycles, lastCycles, s_cyclesPerMs, (cpu - lastCpu).TotalMilliseconds);
                double percent = cpuMs / ms * 100.0;
                _windows.Add(percent);
                if (percent > _peakCore || _peak is null)
                {
                    _peakCore = Math.Max(_peakCore, percent);
                    _peak = new PeakWindow(
                        cpuMs,
                        (jit - lastJit).TotalMilliseconds,
                        gc - lastGc,
                        (int)Math.Max(0, f - lastFlushes),
                        (int)Math.Max(0, m - lastMaintenances));
                }
            }

            lastJit = jit;
            lastGc = gc;
            lastFlushes = f;
            lastMaintenances = m;

            double ws = Environment.WorkingSet / 1024.0 / 1024.0;
            _wsSum += ws;
            _peakWs = Math.Max(_peakWs, ws);
            double privateWs = NativeMethods.PrivateWorkingSetMb();
            if (!double.IsNaN(privateWs))
            {
                _peakPrivateWs = double.IsNaN(_peakPrivateWs) ? privateWs : Math.Max(_peakPrivateWs, privateWs);
            }

            _samples++;
            if (isPaused())
            {
                _interrupted = true;
            }

            if (NativeMethods.IsFullScreenAppRunning())
            {
                _fullScreenSamples++;
            }

            lastCpu = cpu;
            lastCycles = cycles;
            lastStamp = stamp;
        }
    }

    private static int GcCount() => GC.CollectionCount(0) + GC.CollectionCount(1) + GC.CollectionCount(2);

    public void Dispose()
    {
        _stop.Set();
        _thread?.Join();
        _stop.Dispose();
    }
}
