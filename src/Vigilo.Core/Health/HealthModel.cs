namespace Vigilo.Core.Health;

public enum HealthKind
{
    TempDrift,
    Throttling,
    DiskHealth,
    RamPressure,
    IdleLoad,
}

/// <summary>Önem. Sayısal değerler veritabanına yazılır; değiştirilmez.</summary>
public enum HealthSeverity
{
    Info = 0,
    Warning = 1,
    Critical = 2,
}

/// <summary>
/// Bir kuralın tek bir değerlendirmedeki sonucu. Kural, izlediği her anahtar için her turda bir bulgu üretir
/// (sorun yoksa Active=false); olay üretme, tekrar ve kapanma kararını <see cref="EventGate"/> verir.
/// </summary>
/// <param name="RuleKey">Kural ve izlenen şeyi birlikte tanımlar (ör. "ram-pressure", "temp-drift/gpu/90").</param>
/// <param name="Cooldown">Aynı anahtar için iki uyarı arasındaki en kısa süre.</param>
/// <param name="ClearAfter">Sorun bu kadar süre görülmezse kapanmış sayılır (açık/kapalı arası salınımı önler).</param>
public sealed record HealthFinding(
    string RuleKey,
    HealthKind Kind,
    bool Active,
    HealthSeverity Severity,
    string? SensorKey,
    float Value,
    float Reference,
    string Message,
    TimeSpan Cooldown,
    TimeSpan ClearAfter)
{
    /// <summary>Süreli olaylarda sorunun gerçekten başladığı an (Unix sn); null = değerlendirme anı.</summary>
    public long? StartTs { get; init; }

    /// <summary>Süreli olaylarda bitiş (Unix sn); null = anlık uyarı.</summary>
    public long? EndTs { get; init; }
}

/// <summary>Kaydedilen olay. EndTs: süreli olaylarda bitiş (ör. throttling); null = tek anlık uyarı.</summary>
public sealed record HealthEvent(
    long Ts,
    long? EndTs,
    HealthKind Kind,
    HealthSeverity Severity,
    string RuleKey,
    string? SensorKey,
    float Value,
    float Reference,
    string Message);

/// <summary>
/// Bir kural anahtarının kalıcı durumu (yeniden başlatmada aynı uyarı tekrar gelmesin diye veritabanında tutulur).
/// InactiveSince: sorun aktifken görülmemeye başladığı an; 0 = kapanma beklenmiyor.
/// </summary>
public sealed record RuleState(string RuleKey, bool Active, long SinceTs, long LastFiredTs, long InactiveSince);

public sealed record HealthRunResult(IReadOnlyList<HealthEvent> Events, IReadOnlyList<RuleState> States);
