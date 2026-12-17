using Microsoft.Data.Sqlite;
using Vigilo.Core.Health;
using Vigilo.Core.Sessions;

namespace Vigilo.Storage;

/// <summary>Panelin "Geçmiş" görünümündeki zaman aralıkları.</summary>
public enum HistoryRange
{
    Day,
    Week,
    Month,
}

/// <summary>Bir grafiğin seyreltilmiş değerleri: eşit zaman kovaları, eskiden yeniye; verisiz kova NaN.</summary>
public sealed record HistorySeries(string? Key, float[] Values, float Peak)
{
    public bool HasData => !float.IsNaN(Peak);
}

/// <summary>Geçmiş görünümünün tek seferde yüklenen verisi.</summary>
public sealed record PanelHistoryData(
    IReadOnlyList<HistorySeries> Series,
    IReadOnlyList<SessionSummary> Sessions,
    IReadOnlyList<HealthEvent> Events);

/// <summary>
/// Geçmiş görünümünün sorguları. Panel açıkken, kullanıcı görünümü açınca bir kez ve UI dışında çalışır
/// (salt okunur bağlantı); örnekleme döngüsüne dokunmaz.
/// </summary>
public static class PanelHistory
{
    public const int Buckets = 120;
    public const int SessionLimit = 5;
    public const int EventLimit = 50;

    /// <summary>Olaylar her zaman son 30 günden listelenir (aralık seçiminden bağımsız).</summary>
    public static readonly TimeSpan EventWindow = TimeSpan.FromDays(30);

    public static TimeSpan Span(HistoryRange range) => range switch
    {
        HistoryRange.Week => TimeSpan.FromDays(7),
        HistoryRange.Month => TimeSpan.FromDays(30),
        _ => TimeSpan.FromHours(24),
    };

    /// <param name="keys">Grafik başına sensör anahtarı; null olan grafik boş döner.</param>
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
    /// Noktaları sabit sayıda eşit kovaya dağıtır (kova ortalaması; boş kova NaN ki grafikte boşluk görünsün).
    /// Peak: aralıktaki en yüksek değer (kova ortalamasında kaybolmasın diye ayrıca).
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
