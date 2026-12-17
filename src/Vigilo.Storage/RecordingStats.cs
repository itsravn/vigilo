using Microsoft.Data.Sqlite;

namespace Vigilo.Storage;

/// <summary>Kayıt sürekliliği: veritabanındaki en uzun kesintisiz kayıt dönemi.</summary>
/// <param name="LongestRunHours">Ardışık iki tik arası en fazla <c>maxGapSeconds</c> olan en uzun dönem.</param>
/// <param name="RawSpanHours">İlk ve son ham örnek arası süre.</param>
public sealed record RecordingStats(double LongestRunHours, double RawSpanHours, long RawRows);

public static class RecordingStatsQuery
{
    /// <summary>
    /// Ham tabloyu (ts = rowid, en fazla 7 gün ≈ 300 bin satır) sırayla tarar. Yalnızca öz testte çağrılır.
    /// </summary>
    public static RecordingStats Load(SqliteConnection connection, long maxGapSeconds)
    {
        ArgumentNullException.ThrowIfNull(connection);
        using var cmd = connection.CreateCommand();
        cmd.CommandText = "SELECT ts FROM samples_raw ORDER BY ts";
        using var reader = cmd.ExecuteReader();
        long first = -1, previous = -1, runStart = -1, longest = 0, rows = 0;
        while (reader.Read())
        {
            long ts = reader.GetInt64(0);
            rows++;
            if (first < 0)
            {
                first = ts;
                runStart = ts;
            }
            else if (ts - previous > maxGapSeconds)
            {
                runStart = ts;
            }

            longest = Math.Max(longest, ts - runStart);
            previous = ts;
        }

        return rows == 0
            ? new RecordingStats(0, 0, 0)
            : new RecordingStats(longest / 3600.0, (previous - first) / 3600.0, rows);
    }
}
