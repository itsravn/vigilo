using Vigilo.Core.Sensors;

namespace Vigilo.Core.Sampling;

/// <summary>
/// Receiver that SamplerService calls on every tick (RingBuffer, BatchWriter...).
/// OnSample runs on the collector thread: allocation, waiting outside a lock and disk access are forbidden.
/// </summary>
public interface ISampleSink
{
    /// <summary>Called once when the sensor catalog is final. Readings come in the same order as this list.</summary>
    void Initialize(IReadOnlyList<SensorInfo> sensors);

    /// <param name="unixSeconds">Sample time (UTC, Unix seconds).</param>
    /// <param name="readings">Latest values of all sensors.</param>
    /// <param name="updated">Sensors actually read on this tick. Those whose tier is not due are false.</param>
    void OnSample(long unixSeconds, ReadOnlySpan<SensorReading> readings, ReadOnlySpan<bool> updated);
}
