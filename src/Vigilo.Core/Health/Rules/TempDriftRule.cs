using System.Globalization;
using Vigilo.Core.Dashboard;

namespace Vigilo.Core.Health.Rules;

/// <summary>
/// GPU sıcaklık kayması: aynı yük kovasında (10'luk; yalnızca %50 ve üzeri) son 7 günün ortalama sıcaklığı,
/// 8–35. günlerin ortalamasından 5 °C'den fazla yüksekse uyarı. Mutlak eşik yok; karşılaştırma kartın kendi geçmişiyle.
/// - Yük geçişindeki dakikalar sayılmaz: dakikanın en düşük yükü de aynı kovada olmalı.
/// - İki tarafta da en az 3 saat veri gerekir; yoksa bulgu yok.
/// - Değer histerezisi: > 5 °C açık, &lt; 3 °C kapalı, arada bulgu üretilmez (durum değişmez).
/// - Veri yetersizse kapalı bulgu üretilir; yoksa açık kalmış bir durum aylarca bayatlar ve yeni kaymayı susturur.
/// - Yükü kova sınırında (ör. 50 civarında) oynayan dakikalar da geçiş sayılıp elenir; bilerek tutucu.
/// Boşta sıcaklık ortam sıcaklığıyla çok oynadığı için düşük yük kovaları bilerek dışarıda.
/// </summary>
public sealed class TempDriftRule : IHealthRule
{
    public const string Key = "temp-drift/gpu";
    public const float OnDelta = 5f;
    public const float OffDelta = 3f;
    public const int MinBucket = 5; // %50–59
    public const int MinMinutes = 180;
    public const int RecentDays = 7;
    public const int ReferenceDays = 35;

    // Değerlendirme günde bir olduğundan ardışık iki tur arası 24 saatten biraz kısa olabilir; pay bırakılır,
    // yoksa kapanma ve yeniden uyarı birer gün kayar.
    public static readonly TimeSpan Cooldown = TimeSpan.FromHours((7 * 24) - 12);
    public static readonly TimeSpan ClearAfter = TimeSpan.FromHours(20);

    /// <summary>Yük yüzdesinin 10'luk kovası (0–9; %100 son kovaya, 90–100'e girer); okunamazsa -1.</summary>
    public static int Bucket(float load) => float.IsNaN(load) ? -1 : Math.Clamp((int)(load / 10f), 0, 9);

    public void Evaluate(HealthInput input, List<HealthFinding> output)
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(output);
        if (input.GpuMinutes is not { } minutes)
        {
            return;
        }

        long recentFrom = input.NowUnix - (RecentDays * 86_400L);
        long referenceFrom = input.NowUnix - (ReferenceDays * 86_400L);
        var recent = new (double Sum, int Count)[10];
        var reference = new (double Sum, int Count)[10];
        foreach (var m in minutes)
        {
            int bucket = Bucket(m.LoadAvg);
            if (bucket < MinBucket || Bucket(m.LoadMin) != bucket || float.IsNaN(m.TempAvg) || m.Ts < referenceFrom || m.Ts >= input.NowUnix)
            {
                continue;
            }

            ref var slot = ref (m.Ts >= recentFrom ? ref recent[bucket] : ref reference[bucket]);
            slot.Sum += m.TempAvg;
            slot.Count++;
        }

        int worst = -1;
        double worstDelta = double.NegativeInfinity, worstRecent = 0, worstReference = 0;
        for (int b = MinBucket; b <= 9; b++)
        {
            if (recent[b].Count < MinMinutes || reference[b].Count < MinMinutes)
            {
                continue;
            }

            double r = recent[b].Sum / recent[b].Count, f = reference[b].Sum / reference[b].Count;
            if (r - f > worstDelta)
            {
                (worst, worstDelta, worstRecent, worstReference) = (b, r - f, r, f);
            }
        }

        string gpu = string.IsNullOrEmpty(input.Sensors.GpuName) ? "Ekran kartı" : input.Sensors.GpuName;
        if (worst < 0)
        {
            output.Add(new HealthFinding(Key, HealthKind.TempDrift, false, HealthSeverity.Warning, input.Sensors.GpuTempKey,
                float.NaN, float.NaN, gpu + ": karşılaştırma için yeterli yük verisi yok.", Cooldown, ClearAfter));
            return;
        }

        bool active = worstDelta > OnDelta;
        if (!active && worstDelta >= OffDelta)
        {
            return; // ara bölge: durum değişmesin
        }

        int upper = worst == 9 ? 100 : (worst * 10) + 9;
        string message = gpu + " %" + Inv(worst * 10) + "–" + Inv(upper) + " yükte son " + Inv(RecentDays) + " günde ortalama "
            + TrFormat.Number(worstRecent, 0) + " °C; önceki " + Inv(ReferenceDays - RecentDays) + " günde "
            + TrFormat.Number(worstReference, 0) + " °C idi (" + (worstDelta >= 0 ? "+" : "") + TrFormat.Number(worstDelta, 1)
            + " °C). Toz, termal macun veya fan sorunu olabilir.";
        output.Add(new HealthFinding(Key, HealthKind.TempDrift, active, HealthSeverity.Warning, input.Sensors.GpuTempKey,
            (float)worstRecent, (float)worstReference, message, Cooldown, ClearAfter));
    }

    private static string Inv(double v) => v.ToString(CultureInfo.InvariantCulture);
}
