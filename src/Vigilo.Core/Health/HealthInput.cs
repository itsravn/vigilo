using Vigilo.Core.Dashboard;
using Vigilo.Core.Sampling;
using Vigilo.Core.Sensors;

namespace Vigilo.Core.Health;

/// <summary>Catalog position (-1 = missing) and id of the sensors the rules use.</summary>
public sealed record HealthSensors(int RamLoad, int CommitLoad, int GpuLoad, string? RamKey, string? CommitKey, string? GpuKey, string GpuName)
{
    /// <summary>Id of the GPU temperature sensor (read from minute history for temperature drift).</summary>
    public string? GpuTempKey { get; init; }

    /// <summary>Catalog position of GPU core clock, temperature and power (throttling heuristic); -1 = missing.</summary>
    public int GpuClock { get; init; } = -1;

    /// <summary>Id of the GPU core clock sensor (the sensor of the throttling event).</summary>
    public string? GpuClockKey { get; init; }

    public int GpuTemp { get; init; } = -1;

    public int GpuPower { get; init; } = -1;

    public static HealthSensors None { get; } = new(-1, -1, -1, null, null, null, "");

    /// <summary>
    /// RAM load: physical memory ("Memory" load, hardware name without "Virtual"). Commit: virtual memory load.
    /// GPU load: the load of the card shown in the panel.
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
/// Input for one evaluation. Series are the 2 s samples of the last ~10 minutes (RingBuffer copy; NaN = unreadable).
/// IdleSeconds: time since the user's last keyboard/mouse input.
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
    /// Minute history of GPU load and temperature (last 35 days). Only filled once a day; while null the drift rule
    /// produces no finding. Streamed from the database (~50k minutes are not collected in memory); iterated once.
    /// </summary>
    public IEnumerable<MinutePoint>? GpuMinutes { get; init; }

    /// <summary>Disk health values read on the slow tier; null if no read happened this round.</summary>
    public IReadOnlyList<DiskSnapshot>? Disks { get; init; }

    /// <summary>Timestamps of the window samples (Unix s); series are aligned with them (same length, or the series is empty).</summary>
    public long[] Times { get; init; } = [];

    /// <summary>GPU core clock (MHz), temperature (°C) and power (W); empty if the sensor is missing.</summary>
    public float[] GpuClock { get; init; } = [];

    public float[] GpuTemp { get; init; } = [];

    public float[] GpuPower { get; init; } = [];

    /// <summary>True when running on laptop battery power (throttling rule is suppressed on battery).</summary>
    public bool OnBattery { get; init; }

    /// <summary>The window the rules look at.</summary>
    public const int WindowSeconds = 600;

    /// <summary>
    /// Copies only the samples within the last <see cref="WindowSeconds"/> from the RingBuffer (stale samples left over
    /// from a pause or sleep are skipped). Evaluation runs every 10 minutes, so allocating here is fine.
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

/// <summary>A health rule. Adds one finding per watched key on every evaluation; adds none if data is insufficient.</summary>
public interface IHealthRule
{
    void Evaluate(HealthInput input, List<HealthFinding> output);
}

/// <summary>Series helpers.</summary>
public static class SeriesMath
{
    /// <summary>Number of readable samples, the share at or above the threshold, and the average.</summary>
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

/// <summary>A minute's average load, minimum load and average temperature.</summary>
public readonly record struct MinutePoint(long Ts, float LoadAvg, float LoadMin, float TempAvg);
