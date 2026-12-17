using Vigilo.Core.Dashboard;
using Vigilo.Tests.Fakes;

namespace Vigilo.Tests.Dashboard;

public sealed class TrayIndicatorTests
{
    private static readonly DashboardLayout Layout = DashboardLayout.Resolve(DashboardCatalog.Full());

    [Theory]
    [InlineData(IconMetric.GpuTemp, 74.9f, IndicatorLevel.Normal)]
    [InlineData(IconMetric.GpuTemp, 75f, IndicatorLevel.Hot)]
    [InlineData(IconMetric.CpuTemp, 85f, IndicatorLevel.Critical)]
    [InlineData(IconMetric.CpuLoad, 79f, IndicatorLevel.Normal)]
    [InlineData(IconMetric.GpuLoad, 80f, IndicatorLevel.Hot)]
    [InlineData(IconMetric.CpuLoad, 95f, IndicatorLevel.Critical)]
    [InlineData(IconMetric.CpuLoad, float.NaN, IndicatorLevel.NoData)]
    public void Esikler(IconMetric metric, float value, IndicatorLevel expected) =>
        Assert.Equal(expected, TrayIndicator.LevelOf(metric, value));

    [Fact]
    public void Secilen_deger_yuvarlanarak_gosterilir()
    {
        var data = new FakeSeries().Set(Layout.GpuTemp, 61.6f).Set(Layout.CpuLoad, 12f);
        var indicator = TrayIndicator.From(Layout, data, IconMetric.GpuTemp);
        Assert.Equal(new TrayIndicator("62", IndicatorLevel.Normal, IconMetric.GpuTemp), indicator);
    }

    [Fact]
    public void Sinirli_modda_CPU_sicakligi_yoksa_GPU_sicakligina_duser()
    {
        var data = new FakeSeries().Set(Layout.GpuTemp, 80f).Set(Layout.CpuLoad, 12f);
        var indicator = TrayIndicator.From(Layout, data, IconMetric.CpuTemp);
        Assert.Equal(IconMetric.GpuTemp, indicator.Metric);
        Assert.Equal(IndicatorLevel.Hot, indicator.Level);
    }

    [Fact]
    public void Hic_sicaklik_yoksa_CPU_yukune_duser()
    {
        var data = new FakeSeries().Set(Layout.CpuLoad, 18f);
        var indicator = TrayIndicator.From(Layout, data, IconMetric.GpuTemp);
        Assert.Equal(("18", IconMetric.CpuLoad), (indicator.Text, indicator.Metric));
    }

    [Fact]
    public void Hic_veri_yoksa_tire()
    {
        Assert.Equal(TrayIndicator.NoData, TrayIndicator.From(Layout, new FakeSeries(), IconMetric.GpuTemp));
        Assert.Equal(TrayIndicator.NoData, TrayIndicator.From(new DashboardLayout(), new FakeSeries(), IconMetric.CpuLoad));
    }

    [Fact]
    public void Simge_uc_haneye_sigar()
    {
        var data = new FakeSeries().Set(Layout.GpuTemp, 4000f);
        Assert.Equal("999", TrayIndicator.From(Layout, data, IconMetric.GpuTemp).Text);
    }

    [Fact]
    public void Duraklatilmis_veya_bayat_veride_tire()
    {
        var data = new FakeSeries().Set(Layout.GpuTemp, 61f);
        Assert.Equal("61", TrayIndicator.Current(Layout, data, IconMetric.GpuTemp, paused: false, sampleAgeSeconds: 2).Text);
        Assert.Equal(TrayIndicator.NoData, TrayIndicator.Current(Layout, data, IconMetric.GpuTemp, paused: true, sampleAgeSeconds: 2));
        Assert.Equal(TrayIndicator.NoData, TrayIndicator.Current(Layout, data, IconMetric.GpuTemp, paused: false, sampleAgeSeconds: 11));
        Assert.Equal(TrayIndicator.NoData, TrayIndicator.Current(Layout, data, IconMetric.GpuTemp, paused: false, sampleAgeSeconds: -60));
    }

    [Fact]
    public void Ipucu_metni()
    {
        Assert.Equal("Vigilo · GPU sıcaklığı 61 °C", TrayIndicator.Tooltip(new("61", IndicatorLevel.Normal, IconMetric.GpuTemp), false));
        Assert.Equal("Vigilo · CPU yükü %45", TrayIndicator.Tooltip(new("45", IndicatorLevel.Normal, IconMetric.CpuLoad), false));
        Assert.Equal("Vigilo · veri yok", TrayIndicator.Tooltip(TrayIndicator.NoData, false));
        Assert.Equal("Vigilo · duraklatıldı", TrayIndicator.Tooltip(TrayIndicator.NoData, true));
    }
}
