namespace Vigilo.Core.Sensors;

/// <summary>Vigilo'nun kullandığı donanım sınıfları. Kaynaktan bağımsızdır.</summary>
public enum HardwareKind
{
    Other = 0,
    Cpu,
    Gpu,
    Memory,
    Storage,
    Network,
    Motherboard,
}

/// <summary>Sensörün ölçtüğü büyüklük.</summary>
public enum SensorKind
{
    Other = 0,
    Load,
    Temperature,
    Clock,
    Power,
    Voltage,
    Current,
    Fan,
    Data,
    SmallData,
    Throughput,
    Level,
    Control,
    Frequency,
    Energy,
    TimeSpan,
}

/// <summary>Bir kaynağın çalışma durumu.</summary>
public enum SourceStatus
{
    /// <summary>Open() henüz çağrılmadı veya Close() çağrıldı.</summary>
    Closed = 0,

    /// <summary>Tüm sensörler okunabiliyor.</summary>
    Full,

    /// <summary>Kaynak çalışıyor ama bazı sensörler okunamıyor (örneğin PawnIO yok).</summary>
    Limited,

    /// <summary>Kaynak hiç açılamadı. Poll() sıfır okuma döndürür.</summary>
    Unavailable,
}

/// <summary>
/// Bir sensörün kararlı tanımı. <see cref="Id"/> yeniden başlatmada değişmez ve veritabanında anahtar olarak kullanılır.
/// </summary>
public sealed record SensorInfo(
    string Id,
    HardwareKind Hardware,
    string HardwareName,
    SensorKind Kind,
    string Name,
    string Unit);

/// <summary>
/// Tek bir anlık okuma. Okumalar, kaynağın <see cref="ISensorSource.Sensors"/> listesiyle aynı sıradadır.
/// Değer okunamıyorsa <see cref="float.NaN"/> taşır.
/// </summary>
public readonly record struct SensorReading(float Value)
{
    public static SensorReading Unavailable => new(float.NaN);

    public bool IsAvailable => !float.IsNaN(Value);
}
