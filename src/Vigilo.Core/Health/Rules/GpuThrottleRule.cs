using System.Globalization;
using Vigilo.Core.Dashboard;

namespace Vigilo.Core.Health.Rules;

/// <summary>
/// GPU throttling sezgisi (kesin değil; sürücü nedeni bildirmez):
/// - "Normal saat": yük ≥ %90 iken görülen saatlerin 90. yüzdeliği. Uygulama açık kaldıkça en yüksek değer hatırlanır;
///   böylece pencerenin tamamı yavaşlamış olsa da karşılaştırma yapılabilir (yeniden başlatınca sıfırlanır). Bu yüzden
///   pile veya sessiz güç profiline geçmek de yavaşlama olarak kaydedilir; eşikler dizüstünde gerçek veriyle
///   ayarlanmalıdır.
/// - Olay: yük ≥ %90 iken saat normalin %85'inin altında ve bu en az 20 sn kesintisiz sürmüş. NaN, 0 saat veya
///   örnekler arasında boşluk (duraklatma, uyku) koşuyu böler.
/// - Olası neden: sıcaklık ≥ 83 °C ise ısınma; değilse ortalama güç, yük altında görülen gücün (95. yüzdelik, en
///   yükseği hatırlanır) %95'ine dayanmışsa güç sınırı; ikisi de değilse belirsiz.
/// - Yalnızca kayıt içindir: önem Bilgi, bildirim eşiği Uyarı olduğu için gösterilmez. Olay gerçek başlangıç ve bitiş
///   zamanıyla kaydedilir. Yavaşlamasız ilk turda kapanır; bir sonraki bölüm yeni olaydır. Ardışık iki turun ikisinde de
///   yavaşlama varsa tek bölüm sayılır; iki pencerenin sınırına bölünen kısa bir bölüm (ör. 12 + 12 sn) yakalanmaz.
/// </summary>
public sealed class GpuThrottleRule : IHealthRule
{
    public const string Key = "throttling/gpu";
    public const float HighLoad = 90f;
    public const float ClockRatio = 0.85f;
    public const int MinSeconds = 20;
    public const int MinHighLoadSamples = 30;
    public const float ThermalTemp = 83f;
    public const float PowerRatio = 0.95f;

    private float _normalClock = float.NaN;
    private float _maxPower = float.NaN;

    /// <summary>Şu ana kadar öğrenilen normal saat (MHz); henüz yoksa NaN.</summary>
    public float NormalClock => _normalClock;

    /// <summary>Yük altında öğrenilen güç (W); henüz yoksa NaN.</summary>
    public float MaxPower => _maxPower;

    public void Evaluate(HealthInput input, List<HealthFinding> output)
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(output);
        var load = input.GpuLoad;
        var clock = input.GpuClock;
        var times = input.Times;
        int n = Math.Min(load.Length, Math.Min(clock.Length, times.Length));
        if (n == 0)
        {
            return;
        }

        var temp = input.GpuTemp.Length >= n ? input.GpuTemp : null;
        var power = input.GpuPower.Length >= n ? input.GpuPower : null;
        Learn(load, clock, power, n);
        if (float.IsNaN(_normalClock))
        {
            return; // henüz yük altında yeterli örnek görülmedi
        }

        long step = Step(times, n);
        float limit = _normalClock * ClockRatio;
        int bestStart = -1, bestEnd = -1, runStart = -1;
        for (int i = 0; i <= n; i++)
        {
            if (i > 0 && i < n && times[i] - times[i - 1] > 2 * step)
            {
                Close(i); // zaman boşluğu
            }

            // NaN karşılaştırmaları false olduğu için okunamayan örnek de koşuyu böler.
            bool slow = i < n && load[i] >= HighLoad && clock[i] > 0 && clock[i] < limit;
            if (slow)
            {
                runStart = runStart < 0 ? i : runStart;
            }
            else
            {
                Close(i);
            }
        }

