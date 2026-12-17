namespace Vigilo.Core.Sampling;

/// <summary>Summary of a sensor over the recent window. Count == 0 means no data.</summary>
public readonly record struct SeriesStats(float Last, float Min, float Average, float Max, int Count)
{
    public static SeriesStats Empty { get; } = new(float.NaN, float.NaN, float.NaN, float.NaN, 0);

    public static SeriesStats From(ReadOnlySpan<float> values)
    {
        float min = float.NaN, max = float.NaN, last = float.NaN;
        double sum = 0;
        int count = 0;
        foreach (float v in values)
        {
            if (float.IsNaN(v))
            {
                continue;
            }

            min = count == 0 ? v : Math.Min(min, v);
            max = count == 0 ? v : Math.Max(max, v);
            sum += v;
            last = v;
            count++;
        }

        return count == 0 ? Empty : new SeriesStats(last, min, (float)(sum / count), max, count);
    }
}

/// <summary>Value source for the panel and the diagnostic text (RingBuffer, or fake data in tests).</summary>
public interface ISeriesReader
{
    /// <summary>The sensor's latest value; NaN if index is -1 or there is no data.</summary>
    float Latest(int sensorIndex);

    SeriesStats Stats(int sensorIndex);
}
