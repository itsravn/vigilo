using Vigilo.Core.Dashboard;
using Vigilo.Tests.Fakes;

namespace Vigilo.Tests.Dashboard;

public sealed class DashboardCardsTests
{
    private static readonly DashboardLayout Layout = DashboardLayout.Resolve(DashboardCatalog.Full());

    private static FakeSeries Typical() => new FakeSeries()
        .Set(Layout.CpuLoad, 10, 18.4f)
        .Set(Layout.CpuTemp, 54.4f)
        .Set(Layout.CpuClocks[0], 4700)
        .Set(Layout.CpuClocks[1], 4900)
        .Set(Layout.CpuPower, 42.6f)
        .Set(Layout.GpuTemp, 61f)
        .Set(Layout.GpuLoad, 34f)
        .Set(Layout.GpuClock, 1920f)
        .Set(Layout.GpuPower, 115f)
        .Set(Layout.VramUsed, 6246f)
        .Set(Layout.VramTotal, 12282f)
        .Set(Layout.RamUsed, 14.2f)
        .Set(Layout.RamAvailable, 17.6f)
        .Set(Layout.RamLoad, 44.6f)
        .Set(Layout.DiskActive, 3f)
        .Set(Layout.DiskRead, 1_200_000f)
        .Set(Layout.DiskWrite, 450_000f)
        .Set(Layout.NetDown, 6_100_000f / 8f)
        .Set(Layout.NetUp, 800_000f / 8f);

    [Fact]
    public void Six_cards_are_built_in_design_order()
    {
        var cards = DashboardCards.Build(Layout, Typical());
        Assert.Equal(["CPU", "GPU", "VRAM", "RAM", "Disk", "Ağ"], cards.Select(c => c.Title));
    }

    [Fact]
    public void Card_texts_use_Turkish_format()
    {
        var c = DashboardCards.Build(Layout, Typical());

        Assert.Equal(("18", "%", "4,8 GHz", "54 °C · 43 W"), (c[0].Value, c[0].Unit, c[0].Corner, c[0].Sub));
        Assert.Equal(("61", "°C", "Yük %34", "1.920 MHz · 115 W"), (c[1].Value, c[1].Unit, c[1].Corner, c[1].Sub));
        Assert.Equal(("6,1", "/ 12 GB", "%51"), (c[2].Value, c[2].Unit, c[2].Corner));
        Assert.Equal(("14,2", "/ 32 GB", "%45", "Kullanılabilir 17,6 GB"), (c[3].Value, c[3].Unit, c[3].Corner, c[3].Sub));
        Assert.Equal(("3", "Oku 1,2 · Yaz 0,5 MB/s"), (c[4].Value, c[4].Sub));
        Assert.Equal(("6,1", "↑ 0,8 Mbit/s"), (c[5].Value, c[5].Sub));
    }

    [Fact]
    public void Shows_dash_and_does_not_crash_without_sensor()
    {
        var c = DashboardCards.Build(new DashboardLayout(), new FakeSeries());
        Assert.All(c, card => Assert.Equal("–", card.Value));
        Assert.Equal("", c[0].Corner);
        Assert.Equal("", c[0].Sub);
    }

    [Theory]
    [InlineData(74f, false)]
    [InlineData(75f, true)]
    [InlineData(90f, true)]
    public void Hot_GPU_card_is_highlighted(float temp, bool warm)
    {
        var data = Typical().Set(Layout.GpuTemp, temp);
        Assert.Equal(warm, DashboardCards.Build(Layout, data)[1].Warm);
    }

    [Fact]
    public void Core_clock_average_skips_unreadable_values()
    {
        var data = new FakeSeries().Set(2, 4000).Set(3, float.NaN);
        Assert.Equal(4000, DashboardCards.AverageOf([2, 3, -1], data));
        Assert.True(double.IsNaN(DashboardCards.AverageOf([], data)));
    }
}