        void Close(int i)
        {
            if (runStart >= 0 && (bestStart < 0 || times[i - 1] - times[runStart] > times[bestEnd] - times[bestStart]))
            {
                (bestStart, bestEnd) = (runStart, i - 1);
            }

            runStart = -1;
        }

        string gpu = string.IsNullOrEmpty(input.Sensors.GpuName) ? "Ekran kartı" : input.Sensors.GpuName;
        long seconds = bestStart < 0 ? 0 : times[bestEnd] - times[bestStart] + step;
        if (seconds < MinSeconds)
        {
            output.Add(new HealthFinding(Key, HealthKind.Throttling, false, HealthSeverity.Info, input.Sensors.GpuClockKey,
                float.NaN, _normalClock, gpu + ": yük altında yavaşlama yok.", TimeSpan.Zero, TimeSpan.Zero));
            return;
        }

        float minClock = float.PositiveInfinity, maxTemp = float.NaN;
        double powerSum = 0;
        int powerCount = 0;
        for (int i = bestStart; i <= bestEnd; i++)
        {
            minClock = Math.Min(minClock, clock[i]);
            if (temp is not null && !float.IsNaN(temp[i]))
            {
                maxTemp = float.IsNaN(maxTemp) ? temp[i] : Math.Max(maxTemp, temp[i]);
            }

            if (power is not null && !float.IsNaN(power[i]))
            {
                powerSum += power[i];
                powerCount++;
            }
        }

        string cause;
        if (maxTemp >= ThermalTemp)
        {
            cause = "olası neden ısınma (" + TrFormat.Number(maxTemp, 0) + " °C)";
        }
        else if (powerCount > 0 && powerSum / powerCount >= _maxPower * PowerRatio)
        {
            cause = "olası neden güç sınırı (" + TrFormat.Number(powerSum / powerCount, 0) + " W)";
        }
        else
        {
            cause = "nedeni belirsiz";
        }

        string message = gpu + " yük altında " + seconds.ToString(CultureInfo.InvariantCulture) + " sn boyunca saatini "
            + TrFormat.Number(minClock, 0) + " MHz'e düşürdü (normali " + TrFormat.Number(_normalClock, 0) + " MHz); "
            + cause + ".";
        output.Add(new HealthFinding(Key, HealthKind.Throttling, true, HealthSeverity.Info, input.Sensors.GpuClockKey,
            minClock, _normalClock, message, TimeSpan.Zero, TimeSpan.Zero)
        {
            StartTs = times[bestStart],
            EndTs = times[bestEnd] + step,
        });
    }

    /// <summary>Örnekleme aralığı: ardışık farkların medyanı (boşluklar ortalamayı şişirmesin diye).</summary>
    private static long Step(long[] times, int n)
    {
        if (n < 2)
        {
            return 0;
        }

        var diffs = new long[n - 1];
        for (int i = 1; i < n; i++)
        {
            diffs[i - 1] = times[i] - times[i - 1];
        }

        Array.Sort(diffs);
        return diffs[diffs.Length / 2];
    }

    private void Learn(float[] load, float[] clock, float[]? power, int n)
    {
        var clocks = new List<float>(n);
        var powers = new List<float>(n);
        for (int i = 0; i < n; i++)
        {
            if (!(load[i] >= HighLoad))
            {
                continue; // NaN yük de elenir
            }

            if (clock[i] > 0)
            {
                clocks.Add(clock[i]);
            }

            if (power is not null && power[i] > 0)
            {
                powers.Add(power[i]);
            }
        }

        _normalClock = KeepHigher(_normalClock, clocks, 0.9);
        _maxPower = KeepHigher(_maxPower, powers, 0.95); // tek örneklik sıçrama öğrenilmez
    }

    private static float KeepHigher(float current, List<float> values, double quantile)
    {
        if (values.Count < MinHighLoadSamples)
        {
            return current;
        }

        values.Sort();
        float q = values[(int)((values.Count - 1) * quantile)];
        return q <= current ? current : q;
    }
}
