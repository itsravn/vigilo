namespace Vigilo.Core.Sensors;

/// <summary>
/// Sensor source abstraction (LHM, NVML, PDH, network).
/// </summary>
/// <remarks>
/// Contract:
/// <list type="bullet">
/// <item><see cref="Open"/> never throws; if something is wrong, <see cref="Status"/> becomes Limited or Unavailable.</item>
/// <item><see cref="Sensors"/> is fixed after Open; <see cref="Poll"/> writes in the same order.</item>
/// <item><see cref="Poll"/> is the hot path: allocation, LINQ, async, WMI and exceptions for control flow are forbidden.</item>
/// </list>
/// </remarks>
public interface ISensorSource : IDisposable
{
    /// <summary>Short source name, for example "LHM" or "PDH".</summary>
    string Name { get; }

    SourceStatus Status { get; }

    /// <summary>Turkish explanation shown to the user when Status is not Full.</summary>
    string? StatusDetail { get; }

    IReadOnlyList<SensorInfo> Sensors { get; }

    void Open();

    /// <summary>
    /// Writes the current values into <paramref name="destination"/> and returns the number of readings written.
    /// The destination must be at least <c>Sensors.Count</c> long.
    /// </summary>
    int Poll(Span<SensorReading> destination);

    void Close();
}
