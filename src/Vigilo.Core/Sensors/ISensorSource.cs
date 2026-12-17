namespace Vigilo.Core.Sensors;

/// <summary>
/// Sensör kaynağı soyutlaması (LHM, PDH, ileride NVML ve HWiNFO).
/// </summary>
/// <remarks>
/// Sözleşme:
/// <list type="bullet">
/// <item><see cref="Open"/> asla istisna fırlatmaz; sorun varsa <see cref="Status"/> Limited veya Unavailable olur.</item>
/// <item><see cref="Sensors"/> Open'dan sonra sabittir; <see cref="Poll"/> aynı sırada yazar.</item>
/// <item><see cref="Poll"/> sıcak yoldur: bellek ayırma, LINQ, async, WMI ve istisnayla akış kontrolü yasaktır.</item>
/// </list>
/// </remarks>
public interface ISensorSource : IDisposable
{
    /// <summary>Kısa kaynak adı, örneğin "LHM" veya "PDH".</summary>
    string Name { get; }

    SourceStatus Status { get; }

    /// <summary>Status Full değilse kullanıcıya gösterilecek Türkçe açıklama.</summary>
    string? StatusDetail { get; }

    IReadOnlyList<SensorInfo> Sensors { get; }

    void Open();

    /// <summary>
    /// Güncel değerleri <paramref name="destination"/>'a yazar ve yazılan okuma sayısını döndürür.
    /// Hedef en az <c>Sensors.Count</c> uzunluğunda olmalıdır.
    /// </summary>
    int Poll(Span<SensorReading> destination);

    void Close();
}
