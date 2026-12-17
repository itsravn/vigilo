namespace Vigilo.Core.Health.Rules;

/// <summary>
/// Boşta anormal yük: kullanıcı en az 10 dakikadır klavye/fareye dokunmamış, tam ekran bir şey (film) açık değil,
/// ama ekran kartı son ~10 dakikanın en az %80'inde %30'un üzerinde çalışıyor. Arka planda takılı kalmış bir oyun,
/// madenci ya da tarayıcı sekmesi olabilir. Kullanıcı bilgisayardayken sorun yok sayılır.
/// </summary>
public sealed class IdleLoadRule : IHealthRule
{
    public const string Key = "idle-gpu-load";
    public const float Threshold = 30f;
    public const double RequiredFraction = 0.8;
    public const double IdleSeconds = 600;
    public const int MinSamples = 150;

    public static readonly TimeSpan Cooldown = TimeSpan.FromHours(24);
    public static readonly TimeSpan ClearAfter = TimeSpan.FromMinutes(30);

    public void Evaluate(HealthInput input, List<HealthFinding> output)
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(output);
        var gpu = SeriesMath.Above(input.GpuLoad, Threshold);
        if (gpu.Valid < MinSamples)
        {
            return;
        }

        bool idle = input.IdleSeconds >= IdleSeconds && !input.FullScreen;
        bool active = idle && gpu.FractionAtOrAbove >= RequiredFraction;
        string gpuName = string.IsNullOrEmpty(input.Sensors.GpuName) ? "Ekran kartı" : input.Sensors.GpuName;
        string message = "Bilgisayar " + Math.Floor(input.IdleSeconds / 60).ToString(System.Globalization.CultureInfo.InvariantCulture)
            + " dakikadır boşta ama " + gpuName + " ortalama %" + Math.Round(gpu.Average).ToString(System.Globalization.CultureInfo.InvariantCulture)
            + " çalışıyor. Arka planda açık kalmış bir oyun veya uygulama olabilir.";
        output.Add(new HealthFinding(Key, HealthKind.IdleLoad, active, HealthSeverity.Warning, input.Sensors.GpuKey, (float)gpu.Average, Threshold, message, Cooldown, ClearAfter));
    }
}
