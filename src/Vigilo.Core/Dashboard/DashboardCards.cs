using Vigilo.Core.Sampling;
namespace Vigilo.Core.Dashboard;

/// <summary>One card in the panel. Series = sensor index of the mini chart; scale SeriesMin–SeriesMax (NaN = automatic).</summary>
public sealed record DashboardCard(
    string Title,
    string Corner,
    string Value,
    string Unit,
    string Sub,
    int Series,
    float SeriesMin,
    float SeriesMax,
    bool Warm);

/// <summary>Builds the card texts. The UI only draws these texts; formatting rules live here and are tested.</summary>
public static class DashboardCards
{
    private const double BytesToMbit = 8.0 / 1_000_000.0;

    public static IReadOnlyList<DashboardCard> Build(DashboardLayout layout, ISeriesReader data)
    {
        ArgumentNullException.ThrowIfNull(layout);
        ArgumentNullException.ThrowIfNull(data);
        float L(int i) => i < 0 ? float.NaN : data.Latest(i);

        // CPU
        double clockMhz = AverageOf(layout.CpuClocks, data);
        var cpu = new DashboardCard(
            "CPU",
            double.IsNaN(clockMhz) ? "" : TrFormat.Number(clockMhz / 1000.0, 1) + " GHz",
            Round(L(layout.CpuLoad)),
            "%",
            JoinDot(WithUnit(L(layout.CpuTemp), "°C", 0), WithUnit(L(layout.CpuPower), "W", 0)),
            layout.CpuLoad,
            0,
            100,
            TrayIndicator.LevelOf(IconMetric.CpuTemp, L(layout.CpuTemp)) >= IndicatorLevel.Hot);

        // GPU
        float gpuTemp = L(layout.GpuTemp);
        var gpu = new DashboardCard(
            "GPU",
            float.IsNaN(L(layout.GpuLoad)) ? "" : "Yük " + TrFormat.Percent(L(layout.GpuLoad)),
            Round(gpuTemp),
            "°C",
            JoinDot(WithUnit(L(layout.GpuClock), "MHz", 0), WithUnit(L(layout.GpuPower), "W", 0)),
            layout.GpuTemp,
            30,
            100,
            TrayIndicator.LevelOf(IconMetric.GpuTemp, gpuTemp) >= IndicatorLevel.Hot);

        // VRAM (LHM MB verir)
        float vramUsed = L(layout.VramUsed);
        float vramTotal = L(layout.VramTotal);
        var vram = new DashboardCard(
            "VRAM",
            float.IsNaN(vramUsed) || float.IsNaN(vramTotal) || vramTotal <= 0 ? "" : TrFormat.Percent(vramUsed * 100.0 / vramTotal),
            float.IsNaN(vramUsed) ? TrFormat.Missing : TrFormat.Compact(vramUsed / 1024.0),
            float.IsNaN(vramTotal) ? "GB" : "/ " + TrFormat.Number(Math.Round(vramTotal / 1024.0), 0) + " GB",
            "Ayrılmış bellek",
            layout.VramUsed,
            0,
            float.IsNaN(vramTotal) ? float.NaN : vramTotal,
            false);

        // RAM (LHM GB verir)
        float ramUsed = L(layout.RamUsed);
        float ramAvail = L(layout.RamAvailable);
        double ramTotal = ramUsed + ramAvail;
        var ram = new DashboardCard(
            "RAM",
            float.IsNaN(L(layout.RamLoad)) ? "" : TrFormat.Percent(L(layout.RamLoad)),
            float.IsNaN(ramUsed) ? TrFormat.Missing : TrFormat.Number(ramUsed, 1),
            double.IsNaN(ramTotal) ? "GB" : "/ " + TrFormat.Number(Math.Round(ramTotal), 0) + " GB",
            float.IsNaN(ramAvail) ? "" : "Kullanılabilir " + TrFormat.Number(ramAvail, 1) + " GB",
            layout.RamLoad,
            0,
            100,
            false);

        // Disk (PDH B/s)
        var disk = new DashboardCard(
            "Disk",
            "Tümü",
            Round(L(layout.DiskActive)),
            "% etkin",
            "Oku " + Rate(L(layout.DiskRead)) + " · Yaz " + Rate(L(layout.DiskWrite)) + " MB/s",
            layout.DiskActive,
            0,
            100,
            false);

        // Network (PDH B/s → Mbit/s)
        float down = L(layout.NetDown);
        float up = L(layout.NetUp);
        var net = new DashboardCard(
            "Ağ",
            "Tümü",
            float.IsNaN(down) ? TrFormat.Missing : TrFormat.Compact(down * BytesToMbit),
            "Mbit/s ↓",
            "↑ " + (float.IsNaN(up) ? TrFormat.Missing : TrFormat.Compact(up * BytesToMbit)) + " Mbit/s",
            layout.NetDown,
            0,
            float.NaN,
            false);

        return [cpu, gpu, vram, ram, disk, net];
    }

    internal static double AverageOf(int[] indexes, ISeriesReader data)
    {
        double sum = 0;
        int count = 0;
        foreach (int i in indexes)
        {
            float v = data.Latest(i);
            if (!float.IsNaN(v))
            {
                sum += v;
                count++;
            }
        }

        return count == 0 ? double.NaN : sum / count;
    }

    private static string Round(float value) => float.IsNaN(value) ? TrFormat.Missing : TrFormat.Number(Math.Round(value), 0);

    private static string Rate(float bytesPerSecond) =>
        float.IsNaN(bytesPerSecond) ? TrFormat.Missing : TrFormat.Compact(bytesPerSecond / 1_000_000.0);

    private static string WithUnit(float value, string unit, int decimals) =>
        float.IsNaN(value) ? "" : TrFormat.Number(value, decimals) + " " + unit;

    private static string JoinDot(string a, string b) =>
        a.Length == 0 ? b : b.Length == 0 ? a : a + " · " + b;
}
