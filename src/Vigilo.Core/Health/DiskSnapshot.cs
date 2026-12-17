using Vigilo.Core.Sensors;

namespace Vigilo.Core.Health;

/// <summary>
/// Bir diskin yavaş kademede (10 dk) okunan sağlık değerleri; sensörü olmayan değer NaN. LHM, var olan ama
/// okunamayan SMART değerini 0 verir; kural 0'ı anlamsız durumlarda (eşik, sıcaklık) geçersiz sayar.
/// PercentageUsed: üreticinin tahmini ömür tüketimi (NVMe "Percentage Used"; yoksa 100 − "Life").
/// AvailableSpare / SpareThreshold: NVMe yedek alanı ve üreticinin kritik eşiği (%).
/// WarningTemperature: diskin kendi bildirdiği uyarı sıcaklığı (NVMe); yoksa NaN.
/// LHM, SATA SSD'lerde ömrü yalnızca "Life" olarak (üretici destekliyorsa), HDD'lerde yalnızca sıcaklığı verir;
/// yeniden atanan sektör gibi SMART öznitelikleri sensör olarak gelmez.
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
    /// Dönen (mekanik) disk mi; LHM NVMe ve SSD saymadığı her diske "/hdd/" kimliği verir (SSD olarak tanınmayan
    /// harici SSD'ler de buraya düşer). HDD'ler uyandırılmamak için yavaş kademede zaten okunmaz.
    /// </summary>
    public bool IsHdd => Key.StartsWith("/hdd/", StringComparison.Ordinal);

    /// <summary>
    /// LHM depolama sensörlerini diske göre toplar. Disk anahtarı sensör kimliğinin donanım kısmıdır
    /// ("/nvme/0/level/100" → "/nvme/0"). Sağlık değeri olmayan (yalnızca doluluk/hız veren) diskler atlanır.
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
