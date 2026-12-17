using System.Globalization;
using Vigilo.Core.Dashboard;

namespace Vigilo.Core.Health.Rules;

/// <summary>
/// Disk sağlığı (yavaş kademe, 10 dk'da bir okunan değerlerle). Eşikler belli bir PC'ye göre değil: diskin kendi
/// bildirdiği değerler önceliklidir, sabitler yalnızca yedek.
/// - Aşınma: üreticinin ömür tüketimi tahmini %70, %90 ve %100'ü geçince uyarı (100'de kritik). Yalnızca geçilen en
///   yüksek eşik açılır; aynı anda birden çok bildirim çıkmaz, daha düşük eşiklerin durumu değişmez.
/// - Yedek alan: diskin bildirdiği kritik eşiğin altına inince kritik. Eşik bildirilmiyorsa (veya 0 geliyorsa: LHM
///   okuyamadığı değeri 0 verir, ör. USB köprüleri) kontrol yapılmaz; yanlış kritik alarm vermektense susar.
/// - Sıcaklık: art arda 3 okumada (≈ 20 dk) eşik ve üstündeyse uyarı; eşiğin 5 °C altına inince kapanır, arası durum
///   değiştirmez. Eşik diskin kendi uyarı sıcaklığıdır (NVMe); yoksa SSD için 70 °C, HDD için 55 °C. Okumalar arasında
///   15 dk'dan uzun boşluk (uyku, duraklatma) sayacı sıfırlar. 0 ve 120 °C üstü anlamsız sayılır.
/// Diskler LHM sürücü numarasıyla anahtarlanır; disk eklenip çıkarılınca numara kayabilir (seri no sensör olarak gelmez).
/// </summary>
public sealed class DiskHealthRule : IHealthRule
{
    public static readonly int[] WearLevels = [70, 90, 100];
    public const float SsdHotTemp = 70f;
    public const float HddHotTemp = 55f;
    public const float CoolMargin = 5f;
    public const float MaxSaneTemp = 120f;
    public const int HotReadings = 3;
    public const long MaxGapSeconds = 15 * 60;

    private static readonly TimeSpan WearCooldown = TimeSpan.FromDays(30);
    private static readonly TimeSpan SpareCooldown = TimeSpan.FromDays(7);
    private static readonly TimeSpan TempCooldown = TimeSpan.FromHours(24);
    private static readonly TimeSpan TempClearAfter = TimeSpan.FromMinutes(30);

    private readonly Dictionary<string, (int Count, long LastTs)> _hot = new(StringComparer.Ordinal);

    public void Evaluate(HealthInput input, List<HealthFinding> output)
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(output);
        if (input.Disks is not { } disks)
        {
            return;
        }

        foreach (var d in disks)
        {
            string name = Label(d);
            Wear(d, name, output);
            Spare(d, name, output);
            Temperature(d, name, input.NowUnix, output);
        }
    }

    /// <summary>"Model (disk N)": aynı modelden iki disk ayırt edilsin diye sürücü numarası eklenir.</summary>
    private static string Label(DiskSnapshot d)
    {
        string model = string.IsNullOrEmpty(d.Name) ? "Disk" : d.Name;
        int slash = d.Key.LastIndexOf('/');
        return slash >= 0 && slash < d.Key.Length - 1 ? model + " (disk " + d.Key[(slash + 1)..] + ")" : model;
    }

    private static void Wear(DiskSnapshot d, string name, List<HealthFinding> output)
    {
        float used = d.PercentageUsed;
        if (float.IsNaN(used) || used < 0 || used > 255)
        {
            return;
        }

        int crossed = -1;
        for (int i = 0; i < WearLevels.Length; i++)
        {
            if (used >= WearLevels[i])
            {
                crossed = i;
            }
        }

        for (int i = Math.Max(0, crossed); i < WearLevels.Length; i++)
        {
            int level = WearLevels[i];
            var severity = level >= 100 ? HealthSeverity.Critical : HealthSeverity.Warning;
            string advice = level >= 100
                ? "Üreticinin öngördüğü ömrü doldu; verilerini yedekle ve değiştirmeyi planla."
                : "Henüz sorun yok ama verilerini yedeklemeyi ve ileride değiştirmeyi planla.";
            string message = name + " ömrünün %" + Inv(Math.Round(used)) + " kadarını kullandı. " + advice;
            output.Add(new HealthFinding("disk-wear" + d.Key + "/" + Inv(level), HealthKind.DiskHealth, i == crossed,
                severity, null, used, level, message, WearCooldown, TimeSpan.Zero));
        }
    }

    private static void Spare(DiskSnapshot d, string name, List<HealthFinding> output)
    {
        float spare = d.AvailableSpare, threshold = d.SpareThreshold;
        if (float.IsNaN(spare) || spare is < 0 or > 100 || threshold is not (> 0 and <= 100))
        {
            return;
        }

        bool active = spare < threshold;
        string message = name + " yedek alanı %" + Inv(Math.Round(spare)) + " (üreticinin kritik eşiği %"
            + Inv(Math.Round(threshold)) + "). Disk bozulmaya yakın olabilir; verilerini hemen yedekle.";
        output.Add(new HealthFinding("disk-spare" + d.Key, HealthKind.DiskHealth, active, HealthSeverity.Critical, null,
            spare, threshold, message, SpareCooldown, TimeSpan.Zero));
    }

    private void Temperature(DiskSnapshot d, string name, long now, List<HealthFinding> output)
    {
        float t = d.Temperature;
        if (float.IsNaN(t) || t <= 0 || t > MaxSaneTemp)
        {
            _hot.Remove(d.Key);
            return;
        }

        float hot = HotTemp(d);
        var prev = _hot.GetValueOrDefault(d.Key);
        bool continuous = prev.LastTs > 0 && now - prev.LastTs <= MaxGapSeconds;
        int count = t >= hot ? (continuous ? prev.Count : 0) + 1 : 0;
        _hot[d.Key] = (count, now);
        string key = "disk-temp" + d.Key;
        if (count >= HotReadings)
        {
            string message = name + " son " + Inv(HotReadings) + " ölçümde (yaklaşık " + Inv((HotReadings - 1) * 10)
                + " dk) " + TrFormat.Number(t, 0) + " °C; uyarı sınırı " + TrFormat.Number(hot, 0)
                + " °C. Uzun süre böyle kalması ömrünü kısaltır; hava akışını veya soğutucuyu kontrol et.";
            output.Add(new HealthFinding(key, HealthKind.DiskHealth, true, HealthSeverity.Warning, null, t, hot, message,
                TempCooldown, TempClearAfter));
        }
        else if (t < hot - CoolMargin)
        {
            output.Add(new HealthFinding(key, HealthKind.DiskHealth, false, HealthSeverity.Warning, null, t, hot,
                name + " sıcaklığı normal.", TempCooldown, TempClearAfter));
        }
    }

    /// <summary>Diskin kendi uyarı sıcaklığı (makul aralıktaysa); yoksa tür için yedek sabit.</summary>
    public static float HotTemp(DiskSnapshot d) =>
        d.WarningTemperature is >= 40 and <= 100 ? d.WarningTemperature : d.IsHdd ? HddHotTemp : SsdHotTemp;

    private static string Inv(double v) => v.ToString(CultureInfo.InvariantCulture);
}
