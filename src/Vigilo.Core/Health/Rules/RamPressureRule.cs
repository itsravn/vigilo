namespace Vigilo.Core.Health.Rules;

/// <summary>
/// Memory pressure: physical memory or commit load at or above 90 % in at least 80 % of the last ~10 minutes.
/// Short spikes (while a game loads) do not warn. Needs at least 5 minutes of readable data.
/// Cooldown 24 hours; clears after the problem is absent for 30 minutes.
/// </summary>
public sealed class RamPressureRule : IHealthRule
{
    public const string Key = "ram-pressure";
    public const float Threshold = 90f;
    public const double RequiredFraction = 0.8;
    public const int MinSamples = 150; // 5 dk × 2 sn

    public static readonly TimeSpan Cooldown = TimeSpan.FromHours(24);
    public static readonly TimeSpan ClearAfter = TimeSpan.FromMinutes(30);

    public void Evaluate(HealthInput input, List<HealthFinding> output)
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(output);
        var ram = SeriesMath.Above(input.RamLoad, Threshold);
        var commit = SeriesMath.Above(input.CommitLoad, Threshold);
        bool ramKnown = ram.Valid >= MinSamples, commitKnown = commit.Valid >= MinSamples;
        if (!ramKnown && !commitKnown)
        {
            return;
        }

        bool ramHigh = ramKnown && ram.FractionAtOrAbove >= RequiredFraction;
        bool commitHigh = commitKnown && commit.FractionAtOrAbove >= RequiredFraction;
        bool useCommit = commitHigh && !ramHigh;
        var (avg, sensorKey) = useCommit ? (commit.Average, input.Sensors.CommitKey) : (ramKnown ? ram.Average : commit.Average, ramKnown ? input.Sensors.RamKey : input.Sensors.CommitKey);
        string message = useCommit
            ? "Sanal bellek son 10 dakikanın çoğunda %" + Pct(avg) + " dolu. Bellek yetersiz kalırsa uygulamalar kapanabilir; açık uygulamaları kontrol et."
            : "RAM son 10 dakikanın çoğunda %" + Pct(avg) + " dolu. Sistem yavaşlayabilir; açık uygulamaları kontrol et.";
        output.Add(new HealthFinding(Key, HealthKind.RamPressure, ramHigh || commitHigh, HealthSeverity.Warning, sensorKey, (float)avg, Threshold, message, Cooldown, ClearAfter));
    }

    private static string Pct(double value) => Math.Round(value).ToString(System.Globalization.CultureInfo.InvariantCulture);
}
