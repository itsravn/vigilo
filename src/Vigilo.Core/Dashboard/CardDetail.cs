using Vigilo.Core.Sampling;

namespace Vigilo.Core.Dashboard;

public enum CardKind
{
    Cpu = 0,
    Gpu = 1,
    Vram = 2,
    Ram = 3,
    Disk = 4,
    Network = 5,
}

/// <summary>One metric box inside the card detail view.</summary>
public sealed record DetailMetric(string Label, string Value, string? Sub = null);

/// <summary>All formatted data shown when a user clicks one of the 6 dashboard cards.</summary>
public sealed record CardDetailModel(
    CardKind Kind,
    string Title,
    string Subtitle,
    int ChartSeries,
    float ChartMin,
    float ChartMax,
    bool Warm,
    IReadOnlyList<DetailMetric> Metrics);

/// <summary>Builds detail view metrics from live + 10-minute RingBuffer stats.</summary>
public static class CardDetail
{
    private const double BytesToMbit = 8.0 / 1_000_000.0;

    public static CardDetailModel Build(CardKind kind, DashboardLayout layout, ISeriesReader data)
    {
        ArgumentNullException.ThrowIfNull(layout);
        ArgumentNullException.ThrowIfNull(data);
        return kind switch
        {
            CardKind.Cpu => BuildCpu(layout, data),
            CardKind.Gpu => BuildGpu(layout, data),
            CardKind.Vram => BuildVram(layout, data),
            CardKind.Ram => BuildRam(layout, data),
            CardKind.Disk => BuildDisk(layout, data),
            _ => BuildNetwork(layout, data),
        };
    }

    public static string FormatMemory(double mb) =>
        mb >= 1024 ? TrFormat.Number(mb / 1024.0, 1) + " GB" : TrFormat.Number(mb, 0) + " MB";

    private static CardDetailModel BuildCpu(DashboardLayout layout, ISeriesReader data)
    {
        var load = Stats(layout.CpuLoad, data);
        var temp = Stats(layout.CpuTemp, data);
        double clockMhz = DashboardCards.AverageOf(layout.CpuClocks, data);
        float power = Latest(layout.CpuPower, data);
        bool warm = TrayIndicator.LevelOf(IconMetric.CpuTemp, temp.Last) >= IndicatorLevel.Hot;
        return new CardDetailModel(
            CardKind.Cpu,
            "CPU",
            layout.CpuName.Length > 0 ? layout.CpuName : "İşlemci",
            layout.CpuLoad,
            0,
            100,
            warm,
            [
                new("Yük", load.Count == 0 ? TrFormat.Missing : TrFormat.Percent(load.Last), RangePercent(load)),
                new("Sıcaklık", temp.Count == 0 ? TrFormat.Missing : TrFormat.Number(temp.Last, 0) + " °C", RangeUnit(temp, "°C", 0)),
                new("Ortalama saat", double.IsNaN(clockMhz) ? TrFormat.Missing : TrFormat.Number(clockMhz / 1000.0, 2) + " GHz"),
                new("Güç", float.IsNaN(power) ? TrFormat.Missing : TrFormat.Number(power, 0) + " W"),
            ]);
    }

    private static CardDetailModel BuildGpu(DashboardLayout layout, ISeriesReader data)
    {
        var temp = Stats(layout.GpuTemp, data);
        var load = Stats(layout.GpuLoad, data);
        float clock = Latest(layout.GpuClock, data);
        float power = Latest(layout.GpuPower, data);
        bool warm = TrayIndicator.LevelOf(IconMetric.GpuTemp, temp.Last) >= IndicatorLevel.Hot;
        return new CardDetailModel(
            CardKind.Gpu,
            "GPU",
            layout.GpuName.Length > 0 ? layout.GpuName : "Ekran kartı",
            layout.GpuTemp,
            30,
            100,
            warm,
            [
                new("Sıcaklık", temp.Count == 0 ? TrFormat.Missing : TrFormat.Number(temp.Last, 0) + " °C", RangeUnit(temp, "°C", 0)),
                new("Yük", load.Count == 0 ? TrFormat.Missing : TrFormat.Percent(load.Last), RangePercent(load)),
                new("Çekirdek saati", float.IsNaN(clock) ? TrFormat.Missing : TrFormat.Number(clock, 0) + " MHz"),
                new("Güç", float.IsNaN(power) ? TrFormat.Missing : TrFormat.Number(power, 0) + " W"),
            ]);
    }

