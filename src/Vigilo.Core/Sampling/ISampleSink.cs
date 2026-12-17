using Vigilo.Core.Sensors;

namespace Vigilo.Core.Sampling;

/// <summary>
/// SamplerService'in her tikte çağırdığı alıcı (RingBuffer, BatchWriter...).
/// OnSample toplayıcı iş parçacığında çalışır: bellek ayırma, kilit dışında bekleme ve disk erişimi yasaktır.
/// </summary>
public interface ISampleSink
{
    /// <summary>Sensör kataloğu kesinleştiğinde bir kez çağrılır. Okumalar bu listeyle aynı sıradadır.</summary>
    void Initialize(IReadOnlyList<SensorInfo> sensors);

    /// <param name="unixSeconds">Örnek zamanı (UTC, Unix saniye).</param>
    /// <param name="readings">Tüm sensörlerin son değerleri.</param>
    /// <param name="updated">Bu tikte gerçekten okunan sensörler. Kademesi gelmeyenler false'tur.</param>
    void OnSample(long unixSeconds, ReadOnlySpan<SensorReading> readings, ReadOnlySpan<bool> updated);
}
