using System.Diagnostics;
using System.Globalization;

// PerfProbe: çalışan Vigilo sürecini dışarıdan ölçer ve performans bütçesiyle karşılaştırır.
// Kullanım: dotnet run --project tools/PerfProbe -- [--minutes 5] [--process Vigilo.App] [--panel-open]
// Çıkış kodu: 0 = GEÇTİ, 1 = KALDI, 2 = süreç bulunamadı.

var inv = CultureInfo.InvariantCulture;
double minutes = double.Parse(Arg("--minutes") ?? "5", inv);
string processName = Arg("--process") ?? "Vigilo.App";
bool panelOpen = args.Contains("--panel-open");

// Bütçe (docs/PLAN.md, "Performans bütçesi ve ölçüm").
double budgetAvgCpu = panelOpen ? 2.0 : 0.3;      // tüm makinenin yüzdesi
double budgetPeakCore = panelOpen ? 5.0 : 1.0;    // tek çekirdeğin yüzdesi
double budgetWorkingSetMb = panelOpen ? 120 : 60;

var target = Process.GetProcessesByName(processName).FirstOrDefault();
if (target is null)
{
    Console.Error.WriteLine($"'{processName}' süreci bulunamadı. Önce Vigilo'yu başlatın.");
    return 2;
}

Console.WriteLine($"Ölçülüyor: {processName} (PID {target.Id}), {minutes.ToString("0.#", inv)} dk, panel {(panelOpen ? "açık" : "kapalı")}");

var total = TimeSpan.FromMinutes(minutes);
var interval = TimeSpan.FromSeconds(1);
int cores = Environment.ProcessorCount;

target.Refresh();
var startCpu = target.TotalProcessorTime;
var clock = Stopwatch.StartNew();
var lastCpu = startCpu;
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
        Console.Error.WriteLine("Süreç ölçüm sırasında kapandı.");
        return 1;
    }

    target.Refresh();
    var now = clock.Elapsed;
    var cpu = target.TotalProcessorTime;
    double core = (cpu - lastCpu).TotalMilliseconds / (now - lastTick).TotalMilliseconds * 100.0;
    peakCore = Math.Max(peakCore, core);
    peakWs = Math.Max(peakWs, target.WorkingSet64);
    peakPrivateWs = Math.Max(peakPrivateWs, Native.PrivateWorkingSet(target));
    wsSum += target.WorkingSet64;
    samples++;
    lastCpu = cpu;
    lastTick = now;
}

double avgCpu = (lastCpu - startCpu).TotalMilliseconds / lastTick.TotalMilliseconds / cores * 100.0;
double peakWsMb = peakWs / 1024.0 / 1024.0;
double avgWsMb = samples == 0 ? 0 : wsSum / samples / 1024.0 / 1024.0;

bool ok = true;
Console.WriteLine();
Console.WriteLine("| Metrik | Ölçülen | Bütçe | Sonuç |");
Console.WriteLine("| --- | --- | --- | --- |");
Row("Ortalama CPU (makine %)", avgCpu, budgetAvgCpu, "0.000");
Row("Anlık CPU tepesi (tek çekirdek %)", peakCore, budgetPeakCore, "0.00");
// Bütçe Görev Yöneticisi'nin "Bellek" sütununa (özel çalışma kümesi) göre (karar 15.12.2026).
Row("Bellek tepe, özel çalışma kümesi (MB)", peakPrivateWs / 1024.0 / 1024.0, budgetWorkingSetMb, "0.0");
Console.WriteLine($"| Toplam çalışma kümesi tepe (MB) | {peakWsMb.ToString("0.0", inv)} | — | bilgi |");
Console.WriteLine($"| Toplam çalışma kümesi ortalama (MB) | {avgWsMb.ToString("0.0", inv)} | — | bilgi |");
Console.WriteLine();
Console.WriteLine("Disk yazma ve oyunda FPS farkı bu araçla ölçülmez (bkz. docs/PLAN.md).");
Console.WriteLine(ok ? "KARAR: GEÇTİ" : "KARAR: KALDI");
return ok ? 0 : 1;

void Row(string name, double measured, double budget, string format)
{
    bool pass = measured < budget;
    ok &= pass;
    Console.WriteLine($"| {name} | {measured.ToString(format, inv)} | < {budget.ToString("0.###", inv)} | {(pass ? "geçti" : "KALDI")} |");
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
    [return: System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.Bool)]
    private static partial bool GetProcessMemoryInfo(nint process, ref Counters counters, uint size);

    /// <summary>Özel çalışma kümesi (bayt); okunamazsa 0.</summary>
    public static long PrivateWorkingSet(Process process)
    {
        var c = new Counters { Cb = (uint)System.Runtime.InteropServices.Marshal.SizeOf<Counters>() };
        return GetProcessMemoryInfo(process.Handle, ref c, c.Cb) ? (long)c.PrivateWorkingSetSize : 0;
    }
}
