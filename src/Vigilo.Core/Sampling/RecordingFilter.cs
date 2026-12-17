using Vigilo.Core.Sensors;

namespace Vigilo.Core.Sampling;

/// <summary>
/// Decides which sensors are recorded to disk. Because of the disk budget (&lt; 2 MB/hour), per-core/per-thread
/// sensors are not recorded; they live only in the in-memory RingBuffer.
/// </summary>
public static class RecordingFilter
{
    private static readonly string[] PerCorePrefixes =
    [
        "Core #", "CPU Core #", "P-Core #", "E-Core #", "Thread #", "CCD", "Core Clock #",
    ];

    public static bool ShouldRecord(SensorInfo sensor)
    {
        ArgumentNullException.ThrowIfNull(sensor);
        if (sensor.Kind is not (SensorKind.Load or SensorKind.Temperature or SensorKind.Power or SensorKind.Clock
            or SensorKind.Data or SensorKind.SmallData or SensorKind.Throughput or SensorKind.Level))
        {
            return false;
        }

        foreach (var prefix in PerCorePrefixes)
        {
            if (sensor.Name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }
        }

        return true;
    }
}
