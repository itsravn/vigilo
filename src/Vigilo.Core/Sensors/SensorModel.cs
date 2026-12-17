namespace Vigilo.Core.Sensors;

/// <summary>Hardware classes Vigilo uses. Independent of the source.</summary>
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

/// <summary>The quantity a sensor measures.</summary>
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

/// <summary>Operating state of a source.</summary>
public enum SourceStatus
{
    /// <summary>Open() has not been called yet, or Close() was called.</summary>
    Closed = 0,

    /// <summary>All sensors can be read.</summary>
    Full,

    /// <summary>The source works but some sensors cannot be read (for example, no PawnIO).</summary>
    Limited,

    /// <summary>The source could not be opened at all. Poll() returns zero readings.</summary>
    Unavailable,
}

/// <summary>
/// Stable description of a sensor. <see cref="Id"/> does not change across restarts and is used as a key in the database.
/// </summary>
public sealed record SensorInfo(
    string Id,
    HardwareKind Hardware,
    string HardwareName,
    SensorKind Kind,
    string Name,
    string Unit);

/// <summary>
/// A single instantaneous reading. Readings are in the same order as the source's <see cref="ISensorSource.Sensors"/> list.
/// Carries <see cref="float.NaN"/> if the value cannot be read.
/// </summary>
public readonly record struct SensorReading(float Value)
{
    public static SensorReading Unavailable => new(float.NaN);

    public bool IsAvailable => !float.IsNaN(Value);
}
