using Vigilo.Core.Sampling;
namespace Vigilo.Core.Dashboard;

/// <summary>A value that can be shown on the tray icon.</summary>
public enum IconMetric
{
    GpuTemp = 0,
    CpuTemp,
    GpuLoad,
    CpuLoad,
}

public enum IndicatorLevel
{
    NoData = 0,
    Normal,
    Hot,
    Critical,
}

/// <summary>Text and color of the tray icon. Thresholds are assumptions for now (design: 75 / 85 °C).</summary>
public readonly record struct TrayIndicator(string Text, IndicatorLevel Level, IconMetric Metric)
{
    public static readonly TrayIndicator NoData = new("–", IndicatorLevel.NoData, IconMetric.GpuTemp);

    public static IndicatorLevel LevelOf(IconMetric metric, float value)
    {
        if (float.IsNaN(value))
        {
            return IndicatorLevel.NoData;
        }

        (float hot, float critical) = metric switch
        {
            IconMetric.GpuTemp or IconMetric.CpuTemp => (75f, 85f),
            _ => (80f, 95f),
        };

        return value >= critical ? IndicatorLevel.Critical
            : value >= hot ? IndicatorLevel.Hot
            : IndicatorLevel.Normal;
    }

    public static int IndexOf(DashboardLayout layout, IconMetric metric)
    {
        ArgumentNullException.ThrowIfNull(layout);
        return metric switch
        {
            IconMetric.GpuTemp => layout.GpuTemp,
            IconMetric.CpuTemp => layout.CpuTemp,
            IconMetric.GpuLoad => layout.GpuLoad,
            _ => layout.CpuLoad,
        };
    }

    /// <summary>
    /// Shows the chosen value; if that sensor is missing (e.g. CPU temperature in limited mode) it falls back to GPU
    /// temperature, CPU temperature and CPU load in that order. "–" if none exists.
    /// </summary>
    public static TrayIndicator From(DashboardLayout layout, ISeriesReader data, IconMetric preferred)
    {
        ArgumentNullException.ThrowIfNull(data);
        foreach (var metric in (ReadOnlySpan<IconMetric>)[preferred, IconMetric.GpuTemp, IconMetric.CpuTemp, IconMetric.CpuLoad])
        {
            int index = IndexOf(layout, metric);
            float value = index < 0 ? float.NaN : data.Latest(index);
            if (!float.IsNaN(value))
            {
                int rounded = (int)Math.Round(Math.Clamp(value, 0, 999));
                return new TrayIndicator(rounded.ToString(System.Globalization.CultureInfo.InvariantCulture), LevelOf(metric, value), metric);
            }
        }

        return NoData;
    }

    /// <summary>If the sample is older than this many seconds (collector stuck, sleep), no value is shown.</summary>
    public const int StaleAfterSeconds = 10;

    /// <summary>The state shown on the icon: "–" if paused or the data is stale.</summary>
    public static TrayIndicator Current(DashboardLayout layout, ISeriesReader data, IconMetric preferred, bool paused, long sampleAgeSeconds) =>
        paused || sampleAgeSeconds > StaleAfterSeconds || sampleAgeSeconds < -StaleAfterSeconds
            ? NoData
            : From(layout, data, preferred);

    /// <summary>Tooltip text of the icon: "Vigilo · GPU sıcaklığı 61 °C" / "Vigilo · CPU yükü %18".</summary>
    public static string Tooltip(TrayIndicator indicator, bool paused)
    {
        if (paused)
        {
            return "Vigilo · duraklatıldı";
        }

        if (indicator.Level == IndicatorLevel.NoData)
        {
            return "Vigilo · veri yok";
        }

        string unit = MetricUnit(indicator.Metric);
        string value = unit == "%" ? "%" + indicator.Text : indicator.Text + " " + unit;
        return "Vigilo · " + MetricLabel(indicator.Metric) + " " + value;
    }

    public static string MetricLabel(IconMetric metric) => metric switch
    {
        IconMetric.GpuTemp => "GPU sıcaklığı",
        IconMetric.CpuTemp => "CPU sıcaklığı",
        IconMetric.GpuLoad => "GPU yükü",
        _ => "CPU yükü",
    };

    public static string MetricUnit(IconMetric metric) =>
        metric is IconMetric.GpuTemp or IconMetric.CpuTemp ? "°C" : "%";
}
