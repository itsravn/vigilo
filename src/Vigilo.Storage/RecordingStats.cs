using Microsoft.Data.Sqlite;

namespace Vigilo.Storage;

/// <summary>Recording continuity: the longest uninterrupted recording period in the database.</summary>
/// <param name="LongestRunHours">The longest period where two consecutive ticks are at most <c>maxGapSeconds</c> apart.</param>
/// <param name="RawSpanHours">Time between the first and last raw sample.</param>
public sealed record RecordingStats(double LongestRunHours, double RawSpanHours, long RawRows);

public static class RecordingStatsQuery
{
    /// <summary>
    /// Scans the raw table (ts = rowid, at most 7 days ≈ 300k rows) in order. Only called in the self-test.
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
