using Vigilo.Core.Sampling;
using Vigilo.Tests.Fakes;

namespace Vigilo.Tests.Sampling;

public sealed class RecordingFilterTests
{
    [Fact]
    public void Ozet_sensorler_kaydedilir() =>
        Assert.True(RecordingFilter.ShouldRecord(TestSensors.GpuTemp));

    [Fact]
    public void Cekirdek_basina_sensorler_diske_yazilmaz() =>
        Assert.False(RecordingFilter.ShouldRecord(TestSensors.CpuCore1Load));

    [Fact]
    public void Voltaj_gibi_saglik_icin_gereksiz_turler_yazilmaz() =>
        Assert.False(RecordingFilter.ShouldRecord(TestSensors.CpuVoltage));
}
