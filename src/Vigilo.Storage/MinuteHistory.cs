using Microsoft.Data.Sqlite;
using Vigilo.Core.Health;

namespace Vigilo.Storage;

/// <summary>Reads load and temperature pairs from the per-minute aggregates (samples_min).</summary>
public static class MinuteHistory
{
    /// <summary>
    /// Minutes in [from, to), oldest first. Both sensors must have a row for that hour; minutes without one are skipped.
    /// Read hour by hour; the whole range is never loaded into memory. Empty if a sensor is not found.
    /// </summary>
    public static IEnumerable<MinutePoint> LoadTempPairs(SqliteConnection connection, string loadKey, string tempKey, long fromUnix, long toUnix)
    {
        ArgumentNullException.ThrowIfNull(connection);
        using var cmd = connection.CreateCommand();
        cmd.CommandText = """
            SELECT l.hour_ts, l.data, t.data
            FROM samples_min l
            JOIN samples_min t ON t.hour_ts = l.hour_ts
                AND t.sensor_id = (SELECT id FROM sensors WHERE key = $t)
            WHERE l.sensor_id = (SELECT id FROM sensors WHERE key = $l)
                AND l.hour_ts >= $from AND l.hour_ts < $to
            ORDER BY l.hour_ts;
            """;
        cmd.Parameters.AddWithValue("$l", loadKey);
        cmd.Parameters.AddWithValue("$t", tempKey);
        cmd.Parameters.AddWithValue("$from", RawReader.FloorTo(fromUnix, 3600));
        cmd.Parameters.AddWithValue("$to", toUnix);
        // Two buffers are reused so no new array is allocated per row (~1,700 blobs in 35 days).
        byte[] load = [];
        byte[] temp = [];
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            long hour = reader.GetInt64(0);
            int loadLen = ReadInto(reader, 1, ref load);
            int tempLen = ReadInto(reader, 2, ref temp);
            int minutes = Math.Min(loadLen, tempLen) / sizeof(float) / 3;
            for (int m = 0; m < minutes; m++)
            {
                long ts = hour + (m * 60L);
                if (ts < fromUnix || ts >= toUnix)
                {
                    continue;
                }

                float loadAvg = SampleCodec.ReadFloat(load, m * 3);
                float tempAvg = SampleCodec.ReadFloat(temp, m * 3);
                if (float.IsNaN(loadAvg) || float.IsNaN(tempAvg))
                {
                    continue;
                }

                yield return new MinutePoint(ts, loadAvg, SampleCodec.ReadFloat(load, (m * 3) + 1), tempAvg);
            }
        }
    }

    private static int ReadInto(SqliteDataReader reader, int ordinal, ref byte[] buffer)
    {
        int length = (int)reader.GetBytes(ordinal, 0, null, 0, 0);
        if (buffer.Length < length)
        {
            buffer = new byte[length];
        }

        return (int)reader.GetBytes(ordinal, 0, buffer, 0, length);
    }
}
