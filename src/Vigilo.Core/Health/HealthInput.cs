using Vigilo.Core.Dashboard;
using Vigilo.Core.Sampling;
using Vigilo.Core.Sensors;

namespace Vigilo.Core.Health;

/// <summary>Kuralların kullandığı sensörlerin katalogdaki yeri (-1 = yok) ve kimliği.</summary>
public sealed record HealthSensors(int RamLoad, int CommitLoad, int GpuLoad, string? RamKey, string? CommitKey, string? GpuKey, string GpuName)
{
    /// <summary>GPU sıcaklık sensörünün kimliği (sıcaklık kayması için dakikalık geçmişten okunur).</summary>
    public string? GpuTempKey { get; init; }

    /// <summary>GPU çekirdek saati, sıcaklığı ve gücünün katalogdaki yeri (throttling sezgisi); -1 = yok.</summary>
    public int GpuClock { get; init; } = -1;

    /// <summary>GPU çekirdek saati sensörünün kimliği (throttling olayının sensörü).</summary>
    public string? GpuClockKey { get; init; }

    public int GpuTemp { get; init; } = -1;

    public int GpuPower { get; init; } = -1;

    public static HealthSensors None { get; } = new(-1, -1, -1, null, null, null, "");

    /// <summary>
    /// RAM yükü: fiziksel bellek ("Memory" yükü, donanım adında "Virtual" geçmeyen). Taahhüt (commit): sanal bellek
    /// yükü. GPU yükü: panelde gösterilen kartın yükü.
    /// </summary>
    public static HealthSensors Resolve(IReadOnlyList<SensorInfo> sensors, DashboardLayout layout)
    {
        ArgumentNullException.ThrowIfNull(sensors);
        ArgumentNullException.ThrowIfNull(layout);
        int ram = -1, ramFallback = -1, commit = -1;
        for (int i = 0; i < sensors.Count; i++)
        {
            var s = sensors[i];
            if (s.Hardware != HardwareKind.Memory || s.Kind != SensorKind.Load)
            {
                continue;
            }

            bool isVirtual = s.HardwareName.Contains("Virtual", StringComparison.OrdinalIgnoreCase)
                || s.Name.Contains("Virtual", StringComparison.OrdinalIgnoreCase);
            if (isVirtual)
            {
                commit = commit < 0 ? i : commit;
            }
            else if (s.Name == "Memory")
            {
                ram = ram < 0 ? i : ram;
            }
            else
            {
                ramFallback = ramFallback < 0 ? i : ramFallback;
            }
        }

        ram = ram >= 0 ? ram : ramFallback;
        int gpu = layout.GpuLoad;
        int gpuTemp = layout.GpuTemp;
        return new HealthSensors(
            ram,
            commit,
            gpu,
            ram >= 0 ? sensors[ram].Id : null,
            commit >= 0 ? sensors[commit].Id : null,
            gpu >= 0 && gpu < sensors.Count ? sensors[gpu].Id : null,
            gpu >= 0 && gpu < sensors.Count ? sensors[gpu].HardwareName : "")
        {
            GpuTempKey = gpuTemp >= 0 && gpuTemp < sensors.Count ? sensors[gpuTemp].Id : null,
            GpuClock = InRange(layout.GpuClock, sensors.Count),
            GpuClockKey = InRange(layout.GpuClock, sensors.Count) is int c and >= 0 ? sensors[c].Id : null,
            GpuTemp = InRange(gpuTemp, sensors.Count),
            GpuPower = InRange(layout.GpuPower, sensors.Count),
        };
    }

    private static int InRange(int index, int count) => index >= 0 && index < count ? index : -1;
}

