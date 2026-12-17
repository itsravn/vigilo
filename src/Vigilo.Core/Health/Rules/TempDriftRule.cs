using System.Globalization;
using Vigilo.Core.Dashboard;

namespace Vigilo.Core.Health.Rules;

/// <summary>
/// GPU temperature drift: warns if, within the same load bucket (buckets of 10; only 50 % and above), the average
/// temperature of the last 7 days is more than 5 °C higher than the average of days 8–35. No absolute threshold; the
/// card is compared with its own history.
/// - Minutes in a load transition do not count: the minute's lowest load must be in the same bucket too.
/// - Needs at least 3 hours of data on both sides; otherwise no finding.
/// - Value hysteresis: > 5 °C on, &lt; 3 °C off, no finding in between (state unchanged).
/// - With insufficient data an "off" finding is produced; otherwise a stale "on" state would linger for months and mute new drift.
/// - Minutes whose load wobbles around a bucket edge (e.g. around 50) also count as transitions and are dropped; deliberately conservative.
/// Idle temperature swings a lot with room temperature, so low load buckets are deliberately excluded.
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

    // Evaluation runs once a day, so two consecutive rounds can be slightly less than 24 hours apart; some slack is left,
    // otherwise clearing and re-warning would each slip by a day.
    public static readonly TimeSpan Cooldown = TimeSpan.FromHours((7 * 24) - 12);
    public static readonly TimeSpan ClearAfter = TimeSpan.FromHours(20);

    /// <summary>Bucket of 10 for the load percentage (0–9; 100 % falls into the last bucket, 90–100); -1 if unreadable.</summary>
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
            return; // middle zone: keep the state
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
