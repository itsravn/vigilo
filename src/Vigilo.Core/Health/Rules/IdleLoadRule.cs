namespace Vigilo.Core.Health.Rules;

/// <summary>
/// Abnormal idle load: the user has not touched the keyboard/mouse for at least 10 minutes and nothing fullscreen
/// (a movie) is open, yet the GPU runs above 30 % in at least 80 % of the last ~10 minutes. It could be a game stuck in
/// the background, a miner or a browser tab. While the user is at the computer it is not considered a problem.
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
