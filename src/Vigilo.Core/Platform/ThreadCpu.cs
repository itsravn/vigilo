using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Vigilo.Core.Platform;

/// <summary>
/// Processor cycles spent by the current thread (QueryThreadCycleTime). Unlike wall-clock time it does not count
/// waiting or other threads cutting in; it shows which part the CPU budget goes to.
/// Does not allocate; safe to use in the sampling loop. Returns 0 outside Windows.
/// </summary>
public static partial class ThreadCpu
{
    public static long Cycles() =>
        OperatingSystem.IsWindows() && QueryThreadCycleTime(GetCurrentThread(), out ulong cycles) ? (long)cycles : 0;

    /// <summary>
    /// Cycles of all process threads (QueryProcessCycleTime). Process CPU time (GetProcessTimes) on Windows is counted in
    /// clock-interrupt steps (15.6 ms); in a 2 s window that means 0.78 % steps. The cycle counter is not affected by this
    /// quantization. 0 if unsupported.
    /// </summary>
    public static long ProcessCycles() =>
        OperatingSystem.IsWindows() && QueryProcessCycleTime(GetCurrentProcess(), out ulong cycles) ? (long)cycles : 0;

    /// <summary>
    /// Cycles per millisecond (approximate). Measured with a short busy wait; interrupted attempts lower the ratio, so the
    /// highest ratio is taken. 0 if unsupported. Only called at the start of the self-test (~50 ms CPU).
    /// </summary>
    public static double CalibrateCyclesPerMs(int rounds = 5, double spinMs = 10)
    {
        double best = 0;
        for (int i = 0; i < rounds; i++)
        {
            long c0 = Cycles();
            long t0 = Stopwatch.GetTimestamp();
            double elapsed;
            do
            {
                elapsed = Stopwatch.GetElapsedTime(t0).TotalMilliseconds;
            }
            while (elapsed < spinMs);

            long c1 = Cycles();
            best = Math.Max(best, (c1 - c0) / elapsed);
        }

        return best;
    }

    /// <summary>
    /// CPU time of a measurement window: from cycles if two cycle readings and the ratio are available, otherwise from
    /// process CPU time (<paramref name="fallbackMs"/>; 15.6 ms steps).
    /// </summary>
    public static double WindowMs(long cycles, long lastCycles, double cyclesPerMs, double fallbackMs) =>
        cyclesPerMs > 0 && cycles > 0 && lastCycles > 0 && cycles >= lastCycles
            ? (cycles - lastCycles) / cyclesPerMs
            : fallbackMs;

    /// <summary>Converts cycles to milliseconds; NaN if the ratio is unknown.</summary>
    public static double ToMs(long cycles, double cyclesPerMs) => cyclesPerMs > 0 ? cycles / cyclesPerMs : double.NaN;

    /// <summary>Updates a maximum without racing another reading thread (diagnostics only).</summary>
    public static void RecordMax(ref long max, long value)
    {
        if (value > Volatile.Read(ref max))
        {
            Volatile.Write(ref max, value);
        }
    }

    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool QueryThreadCycleTime(nint thread, out ulong cycles);

    [LibraryImport("kernel32.dll")]
    private static partial nint GetCurrentThread();

    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool QueryProcessCycleTime(nint process, out ulong cycles);

    [LibraryImport("kernel32.dll")]
    private static partial nint GetCurrentProcess();
}
