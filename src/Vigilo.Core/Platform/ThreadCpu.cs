using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Vigilo.Core.Platform;

/// <summary>
/// Geçerli iş parçacığının harcadığı işlemci döngüsü (QueryThreadCycleTime). Duvar saatinden farklı olarak
/// beklemeyi ve başka iş parçacıklarının araya girmesini saymaz; CPU bütçesinin hangi parçaya gittiğini gösterir.
/// Bellek ayırmaz; örnekleme döngüsünde kullanılabilir. Windows dışında 0 döner.
/// </summary>
public static partial class ThreadCpu
{
    public static long Cycles() =>
        OperatingSystem.IsWindows() && QueryThreadCycleTime(GetCurrentThread(), out ulong cycles) ? (long)cycles : 0;

    /// <summary>
    /// Tüm süreç iş parçacıklarının döngüsü (QueryProcessCycleTime). Süreç CPU zamanı (GetProcessTimes) Windows'ta
    /// saat kesmesi adımlarıyla (15,6 ms) sayılır; 2 sn'lik pencerede bu, %0,78'lik basamaklar demektir. Döngü sayacı
    /// bu basamaklanmadan etkilenmez. Desteklenmiyorsa 0.
    /// </summary>
    public static long ProcessCycles() =>
        OperatingSystem.IsWindows() && QueryProcessCycleTime(GetCurrentProcess(), out ulong cycles) ? (long)cycles : 0;

    /// <summary>
    /// Milisaniye başına döngü (yaklaşık). Kısa bir meşgul bekleme ile ölçülür; araya girilen denemeler oranı
    /// düşürdüğü için en yüksek oran alınır. Desteklenmiyorsa 0. Yalnızca öz test başında çağrılır (~50 ms CPU).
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
    /// Bir ölçüm penceresinin CPU süresi: iki döngü okuması ve oran varsa döngüden, yoksa süreç CPU zamanından
    /// (<paramref name="fallbackMs"/>; 15,6 ms adımlı).
    /// </summary>
    public static double WindowMs(long cycles, long lastCycles, double cyclesPerMs, double fallbackMs) =>
        cyclesPerMs > 0 && cycles > 0 && lastCycles > 0 && cycles >= lastCycles
            ? (cycles - lastCycles) / cyclesPerMs
            : fallbackMs;

    /// <summary>Döngüyü milisaniyeye çevirir; oran bilinmiyorsa NaN.</summary>
    public static double ToMs(long cycles, double cyclesPerMs) => cyclesPerMs > 0 ? cycles / cyclesPerMs : double.NaN;

    /// <summary>Bir en büyük değeri, okuyan başka iş parçacığıyla yarışmadan günceller (yalnızca tanı).</summary>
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
