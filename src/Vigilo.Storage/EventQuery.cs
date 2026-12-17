using Microsoft.Data.Sqlite;
using Vigilo.Core.Health;

namespace Vigilo.Storage;

/// <summary>Health event queries (panel: read-only connection; session summary: writer connection).</summary>
public static class EventQuery
{
    /// <summary>Events in [since, ∞), newest first, at most <paramref name="limit"/>. Corrupt rows are skipped.</summary>
    public static IReadOnlyList<HealthEvent> Recent(SqliteConnection connection, long sinceUnix, int limit)
    {
        ArgumentNullException.ThrowIfNull(connection);
        var list = new List<HealthEvent>();
        using var cmd = connection.CreateCommand();
        cmd.CommandText = """
            SELECT e.ts, e.end_ts, e.kind, e.severity, e.rule_key, s.key, e.value, e.reference, e.message
            FROM events e LEFT JOIN sensors s ON s.id = e.sensor_id
            WHERE e.ts >= $since AND e.rule_key IS NOT NULL
            ORDER BY e.ts DESC, e.id DESC LIMIT $n;
            """;
        cmd.Parameters.AddWithValue("$since", sinceUnix);
        cmd.Parameters.AddWithValue("$n", limit);
        using var r = cmd.ExecuteReader();
        while (r.Read())
        {
            var severity = (HealthSeverity)r.GetInt32(3);
            if (!Enum.TryParse<HealthKind>(r.GetString(2), out var kind) || !Enum.IsDefined(kind) || !Enum.IsDefined(severity))
            {
                continue;
            }

            list.Add(new HealthEvent(
                r.GetInt64(0), r.IsDBNull(1) ? null : r.GetInt64(1), kind, severity, r.GetString(4),
                r.IsDBNull(5) ? null : r.GetString(5),
                r.IsDBNull(6) ? float.NaN : (float)r.GetDouble(6),
                r.IsDBNull(7) ? float.NaN : (float)r.GetDouble(7),
                r.GetString(8)));
        }

        return list;
    }

    /// <summary>Number of events of a given kind starting in [from, to] (e.g. slowdowns during a session).</summary>
    public static int Count(SqliteConnection connection, HealthKind kind, long fromUnix, long toUnix)
    {
        ArgumentNullException.ThrowIfNull(connection);
        using var cmd = connection.CreateCommand();
        cmd.CommandText = "SELECT COUNT(*) FROM events WHERE kind = $k AND ts >= $f AND ts <= $t;";
        cmd.Parameters.AddWithValue("$k", kind.ToString());
        cmd.Parameters.AddWithValue("$f", fromUnix);
        cmd.Parameters.AddWithValue("$t", toUnix);
        return (int)(long)cmd.ExecuteScalar()!;
    }
}
