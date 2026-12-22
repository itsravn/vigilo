using System.Diagnostics;
using System.Globalization;

// PerfProbe: measures the running Vigilo process from outside and compares it with the performance budget.
// Usage: dotnet run --project tools/PerfProbe -- [--minutes 5] [--process Vigilo.App] [--panel-open]
// Exit code: 0 = PASS, 1 = FAIL, 2 = process not found.

var inv = CultureInfo.InvariantCulture;
double minutes = double.Parse(Arg("--minutes") ?? "5", inv);
string processName = Arg("--process") ?? "Vigilo.App";
bool panelOpen = args.Contains("--panel-open");

// Budget (docs/ARCHITECTURE.md, "Performance budget").
double budgetAvgCpu = panelOpen ? 2.0 : 0.3;      // percentage of the whole machine
double budgetPeakCore = panelOpen ? 5.0 : 1.0;    // percentage of a single core
double budgetWorkingSetMb = panelOpen ? 120 : 60;

var target = Process.GetProcessesByName(processName).FirstOrDefault();
if (target is null)
{
    Console.Error.WriteLine($"'{processName}' process not found. Start Vigilo first.");
    return 2;
}

Console.WriteLine($"Measuring: {processName} (PID {target.Id}), {minutes.ToString("0.#", inv)} min, panel {(panelOpen ? "open" : "closed")}");

var total = TimeSpan.FromMinutes(minutes);
var interval = TimeSpan.FromSeconds(2);
int cores = Environment.ProcessorCount;
double cyclesPerMs = Native.CalibrateCyclesPerMs();

target.Refresh();
var startCpu = target.TotalProcessorTime;
var clock = Stopwatch.StartNew();
var lastCpu = startCpu;
long lastCycles = Native.ProcessCycles(target);
var lastTick = clock.Elapsed;
double peakCore = 0;
long peakWs = 0;
long peakPrivateWs = 0;
double wsSum = 0;
int samples = 0;

while (clock.Elapsed < total)
{
    Thread.Sleep(interval);
    if (target.HasExited)
    {
        Console.Error.WriteLine("The process exited during the measurement.");
        return 1;
    }

    target.Refresh();
    var now = clock.Elapsed;
    var cpu = target.TotalProcessorTime;
    long cycles = Native.ProcessCycles(target);
    double windowMs = (now - lastTick).TotalMilliseconds;
    // Process CPU time (GetProcessTimes) moves in 15.6 ms timer steps; QueryProcessCycleTime avoids that quantization.
    double cpuMs = cyclesPerMs > 0 && cycles > 0 && lastCycles > 0 && cycles >= lastCycles
        ? (cycles - lastCycles) / cyclesPerMs
        : (cpu - lastCpu).TotalMilliseconds;
    double core = cpuMs / windowMs * 100.0;
    peakCore = Math.Max(peakCore, core);
    peakWs = Math.Max(peakWs, target.WorkingSet64);
    peakPrivateWs = Math.Max(peakPrivateWs, Native.PrivateWorkingSet(target));
    wsSum += target.WorkingSet64;
    samples++;
    lastCpu = cpu;
    lastCycles = cycles;
    lastTick = now;
}

double avgCpu = (lastCpu - startCpu).TotalMilliseconds / lastTick.TotalMilliseconds / cores * 100.0;
double peakWsMb = peakWs / 1024.0 / 1024.0;
double avgWsMb = samples == 0 ? 0 : wsSum / samples / 1024.0 / 1024.0;

bool ok = true;
Console.WriteLine();
Console.WriteLine("| Metric | Measured | Budget | Result |");
Console.WriteLine("| --- | --- | --- | --- |");
Row("Average CPU (machine %)", avgCpu, budgetAvgCpu, "0.000");
Row("CPU peak (single core %)", peakCore, budgetPeakCore, "0.00");
// The budget is based on Task Manager's "Memory" column (private working set).
Row("Memory peak, private working set (MB)", peakPrivateWs / 1024.0 / 1024.0, budgetWorkingSetMb, "0.0");
Console.WriteLine($"| Total working set peak (MB) | {peakWsMb.ToString("0.0", inv)} | — | info |");
Console.WriteLine($"| Total working set average (MB) | {avgWsMb.ToString("0.0", inv)} | — | info |");
Console.WriteLine();
Console.WriteLine("Disk writes and in-game FPS difference are not measured by this tool (see docs/ARCHITECTURE.md).");
Console.WriteLine(ok ? "VERDICT: PASS" : "VERDICT: FAIL");
return ok ? 0 : 1;

void Row(string name, double measured, double budget, string format)
{
    bool pass = measured < budget;
    ok &= pass;
    Console.WriteLine($"| {name} | {measured.ToString(format, inv)} | < {budget.ToString("0.###", inv)} | {(pass ? "pass" : "FAIL")} |");
}

string? Arg(string name)
{
    int i = Array.IndexOf(args, name);
    return i >= 0 && i + 1 < args.Length ? args[i + 1] : null;
}

internal static partial class Native
{
    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    private struct Counters
    {
        public uint Cb;
        public uint PageFaultCount;
        public nuint PeakWorkingSetSize;
        public nuint WorkingSetSize;
        public nuint QuotaPeakPagedPoolUsage;
        public nuint QuotaPagedPoolUsage;
        public nuint QuotaPeakNonPagedPoolUsage;
        public nuint QuotaNonPagedPoolUsage;
        public nuint PagefileUsage;
        public nuint PeakPagefileUsage;
        public nuint PrivateUsage;
        public nuint PrivateWorkingSetSize;
        public ulong SharedCommitUsage;
    }

    [System.Runtime.InteropServices.LibraryImport("psapi.dll", SetLastError = true)]
    [System.Runtime.InteropServices.DefaultDllImportSearchPaths(System.Runtime.InteropServices.DllImportSearchPath.System32)]
    [return: System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.Bool)]
    private static partial bool GetProcessMemoryInfo(nint process, ref Counters counters, uint size);

    [System.Runtime.InteropServices.LibraryImport("kernel32.dll")]
    [System.Runtime.InteropServices.DefaultDllImportSearchPaths(System.Runtime.InteropServices.DllImportSearchPath.System32)]
    [return: System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.Bool)]
    private static partial bool QueryProcessCycleTime(nint process, out ulong cycles);

    [System.Runtime.InteropServices.LibraryImport("kernel32.dll")]
    [System.Runtime.InteropServices.DefaultDllImportSearchPaths(System.Runtime.InteropServices.DllImportSearchPath.System32)]
    [return: System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.Bool)]
    private static partial bool QueryThreadCycleTime(nint thread, out ulong cycles);

    [System.Runtime.InteropServices.LibraryImport("kernel32.dll")]
    [System.Runtime.InteropServices.DefaultDllImportSearchPaths(System.Runtime.InteropServices.DllImportSearchPath.System32)]
    private static partial nint GetCurrentThread();

    /// <summary>Private working set (bytes); 0 if unreadable.</summary>
    public static long PrivateWorkingSet(Process process)
    {
        var c = new Counters { Cb = (uint)System.Runtime.InteropServices.Marshal.SizeOf<Counters>() };
        return GetProcessMemoryInfo(process.Handle, ref c, c.Cb) ? (long)c.PrivateWorkingSetSize : 0;
    }

    public static long ProcessCycles(Process process) =>
        OperatingSystem.IsWindows() && QueryProcessCycleTime(process.Handle, out ulong cycles) ? (long)cycles : 0;

    public static double CalibrateCyclesPerMs(int rounds = 5, double spinMs = 10)
    {
        if (!OperatingSystem.IsWindows())
        {
            return 0;
        }

        double best = 0;
        for (int i = 0; i < rounds; i++)
        {
            if (!QueryThreadCycleTime(GetCurrentThread(), out ulong c0))
            {
                return 0;
            }

            long t0 = Stopwatch.GetTimestamp();
            double elapsed;
            do
            {
                elapsed = Stopwatch.GetElapsedTime(t0).TotalMilliseconds;
            }
            while (elapsed < spinMs);

            if (!QueryThreadCycleTime(GetCurrentThread(), out ulong c1))
            {
                return 0;
            }

            best = Math.Max(best, (c1 - c0) / elapsed);
        }

        return best;
    }
}
