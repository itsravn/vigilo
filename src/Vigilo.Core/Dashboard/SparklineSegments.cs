namespace Vigilo.Core.Dashboard;

/// <summary>One contiguous non-NaN segment [Start, End] (inclusive) within a sparkline series.</summary>
public readonly record struct SparklineSegment(int Start, int End);

/// <summary>Splits a sparkline series on NaN values so missing data renders as gaps instead of bridges.</summary>
public static class SparklineSegments
{
    public static List<SparklineSegment> Find(ReadOnlySpan<float> values)
    {
        var segments = new List<SparklineSegment>();
        int start = -1;
        for (int i = 0; i < values.Length; i++)
        {
            if (float.IsNaN(values[i]))
            {
                if (start >= 0)
                {
                    segments.Add(new SparklineSegment(start, i - 1));
                    start = -1;
                }
            }
            else if (start < 0)
            {
                start = i;
            }
        }

        if (start >= 0)
        {
            segments.Add(new SparklineSegment(start, values.Length - 1));
        }

        return segments;
    }
}
