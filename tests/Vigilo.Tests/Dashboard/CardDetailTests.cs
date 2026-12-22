using Vigilo.Core.Dashboard;
using Vigilo.Tests.Fakes;

namespace Vigilo.Tests.Dashboard;

public sealed class CardDetailTests
{
    private static readonly DashboardLayout Layout = DashboardLayout.Resolve(DashboardCatalog.Full());

    private static FakeSeries Typical() => new FakeSeries()
        .Set(Layout.CpuLoad, 10f, 18.4f, 64f)
        .Set(Layout.CpuTemp, 48f, 54.4f, 71f)
        .Set(Layout.CpuClocks[0], 4700f)
        .Set(Layout.CpuClocks[1], 4900f)
        .Set(Layout.CpuPower, 42.6f)
        .Set(Layout.GpuTemp, 50f, 61f, 76f)
        .Set(Layout.GpuLoad, 12f, 34f, 95f)
        .Set(Layout.GpuClock, 1920f)
        .Set(Layout.GpuPower, 115f)
        .Set(Layout.VramUsed, 4096f, 6246f)
        .Set(Layout.VramTotal, 12282f)
        .Set(Layout.RamUsed, 10.5f)
        .Set(Layout.RamAvailable, 5.1f)
        .Set(Layout.RamLoad, 60f, 67f, 72f)
        .Set(Layout.DiskActive, 1f, 3f, 45f)
        .Set(Layout.DiskRead, 1_200_000f, 5_000_000f)
        .Set(Layout.DiskWrite, 450_000f)
        .Set(Layout.NetDown, 6_100_000f / 8f)
        .Set(Layout.NetUp, 800_000f / 8f);

    [Fact]
    public void Builds_detail_models_for_all_six_cards()
    {
        var data = Typical();
        foreach (var kind in Enum.GetValues<CardKind>())
        {
            var model = CardDetail.Build(kind, Layout, data);
            Assert.Equal(kind, model.Kind);
            Assert.NotEmpty(model.Title);
            Assert.NotEmpty(model.Subtitle);
            Assert.NotEmpty(model.Metrics);
            Assert.True(model.ChartSeries >= 0);
        }
    }

    [Fact]
    public void Cpu_detail_includes_hardware_name_and_ten_minute_ranges()
    {
        var model = CardDetail.Build(CardKind.Cpu, Layout, Typical());
        Assert.Equal("AMD Ryzen 7 7800X3D", model.Subtitle);
        Assert.Equal("Yük", model.Metrics[0].Label);
        Assert.Contains("10 dk:", model.Metrics[0].Sub, StringComparison.Ordinal);
        Assert.Equal("4,80 GHz", model.Metrics[2].Value);
    }

    [Fact]
    public void Ram_detail_formats_physical_total_and_memory_helper()
    {
        var model = CardDetail.Build(CardKind.Ram, Layout, Typical());
        Assert.Equal("16 GB fiziksel bellek", model.Subtitle);
        Assert.Equal("10,5 GB", model.Metrics[0].Value);
        Assert.Equal("5,1 GB", model.Metrics[1].Value);
        Assert.Equal("512 MB", CardDetail.FormatMemory(512));
        Assert.Equal("1,5 GB", CardDetail.FormatMemory(1536));
    }

    [Fact]
    public void Handles_empty_layout_without_throwing()
    {
        var emptyLayout = new DashboardLayout();
        var emptyData = new FakeSeries();
        foreach (var kind in Enum.GetValues<CardKind>())
        {
            var model = CardDetail.Build(kind, emptyLayout, emptyData);
            Assert.Equal(-1, model.ChartSeries);
            Assert.All(model.Metrics, m => Assert.Equal("–", m.Value));
        }
    }
}
