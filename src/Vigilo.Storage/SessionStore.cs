using Microsoft.Data.Sqlite;
using Vigilo.Core.Sessions;

namespace Vigilo.Storage;

/// <summary>
/// Game sessions. Writes go through the writer connection (StorageWorker thread); <see cref="Recent"/> uses the panel's
/// read-only connection. A row with end_ts NULL is opened at session start and closed with the summary at the end.
/// </summary>
public static class SessionStore
{
    public static long Begin(VigiloDatabase db, long startTs, string? process)
    {
        ArgumentNullException.ThrowIfNull(db);
        using var cmd = db.Connection.CreateCommand();
        cmd.CommandText = "INSERT INTO sessions(start_ts, process_name) VALUES($s, $p); SELECT last_insert_rowid();";
        cmd.Parameters.AddWithValue("$s", startTs);
        cmd.Parameters.AddWithValue("$p", (object?)process ?? DBNull.Value);
        return (long)cmd.ExecuteScalar()!;
    }

    public static void End(VigiloDatabase db, long id, SessionSummary s)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(s);
        using var cmd = db.Connection.CreateCommand();
        cmd.CommandText = """
            UPDATE sessions SET end_ts = $e, cpu_temp_avg = $ct, cpu_temp_max = $cm, cpu_load_avg = $cl,
                gpu_temp_avg = $gt, gpu_temp_max = $gm, gpu_load_avg = $gl, throttles = $th, incomplete = $inc
            WHERE id = $id;
            """;
        cmd.Parameters.AddWithValue("$id", id);
        cmd.Parameters.AddWithValue("$e", s.End);
        cmd.Parameters.AddWithValue("$ct", Db(s.CpuTempAvg));
        cmd.Parameters.AddWithValue("$cm", Db(s.CpuTempMax));
        cmd.Parameters.AddWithValue("$cl", Db(s.CpuLoadAvg));
        cmd.Parameters.AddWithValue("$gt", Db(s.GpuTempAvg));
        cmd.Parameters.AddWithValue("$gm", Db(s.GpuTempMax));
        cmd.Parameters.AddWithValue("$gl", Db(s.GpuLoadAvg));
        cmd.Parameters.AddWithValue("$th", s.Throttles);
        cmd.Parameters.AddWithValue("$inc", s.Incomplete ? 1 : 0);
        cmd.ExecuteNonQuery();
    }

    /// <summary>Closes rows left open without a summary if the app closed during a session (crash, shutdown).</summary>
    public static int CloseOrphans(VigiloDatabase db, long nowUnix)
    {
        ArgumentNullException.ThrowIfNull(db);
        using var cmd = db.Connection.CreateCommand();
        // End: the last raw sample after the session start (the last moment the app was running), capped at $now.
        cmd.CommandText = """
            UPDATE sessions SET incomplete = 1, end_ts = MAX(start_ts, MIN($now,
                COALESCE((SELECT MAX(r.ts) FROM samples_raw r WHERE r.ts >= sessions.start_ts), sessions.start_ts)))
            WHERE end_ts IS NULL;
            """;
        cmd.Parameters.AddWithValue("$now", nowUnix);
        return cmd.ExecuteNonQuery();
    }

    /// <summary>Recent finished sessions, newest first.</summary>
    public static IReadOnlyList<SessionSummary> Recent(SqliteConnection connection, int limit)
    {
        ArgumentNullException.ThrowIfNull(connection);
        var list = new List<SessionSummary>();
        using var cmd = connection.CreateCommand();
        cmd.CommandText = """
            SELECT start_ts, end_ts, process_name, cpu_temp_avg, cpu_temp_max, cpu_load_avg, gpu_temp_avg, gpu_temp_max,
                   gpu_load_avg, throttles, incomplete
            FROM sessions WHERE end_ts IS NOT NULL ORDER BY start_ts DESC LIMIT $n;
            """;
        cmd.Parameters.AddWithValue("$n", limit);
        using var r = cmd.ExecuteReader();
        while (r.Read())
        {
            list.Add(new SessionSummary(
                r.GetInt64(0), r.GetInt64(1), r.IsDBNull(2) ? null : r.GetString(2),
                F(r, 3), F(r, 4), F(r, 5), F(r, 6), F(r, 7), F(r, 8), r.GetInt32(9), r.GetInt32(10) != 0));
        }

        return list;
    }

    private static object Db(float v) => float.IsNaN(v) ? DBNull.Value : v;

    private static float F(SqliteDataReader r, int i) => r.IsDBNull(i) ? float.NaN : (float)r.GetDouble(i);
}
