using System.Diagnostics;
using Vigilo.Core.Sensors;

namespace Vigilo.Tests.Sensors;

public sealed class NetSourceTests
{
    private sealed class FakeCounters : INetCounters
    {
        public ulong Rx;
        public ulong Tx;
        public bool Ok = true;

        public bool TryRead(out ulong received, out ulong sent)
        {
            (received, sent) = (Rx, Tx);
            return Ok;
        }
    }

    [Fact]
    public void Rate_is_computed_from_difference_between_two_reads()
    {
        var c = new FakeCounters { Rx = 1000, Tx = 500 };
        long t = 0;
        using var source = new NetSource(c, () => t);
        source.Open();
        Span<SensorReading> r = stackalloc SensorReading[2];

        Assert.Equal(2, source.Poll(r));
        Assert.False(r[0].IsAvailable); // first read: no difference

        t += 2 * Stopwatch.Frequency;
        c.Rx += 4_000_000;
        c.Tx += 200_000;
        source.Poll(r);
        Assert.Equal(2_000_000f, r[0].Value);
        Assert.Equal(100_000f, r[1].Value);
    }

    [Fact]
    public void No_value_if_counter_goes_back_or_is_unreadable()
    {
        var c = new FakeCounters { Rx = 10_000, Tx = 10_000 };
        long t = 0;
        using var source = new NetSource(c, () => t);
        source.Open();
        Span<SensorReading> r = stackalloc SensorReading[2];
        source.Poll(r);

        t += Stopwatch.Frequency;
        c.Rx = 5; // interface changed
        source.Poll(r);
        Assert.False(r[0].IsAvailable);

        c.Ok = false;
        t += Stopwatch.Frequency;
        source.Poll(r);
        Assert.False(r[1].IsAvailable);
    }
}
