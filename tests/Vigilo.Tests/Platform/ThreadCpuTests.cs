using Vigilo.Core.Platform;

namespace Vigilo.Tests.Platform;

public sealed class ThreadCpuTests
{
    [Fact]
    public void RecordMax_writes_only_larger_value()
    {
        long max = 10;
        ThreadCpu.RecordMax(ref max, 5);
        Assert.Equal(10, max);
        ThreadCpu.RecordMax(ref max, 15);
        Assert.Equal(15, max);
    }

    [Fact]
    public void ToMs_returns_NaN_when_ratio_unknown() =>
        Assert.True(double.IsNaN(ThreadCpu.ToMs(1_000, 0)));

    [Fact]
    public void ToMs_converts_cycles_to_milliseconds() =>
        Assert.Equal(2.5, ThreadCpu.ToMs(5_000_000, 2_000_000));

    [Fact]
    public void Cycles_and_calibration_are_zero_outside_Windows()
    {
        if (OperatingSystem.IsWindows())
        {
            return; // Values that depend on real hardware are not tested.
        }

        Assert.Equal(0, ThreadCpu.Cycles());
        Assert.Equal(0, ThreadCpu.ProcessCycles());
        Assert.Equal(0, ThreadCpu.CalibrateCyclesPerMs(rounds: 1, spinMs: 1));
    }

    [Fact]
    public void Window_is_computed_from_cycle_counter() =>
        Assert.Equal(10.0, ThreadCpu.WindowMs(cycles: 3_000_000_000 + 30_000_000, lastCycles: 3_000_000_000, cyclesPerMs: 3_000_000, fallbackMs: 31.25), 6);

    [Theory]
    [InlineData(0L, 100L, 3_000_000.0)] // no counter
    [InlineData(200L, 100L, 0.0)] // no ratio
    [InlineData(100L, 200L, 3_000_000.0)] // geri gitti
    public void Sayac_kullanilamazsa_surec_zamanina_duser(long cycles, long last, double perMs) =>
        Assert.Equal(15.625, ThreadCpu.WindowMs(cycles, last, perMs, 15.625));
}
