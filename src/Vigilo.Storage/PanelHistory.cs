using Microsoft.Data.Sqlite;
using Vigilo.Core.Health;
using Vigilo.Core.Sessions;

namespace Vigilo.Storage;

/// <summary>Time ranges of the panel's "Geçmiş" (History) view.</summary>
public enum HistoryRange
{
    Day,
    Week,
    Month,
}

/// <summary>Downsampled values of one chart: equal time buckets, oldest first; NaN for buckets without data.</summary>
public sealed record HistorySeries(string? Key, float[] Values, float Peak)
{
    public bool HasData => !float.IsNaN(Peak);
}

/// <summary>Data of the history view, loaded in one go.</summary>
public sealed record PanelHistoryData(
    IReadOnlyList<HistorySeries> Series,
    IReadOnlyList<SessionSummary> Sessions,
    IReadOnlyList<HealthEvent> Events);

/// <summary>
/// History view queries. Run once off the UI thread when the user opens the view while the panel is open
/// (read-only connection); never touches the sampling loop.
/// </summary>
public static class PanelHistory
{
    public const int Buckets = 120;
    public const int SessionLimit = 5;
    public const int EventLimit = 50;

    /// <summary>Events are always listed from the last 30 days (independent of the selected range).</summary>
    public static readonly TimeSpan EventWindow = TimeSpan.FromDays(30);

    public static TimeSpan Span(HistoryRange range) => range switch
    {
        HistoryRange.Week => TimeSpan.FromDays(7),
        HistoryRange.Month => TimeSpan.FromDays(30),
        _ => TimeSpan.FromHours(24),
    };

    /// <param name="keys">Sensor key per chart; a chart with null comes back empty.</param>
    public static PanelHistoryData Load(SqliteConnection connection, IReadOnlyList<string?> keys, HistoryRange range, long nowUnix, RetentionPolicy policy)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(keys);
        long from = nowUnix - (long)Span(range).TotalSeconds;
        var series = new List<HistorySeries>(keys.Count);
        foreach (var key in keys)
        {
            var points = key is null ? [] : HistoryQuery.Load(connection, key, from, nowUnix, nowUnix, policy);
            var (values, peak) = Bucket(points, from, nowUnix, Buckets);
            series.Add(new HistorySeries(key, values, peak));
        }

        return new PanelHistoryData(
            series,
            SessionStore.Recent(connection, SessionLimit),
            EventQuery.Recent(connection, nowUnix - (long)EventWindow.TotalSeconds, EventLimit));
    }

    /// <summary>
    /// Distributes points into a fixed number of equal buckets (bucket average; empty buckets are NaN so the chart shows a gap).
    /// Peak: the highest value in the range (kept separately so it is not lost in the bucket average).
    /// </summary>
    public static (float[] Values, float Peak) Bucket(IReadOnlyList<HistoryPoint> points, long fromUnix, long toUnix, int buckets)
    {
        ArgumentNullException.ThrowIfNull(points);
        ArgumentOutOfRangeException.ThrowIfLessThan(buckets, 1);
        var sums = new double[buckets];
        var counts = new int[buckets];
        float peak = float.NaN;
        double width = Math.Max(1, toUnix - fromUnix) / (double)buckets;
        foreach (var p in points)
        {
            if (p.Timestamp < fromUnix || p.Timestamp > toUnix || float.IsNaN(p.Average))
            {
                continue;
            }

            int b = Math.Clamp((int)((p.Timestamp - fromUnix) / width), 0, buckets - 1);
            sums[b] += p.Average;
            counts[b]++;
            float max = float.IsNaN(p.Maximum) ? p.Average : p.Maximum;
            peak = float.IsNaN(peak) ? max : Math.Max(peak, max);
        }

        var values = new float[buckets];
        for (int b = 0; b < buckets; b++)
        {
            values[b] = counts[b] == 0 ? float.NaN : (float)(sums[b] / counts[b]);
        }

        return (values, peak);
    }
}
