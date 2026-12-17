using Vigilo.Core.Sensors;
using Vigilo.Tests.Fakes;

namespace Vigilo.Tests.Sensors;

public sealed class DumpReportTests
{
    private static readonly SensorInfo[] Infos =
    [
        new("/gpu-nvidia/0/temperature/0", HardwareKind.Gpu, "RTX 4070", SensorKind.Temperature, "GPU Core", "°C"),
        new("/gpu-nvidia/0/power/0", HardwareKind.Gpu, "RTX 4070", SensorKind.Power, "GPU Package", "W"),
        new("/amdcpu/0/temperature/2", HardwareKind.Cpu, "Ryzen 7", SensorKind.Temperature, "Core (Tctl/Tdie)", "°C"),
    ];

    [Fact]
    public void Donanim_basliklari_degerler_ve_okunamayan_sensorler_yazilir()
    {
        using var source = new FakeSensorSource(Infos, [[61.25f, 180f, float.NaN]]);
        source.Open();
        var readings = new SensorReading[3];
        source.Poll(readings);
        var writer = new StringWriter();

        DumpReport.WriteSource(writer, source, readings);
        string text = writer.ToString();

        Assert.Contains("== FAKE | durum: tam | sensör: 3", text, StringComparison.Ordinal);
        Assert.Single(System.Text.RegularExpressions.Regex.Matches(text, @"-- \[Gpu\] RTX 4070"));
        Assert.Contains("-- [Cpu] Ryzen 7", text, StringComparison.Ordinal);
        Assert.Contains("61.3 °C", text, StringComparison.Ordinal);
        Assert.Contains("180.0 W", text, StringComparison.Ordinal);
        Assert.Contains("—", text, StringComparison.Ordinal);
        Assert.Contains("/amdcpu/0/temperature/2", text, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(SourceStatus.Full, "tam")]
    [InlineData(SourceStatus.Limited, "sınırlı mod")]
    [InlineData(SourceStatus.Unavailable, "kullanılamıyor")]
    [InlineData(SourceStatus.Closed, "kapalı")]
    public void Durum_metinleri_Turkce(SourceStatus status, string expected) =>
        Assert.Equal(expected, DumpReport.StatusText(status));

    [Fact]
    public void Birimsiz_deger_yalnizca_sayi_olarak_yazilir() =>
        Assert.Equal("1.5", DumpReport.FormatValue(new SensorReading(1.5f), ""));
}