/// <summary>
/// Bir değerlendirme anının girdisi. Seriler son ~10 dakikanın 2 sn'lik örnekleridir (RingBuffer kopyası; NaN = okunamadı).
/// IdleSeconds: kullanıcının son klavye/fare girdisinden beri geçen süre.
/// </summary>
public sealed record HealthInput(
    long NowUnix,
    HealthSensors Sensors,
    float[] RamLoad,
    float[] CommitLoad,
    float[] GpuLoad,
    double IdleSeconds,
    bool FullScreen)
{
    /// <summary>
    /// GPU yükü ve sıcaklığının dakikalık geçmişi (son 35 gün). Yalnızca günde bir dolu gelir; null iken kayma kuralı
    /// bulgu üretmez. Veritabanından akış olarak okunur (~50 bin dakika belleğe toplanmaz); bir kez dolaşılır.
    /// </summary>
    public IEnumerable<MinutePoint>? GpuMinutes { get; init; }

    /// <summary>Yavaş kademede okunan disk sağlığı değerleri; bu turda okuma yapılmadıysa null.</summary>
    public IReadOnlyList<DiskSnapshot>? Disks { get; init; }

    /// <summary>Pencere örneklerinin zamanları (Unix sn); seriler bunlarla hizalıdır (uzunluğu eşit veya seri boş).</summary>
    public long[] Times { get; init; } = [];

    /// <summary>GPU çekirdek saati (MHz), sıcaklığı (°C) ve gücü (W); sensör yoksa boş.</summary>
    public float[] GpuClock { get; init; } = [];

    public float[] GpuTemp { get; init; } = [];

    public float[] GpuPower { get; init; } = [];

    /// <summary>Kuralların baktığı pencere.</summary>
    public const int WindowSeconds = 600;

    /// <summary>
    /// RingBuffer'dan yalnızca son <see cref="WindowSeconds"/> içindeki örnekleri kopyalar (duraklatma veya uykudan
    /// kalan eski örnekler alınmaz). Değerlendirme 10 dakikada bir olduğu için bellek ayırması sorun değil.
    /// </summary>
    public static HealthInput From(RingBuffer ring, HealthSensors sensors, long nowUnix, double idleSeconds, bool fullScreen)
    {
        ArgumentNullException.ThrowIfNull(ring);
        ArgumentNullException.ThrowIfNull(sensors);
        int[] indexes = [sensors.RamLoad, sensors.CommitLoad, sensors.GpuLoad, sensors.GpuClock, sensors.GpuTemp, sensors.GpuPower];
        var values = new float[indexes.Length][];
        for (int j = 0; j < values.Length; j++)
        {
            values[j] = indexes[j] >= 0 ? new float[ring.Capacity] : [];
        }

        var times = new long[ring.Capacity];
        int n = ring.CopyHistory(indexes, times, values);
        long from = nowUnix - WindowSeconds;
        int start = 0;
        while (start < n && times[start] < from)
        {
            start++;
        }

        float[] Slice(int j) => indexes[j] >= 0 ? values[j][start..n] : [];
        return new HealthInput(nowUnix, sensors, Slice(0), Slice(1), Slice(2), idleSeconds, fullScreen)
        {
            Times = times[start..n],
            GpuClock = Slice(3),
            GpuTemp = Slice(4),
            GpuPower = Slice(5),
        };
    }
}

/// <summary>Bir sağlık kuralı. Her değerlendirmede izlediği her anahtar için bir bulgu ekler; veri yetersizse hiç eklemez.</summary>
public interface IHealthRule
{
    void Evaluate(HealthInput input, List<HealthFinding> output);
}

/// <summary>Seri yardımcıları.</summary>
public static class SeriesMath
{
    /// <summary>Okunabilen örnek sayısı ve eşiğe eşit/üstü olanların oranı ile ortalama.</summary>
    public static (int Valid, double FractionAtOrAbove, double Average) Above(ReadOnlySpan<float> values, float threshold)
    {
        int valid = 0, above = 0;
        double sum = 0;
        foreach (float v in values)
        {
            if (float.IsNaN(v))
            {
                continue;
            }

            valid++;
            sum += v;
            if (v >= threshold)
            {
                above++;
            }
        }

        return valid == 0 ? (0, 0, double.NaN) : (valid, (double)above / valid, sum / valid);
    }
}

/// <summary>Bir dakikanın yük ortalaması, yük en düşüğü ve sıcaklık ortalaması.</summary>
public readonly record struct MinutePoint(long Ts, float LoadAvg, float LoadMin, float TempAvg);
