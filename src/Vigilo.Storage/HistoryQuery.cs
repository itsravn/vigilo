using Microsoft.Data.Sqlite;

namespace Vigilo.Storage;

public enum HistoryResolution
{
    Raw,
    Minute,
    Hour,
}

public readonly record struct HistoryPoint(long Timestamp, float Average, float Minimum, float Maximum);

/// <summary>
/// Geçmiş görünümü sorguları. <see cref="VigiloDatabase.OpenReader"/> ile açılmış ayrı bir bağlantıyla çağrılmalıdır
/// (yazıcı bağlantısı StorageWorker'a aittir). Henüz özetlenmemiş son saatler ham veriden anında hesaplanır.
/// </summary>
public static class HistoryQuery
{
    /// <summary>Aralığın uzunluğuna ve verinin yaşına (saklama süresi) göre çözünürlük seçer.</summary>
    public static HistoryResolution ResolutionFor(long fromUnix, long toUnix, long nowUnix, RetentionPolicy policy)
    {
        ArgumentNullException.ThrowIfNull(policy);
        long range = toUnix - fromUnix;
        if (range <= 6 * 3600 && fromUnix >= nowUnix - (long)policy.Raw.TotalSeconds)
        {
            return HistoryResolution.Raw;
        }

        if (range <= 8 * 86_400 && fromUnix >= nowUnix - (long)policy.Minute.TotalSeconds)
        {
            return HistoryResolution.Minute;
        }

        return HistoryResolution.Hour;
    }

    public static IReadOnlyList<HistoryPoint> Load(
        SqliteConnection connection, string sensorKey, long fromUnix, long toUnix, long nowUnix, RetentionPolicy policy)
    {
        ArgumentNullException.ThrowIfNull(connection);
        var points = new List<HistoryPoint>();
        long? sensorId = SensorId(connection, sensorKey);
        if (sensorId is not long id || toUnix <= fromUnix)
        {
            return points;
        }

        var resolution = ResolutionFor(fromUnix, toUnix, nowUnix, policy);
        if (resolution == HistoryResolution.Raw)
        {
            RawReader.Scan(connection, fromUnix, toUnix, id, (_, ts, v) => points.Add(new HistoryPoint(ts, v, v, v)));
            return points;
        }

        // Özetlenmiş kısım tablodan, filigrandan sonrası ham veriden.
        long watermark = Math.Max(fromUnix, VigiloDatabase.GetMeta(connection, Maintenance.Watermark, fromUnix));
        long summarizedTo = Math.Min(toUnix, watermark);
        if (resolution == HistoryResolution.Minute)
        {
            LoadMinutes(connection, id, fromUnix, summarizedTo, points);
            AggregateRaw(connection, id, summarizedTo, toUnix, 60, points);
        }
        else
        {
            LoadHours(connection, id, fromUnix, summarizedTo, points);
            AggregateRaw(connection, id, summarizedTo, toUnix, 3600, points);
        }

        return points;
    }

    private static void LoadMinutes(SqliteConnection connection, long sensorId, long from, long to, List<HistoryPoint> points)
    {
        if (to <= from)
        {
            return;
        }

        using var cmd = connection.CreateCommand();
        cmd.CommandText = "SELECT hour_ts, data FROM samples_min WHERE sensor_id = $s AND hour_ts >= $from AND hour_ts < $to ORDER BY hour_ts;";
        cmd.Parameters.AddWithValue("$s", sensorId);
        cmd.Parameters.AddWithValue("$from", RawReader.FloorTo(from, 3600));
        cmd.Parameters.AddWithValue("$to", to);
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            long hour = reader.GetInt64(0);
            byte[] data = (byte[])reader.GetValue(1);
            int slots = Math.Min(60, SampleCodec.FloatCount(data) / 3);
            for (int m = 0; m < slots; m++)
            {
                long ts = hour + (m * 60);
                float avg = SampleCodec.ReadFloat(data, m * 3);
                if (ts < from || ts >= to || float.IsNaN(avg))
                {
                    continue;
                }

                points.Add(new HistoryPoint(ts, avg, SampleCodec.ReadFloat(data, (m * 3) + 1), SampleCodec.ReadFloat(data, (m * 3) + 2)));
            }
        }
    }

    private static void LoadHours(SqliteConnection connection, long sensorId, long from, long to, List<HistoryPoint> points)
    {
        if (to <= from)
        {
            return;
        }

        using var cmd = connection.CreateCommand();
        cmd.CommandText = "SELECT ts, avg, min, max FROM samples_hour WHERE ts >= $from AND ts < $to AND sensor_id = $s ORDER BY ts;";
        cmd.Parameters.AddWithValue("$s", sensorId);
        cmd.Parameters.AddWithValue("$from", from);
        cmd.Parameters.AddWithValue("$to", to);
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            points.Add(new HistoryPoint(
                reader.GetInt64(0), (float)reader.GetDouble(1), (float)reader.GetDouble(2), (float)reader.GetDouble(3)));
        }
    }

    private static void AggregateRaw(SqliteConnection connection, long sensorId, long from, long to, long bucket, List<HistoryPoint> points)
    {
        if (to <= from)
        {
            return;
        }

        var buckets = new SortedDictionary<long, RawReader.Accumulator>();
        RawReader.Scan(connection, from, to, sensorId, (_, ts, v) =>
        {
            long key = RawReader.FloorTo(ts, bucket);
            buckets.TryGetValue(key, out var acc);
            acc.Add(v);
            buckets[key] = acc;
        });

        foreach (var (ts, acc) in buckets)
        {
            points.Add(new HistoryPoint(ts, acc.Average, acc.Min, acc.Max));
        }
    }

    private static long? SensorId(SqliteConnection connection, string sensorKey)
    {
        using var cmd = connection.CreateCommand();
        cmd.CommandText = "SELECT id FROM sensors WHERE key = $key;";
        cmd.Parameters.AddWithValue("$key", sensorKey);
        return cmd.ExecuteScalar() as long?;
    }
}
