using Vigilo.Core.Sensors;

namespace Vigilo.Tests.Fakes;

/// <summary>
/// Gerçek donanım olmadan ISensorSource sözleşmesini taklit eder. Değerler her Poll'da sıradaki kareden okunur.
/// </summary>
internal sealed class FakeSensorSource(IReadOnlyList<SensorInfo> sensors, IReadOnlyList<float[]> frames) : ISensorSource
{
    private int _frame;

    public string Name { get; init; } = "FAKE";

    /// <summary>Her Poll bu kadar bekler (süre ölçümü testleri için).</summary>
    public TimeSpan PollDelay { get; init; }

    public SourceStatus Status { get; private set; } = SourceStatus.Closed;

    public string? StatusDetail => null;

    public IReadOnlyList<SensorInfo> Sensors => sensors;

    public void Open() => Status = SourceStatus.Full;

    public int Poll(Span<SensorReading> destination)
    {
        if (Status != SourceStatus.Full)
        {
            return 0;
        }

        if (PollDelay > TimeSpan.Zero)
        {
            Thread.Sleep(PollDelay);
        }

        var values = frames[Math.Min(_frame, frames.Count - 1)];
        for (int i = 0; i < sensors.Count; i++)
        {
            destination[i] = new SensorReading(values[i]);
        }

        _frame++;
        return sensors.Count;
    }

    public void Close() => Status = SourceStatus.Closed;

    public void Dispose() => Close();
}