    private static CardDetailModel BuildVram(DashboardLayout layout, ISeriesReader data)
    {
        var used = Stats(layout.VramUsed, data);
        float total = Latest(layout.VramTotal, data);
        float gpuLoad = Latest(layout.GpuLoad, data);
        string pct = used.Count == 0 || float.IsNaN(total) || total <= 0
            ? TrFormat.Missing
            : TrFormat.Percent(used.Last * 100.0 / total);
        string? usedRange = used.Count == 0
            ? null
            : "10 dk: " + TrFormat.Compact(used.Min / 1024.0) + " / " + TrFormat.Compact(used.Average / 1024.0) + " / " + TrFormat.Compact(used.Max / 1024.0) + " GB";
        return new CardDetailModel(
            CardKind.Vram,
            "VRAM",
            layout.GpuName.Length > 0 ? layout.GpuName : "Ayrılmış ekran kartı belleği",
            layout.VramUsed,
            0,
            float.IsNaN(total) ? float.NaN : total,
            false,
            [
                new("Kullanılan", used.Count == 0 ? TrFormat.Missing : TrFormat.Compact(used.Last / 1024.0) + " GB", usedRange),
                new("Toplam", float.IsNaN(total) ? TrFormat.Missing : TrFormat.Number(Math.Round(total / 1024.0), 0) + " GB"),
                new("Doluluk", pct),
                new("GPU yükü", float.IsNaN(gpuLoad) ? TrFormat.Missing : TrFormat.Percent(gpuLoad)),
            ]);
    }

    private static CardDetailModel BuildRam(DashboardLayout layout, ISeriesReader data)
    {
        float used = Latest(layout.RamUsed, data);
        float avail = Latest(layout.RamAvailable, data);
        double total = used + avail;
        var load = Stats(layout.RamLoad, data);
        return new CardDetailModel(
            CardKind.Ram,
            "RAM",
            double.IsNaN(total) ? "Fiziksel bellek" : TrFormat.Number(Math.Round(total), 0) + " GB fiziksel bellek",
            layout.RamLoad,
            0,
            100,
            false,
            [
                new("Kullanılan", float.IsNaN(used) ? TrFormat.Missing : TrFormat.Number(used, 1) + " GB"),
                new("Kullanılabilir", float.IsNaN(avail) ? TrFormat.Missing : TrFormat.Number(avail, 1) + " GB"),
                new("Doluluk", load.Count == 0 ? TrFormat.Missing : TrFormat.Percent(load.Last), RangePercent(load)),
                new("Toplam", double.IsNaN(total) ? TrFormat.Missing : TrFormat.Number(Math.Round(total), 0) + " GB"),
            ]);
    }

    private static CardDetailModel BuildDisk(DashboardLayout layout, ISeriesReader data)
    {
        var active = Stats(layout.DiskActive, data);
        var read = Stats(layout.DiskRead, data);
        var write = Stats(layout.DiskWrite, data);
        return new CardDetailModel(
            CardKind.Disk,
            "Disk",
            "Tüm diskler (anlık etkinlik ve hız)",
            layout.DiskActive,
            0,
            100,
            false,
            [
                new("Etkin süre", active.Count == 0 ? TrFormat.Missing : TrFormat.Percent(active.Last), RangePercent(active)),
                new("Okuma", read.Count == 0 ? TrFormat.Missing : TrFormat.Compact(read.Last / 1_000_000.0) + " MB/s",
                    read.Count == 0 ? null : "10 dk en çok " + TrFormat.Compact(read.Max / 1_000_000.0) + " MB/s"),
                new("Yazma", write.Count == 0 ? TrFormat.Missing : TrFormat.Compact(write.Last / 1_000_000.0) + " MB/s",
                    write.Count == 0 ? null : "10 dk en çok " + TrFormat.Compact(write.Max / 1_000_000.0) + " MB/s"),
            ]);
    }

    private static CardDetailModel BuildNetwork(DashboardLayout layout, ISeriesReader data)
    {
        var down = Stats(layout.NetDown, data);
        var up = Stats(layout.NetUp, data);
        return new CardDetailModel(
            CardKind.Network,
            "Ağ",
            "Fiziksel ağ arayüzleri",
            layout.NetDown,
            0,
            float.NaN,
            false,
            [
                new("İndirme ↓", down.Count == 0 ? TrFormat.Missing : TrFormat.Compact(down.Last * BytesToMbit) + " Mbit/s",
                    down.Count == 0 ? null : "10 dk ort " + TrFormat.Compact(down.Average * BytesToMbit) + " · en çok " + TrFormat.Compact(down.Max * BytesToMbit)),
                new("Yükleme ↑", up.Count == 0 ? TrFormat.Missing : TrFormat.Compact(up.Last * BytesToMbit) + " Mbit/s",
                    up.Count == 0 ? null : "10 dk ort " + TrFormat.Compact(up.Average * BytesToMbit) + " · en çok " + TrFormat.Compact(up.Max * BytesToMbit)),
            ]);
    }

    private static float Latest(int index, ISeriesReader data) => index < 0 ? float.NaN : data.Latest(index);

    private static SeriesStats Stats(int index, ISeriesReader data) => index < 0 ? SeriesStats.Empty : data.Stats(index);

    private static string? RangePercent(SeriesStats s) =>
        s.Count == 0 ? null : "10 dk: %" + TrFormat.Number(Math.Round(s.Min), 0) + " / %" + TrFormat.Number(Math.Round(s.Average), 0) + " / %" + TrFormat.Number(Math.Round(s.Max), 0);

    private static string? RangeUnit(SeriesStats s, string unit, int decimals) =>
        s.Count == 0 ? null : "10 dk: " + TrFormat.Number(s.Min, decimals) + " / " + TrFormat.Number(s.Average, decimals) + " / " + TrFormat.Number(s.Max, decimals) + " " + unit;
}
