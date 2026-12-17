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
    public void Chosen_value_is_shown_rounded()
    {
        var data = new FakeSeries().Set(Layout.GpuTemp, 61.6f).Set(Layout.CpuLoad, 12f);
        var indicator = TrayIndicator.From(Layout, data, IconMetric.GpuTemp);
        Assert.Equal(new TrayIndicator("62", IndicatorLevel.Normal, IconMetric.GpuTemp), indicator);
    }

    [Fact]
    public void Falls_back_to_GPU_temperature_without_CPU_temperature_in_limited_mode()
    {
        var data = new FakeSeries().Set(Layout.GpuTemp, 80f).Set(Layout.CpuLoad, 12f);
        var indicator = TrayIndicator.From(Layout, data, IconMetric.CpuTemp);
        Assert.Equal(IconMetric.GpuTemp, indicator.Metric);
        Assert.Equal(IndicatorLevel.Hot, indicator.Level);
    }

    [Fact]
    public void Falls_back_to_CPU_load_without_any_temperature()
    {
        var data = new FakeSeries().Set(Layout.CpuLoad, 18f);
        var indicator = TrayIndicator.From(Layout, data, IconMetric.GpuTemp);
        Assert.Equal(("18", IconMetric.CpuLoad), (indicator.Text, indicator.Metric));
    }

    [Fact]
    public void Dash_without_any_data()
    {
        Assert.Equal(TrayIndicator.NoData, TrayIndicator.From(Layout, new FakeSeries(), IconMetric.GpuTemp));
        Assert.Equal(TrayIndicator.NoData, TrayIndicator.From(new DashboardLayout(), new FakeSeries(), IconMetric.CpuLoad));
    }

    [Fact]
    public void Icon_fits_three_digits()
    {
        var data = new FakeSeries().Set(Layout.GpuTemp, 4000f);
        Assert.Equal("999", TrayIndicator.From(Layout, data, IconMetric.GpuTemp).Text);
    }

    [Fact]
    public void Dash_when_paused_or_stale()
    {
        var data = new FakeSeries().Set(Layout.GpuTemp, 61f);
        Assert.Equal("61", TrayIndicator.Current(Layout, data, IconMetric.GpuTemp, paused: false, sampleAgeSeconds: 2).Text);
        Assert.Equal(TrayIndicator.NoData, TrayIndicator.Current(Layout, data, IconMetric.GpuTemp, paused: true, sampleAgeSeconds: 2));
        Assert.Equal(TrayIndicator.NoData, TrayIndicator.Current(Layout, data, IconMetric.GpuTemp, paused: false, sampleAgeSeconds: 11));
        Assert.Equal(TrayIndicator.NoData, TrayIndicator.Current(Layout, data, IconMetric.GpuTemp, paused: false, sampleAgeSeconds: -60));
    }

    [Fact]
    public void Tooltip_text()
    {
        Assert.Equal("Vigilo · GPU sıcaklığı 61 °C", TrayIndicator.Tooltip(new("61", IndicatorLevel.Normal, IconMetric.GpuTemp), false));
        Assert.Equal("Vigilo · CPU yükü %45", TrayIndicator.Tooltip(new("45", IndicatorLevel.Normal, IconMetric.CpuLoad), false));
        Assert.Equal("Vigilo · veri yok", TrayIndicator.Tooltip(TrayIndicator.NoData, false));
        Assert.Equal("Vigilo · duraklatıldı", TrayIndicator.Tooltip(TrayIndicator.NoData, true));
    }
}
