using System.Globalization;
using Vigilo.Core.Dashboard;

namespace Vigilo.Core.Health.Rules;

/// <summary>
/// GPU throttling heuristic (not exact; the driver does not report the reason):
/// - "Normal clock": the 90th percentile of clocks seen at load ≥ 90 %. The highest value is remembered while the app
///   runs, so the comparison still works if the whole window is throttled (reset on restart). Because of this, switching
///   to battery or a quiet power profile is also recorded as throttling; thresholds should be tuned with real data on
///   laptops.
/// - Event: at load ≥ 90 % the clock stays below 85 % of normal for at least 20 s without interruption. NaN, a 0 clock
///   or a gap between samples (pause, sleep) breaks the run.
/// - Likely cause: thermal if temperature ≥ 83 °C; otherwise power limit if average power is at 95 % of the power seen
///   under load (95th percentile, highest remembered); unknown if neither.
/// - Recording only: severity is Info and the notification threshold is Warning, so it is not shown. The event is
///   recorded with its real start and end. It closes on the first round without throttling; the next episode is a new
///   event. If two consecutive rounds both throttle it counts as one episode; a short episode split across two windows
///   (e.g. 12 + 12 s) is not caught.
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

    /// <summary>Normal clock learned so far (MHz); NaN if not yet known.</summary>
    public float NormalClock => _normalClock;

    /// <summary>Power learned under load (W); NaN if not yet known.</summary>
    public float MaxPower => _maxPower;

    /// <summary>Restores previously persisted baselines from the database without lowering already-learned values.</summary>
    public void RestoreBaseline(float normalClock, float maxPower)
    {
        if (normalClock > 0 && (float.IsNaN(_normalClock) || normalClock > _normalClock))
        {
            _normalClock = normalClock;
        }

        if (maxPower > 0 && (float.IsNaN(_maxPower) || maxPower > _maxPower))
        {
            _maxPower = maxPower;
        }
    }

    public void Evaluate(HealthInput input, List<HealthFinding> output)
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(output);
        if (input.OnBattery)
        {
            // Laptops deliberately cap GPU clocks and power on battery; do not learn or report battery downclocking as throttling.
            return;
        }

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
            return; // not enough samples seen under load yet
        }

        long step = Step(times, n);
        float limit = _normalClock * ClockRatio;
        int bestStart = -1, bestEnd = -1, runStart = -1;
        for (int i = 0; i <= n; i++)
        {
            if (i > 0 && i < n && times[i] - times[i - 1] > 2 * step)
            {
                Close(i); // time gap
            }

            // NaN comparisons are false, so an unreadable sample also breaks the run.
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

    /// <summary>Sampling interval: the median of consecutive differences (so gaps do not inflate the average).</summary>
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
                continue; // NaN load is filtered out too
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
        _maxPower = KeepHigher(_maxPower, powers, 0.95); // a single-sample spike is not learned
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
