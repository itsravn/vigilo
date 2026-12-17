using Vigilo.Core.Sensors;

namespace Vigilo.Core.Health;

/// <summary>
/// Health values of one disk read on the slow tier (10 min); NaN for values without a sensor. LHM reports an existing
/// but unreadable SMART value as 0; the rule treats 0 as invalid where it makes no sense (threshold, temperature).
/// PercentageUsed: vendor estimate of life used (NVMe "Percentage Used"; otherwise 100 − "Life").
/// AvailableSpare / SpareThreshold: NVMe spare capacity and the vendor's critical threshold (%).
/// WarningTemperature: warning temperature reported by the disk itself (NVMe); NaN otherwise.
/// On SATA SSDs LHM only reports life as "Life" (if the vendor supports it), on HDDs only temperature;
/// SMART attributes such as reallocated sectors do not come through as sensors.
/// </summary>
public readonly record struct DiskSnapshot(
    string Key,
    string Name,
    float PercentageUsed,
    float AvailableSpare,
    float SpareThreshold,
    float Temperature,
    float WarningTemperature = float.NaN)
{
    /// <summary>
    /// Whether this is a spinning (mechanical) disk; LHM gives a "/hdd/" id to every disk it does not count as NVMe or SSD
    /// (external SSDs not recognized as SSDs end up here too). HDDs are never read on the slow tier, so they are not woken up.
    /// </summary>
    public bool IsHdd => Key.StartsWith("/hdd/", StringComparison.Ordinal);

    /// <summary>
    /// Groups LHM storage sensors by disk. The disk key is the hardware part of the sensor id
    /// ("/nvme/0/level/100" → "/nvme/0"). Disks without health values (only usage/speed) are skipped.
    /// </summary>
    public static List<DiskSnapshot> From(IReadOnlyList<SensorInfo> sensors, ReadOnlySpan<SensorReading> readings)
    {
        ArgumentNullException.ThrowIfNull(sensors);
        var byKey = new Dictionary<string, DiskSnapshot>(StringComparer.Ordinal);
        var order = new List<string>();
        int n = Math.Min(sensors.Count, readings.Length);
        var lifeByKey = new Dictionary<string, float>(StringComparer.Ordinal);
        for (int i = 0; i < n; i++)
        {
            var s = sensors[i];
            if (s.Hardware != HardwareKind.Storage || HardwareKey(s.Id) is not { } key)
            {
                continue;
            }

            if (!byKey.TryGetValue(key, out var d))
            {
                d = new DiskSnapshot(key, s.HardwareName, float.NaN, float.NaN, float.NaN, float.NaN);
                order.Add(key);
            }

            float v = readings[i].Value;
            d = (s.Kind, s.Name) switch
            {
                (SensorKind.Level, "Percentage Used") => d with { PercentageUsed = v },
                (SensorKind.Level, "Available Spare") => d with { AvailableSpare = v },
                (SensorKind.Level, "Available Spare Threshold") => d with { SpareThreshold = v },
                (SensorKind.Temperature, "Composite Temperature") => d with { Temperature = v },
                (SensorKind.Temperature, "Warning Temperature") => d with { WarningTemperature = v },
                (SensorKind.Temperature, "Temperature") when float.IsNaN(d.Temperature) => d with { Temperature = v },
                _ => d,
            };
            if (s.Kind == SensorKind.Level && s.Name == "Life")
            {
                lifeByKey[key] = v;
            }

            byKey[key] = d;
        }

        var result = new List<DiskSnapshot>(order.Count);
        foreach (string key in order)
        {
            var d = byKey[key];
            if (float.IsNaN(d.PercentageUsed) && lifeByKey.TryGetValue(key, out float life) && !float.IsNaN(life))
            {
                d = d with { PercentageUsed = 100f - life };
            }

            if (!float.IsNaN(d.PercentageUsed) || !float.IsNaN(d.AvailableSpare) || !float.IsNaN(d.Temperature))
            {
                result.Add(d);
            }
        }

        return result;
    }

    private static string? HardwareKey(string id)
    {
        int last = id.LastIndexOf('/');
        int kind = last > 0 ? id.LastIndexOf('/', last - 1) : -1;
        return kind > 0 ? id[..kind] : null;
    }
}
