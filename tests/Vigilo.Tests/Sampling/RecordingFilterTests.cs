using Vigilo.Core.Sampling;
using Vigilo.Tests.Fakes;

namespace Vigilo.Tests.Sampling;

public sealed class RecordingFilterTests
{
    [Fact]
    public void Summary_sensors_are_recorded() =>
        Assert.True(RecordingFilter.ShouldRecord(TestSensors.GpuTemp));

    [Fact]
    public void Per_core_sensors_are_not_written_to_disk() =>
        Assert.False(RecordingFilter.ShouldRecord(TestSensors.CpuCore1Load));

    [Fact]
    public void Types_not_needed_for_health_like_voltage_are_not_written() =>
        Assert.False(RecordingFilter.ShouldRecord(TestSensors.CpuVoltage));
}
