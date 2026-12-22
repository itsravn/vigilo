using Vigilo.Core.Dashboard;

namespace Vigilo.Tests.Dashboard;

public sealed class SparklineSegmentsTests
{
    [Fact]
    public void Splits_series_into_separate_segments_around_NaN_gaps()
    {
        float[] values = [float.NaN, 50f, 55f, float.NaN, float.NaN, 60f, 62f, 64f, float.NaN];
        var segments = SparklineSegments.Find(values);

        Assert.Equal([new SparklineSegment(1, 2), new SparklineSegment(5, 7)], segments);
    }

    [Fact]
    public void Contiguous_series_is_one_segment_and_all_NaN_is_empty()
    {
        Assert.Equal([new SparklineSegment(0, 2)], SparklineSegments.Find([10f, 20f, 30f]));
        Assert.Empty(SparklineSegments.Find([float.NaN, float.NaN]));
        Assert.Empty(SparklineSegments.Find([]));
    }
}
