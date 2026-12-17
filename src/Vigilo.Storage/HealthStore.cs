using Microsoft.Data.Sqlite;
using Vigilo.Core.Health;

namespace Vigilo.Storage;

/// <summary>
/// Sağlık olayları ve kural durumları. Yazıcı bağlantısını kullanır; yalnızca StorageWorker iş parçacığından çağrılır.
/// Olay türü metin, önem sayı olarak yazılır. Sensör anahtarı sensors tablosunda varsa sensor_id olarak bağlanır.
/// </summary>
public sealed class HealthStore(VigiloDatabase db)
{
    public const int NotifyPending = 0;
    public const int NotifyDone = 1;

    /// <summary>Olayları ve değişen durumları tek işlemde yazar; yarım kalırsa ikisi de yazılmaz.</summary>
    public void Save(HealthRunResult result)
    {
        ArgumentNullException.ThrowIfNull(result);
        if (result.Events.Count == 0 && result.States.Count == 0)
        {
            return;
        }

        var connection = db.Connection;
        using var tx = connection.BeginTransaction();
        foreach (var e in result.Events)
        {
            using var cmd = connection.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = """
                INSERT INTO events(ts, kind, severity, sensor_id, message, rule_key, end_ts, value, reference, notified)
                VALUES($ts, $kind, $sev, (SELECT id FROM sensors WHERE key = $skey), $msg, $rule, $end, $val, $ref, 0);
                """;
            cmd.Parameters.AddWithValue("$ts", e.Ts);
            cmd.Parameters.AddWithValue("$kind", e.Kind.ToString());
            cmd.Parameters.AddWithValue("$sev", (int)e.Severity);
            cmd.Parameters.AddWithValue("$skey", (object?)e.SensorKey ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$msg", e.Message);
            cmd.Parameters.AddWithValue("$rule", e.RuleKey);
            cmd.Parameters.AddWithValue("$end", (object?)e.EndTs ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$val", Real(e.Value));
            cmd.Parameters.AddWithValue("$ref", Real(e.Reference));
            cmd.ExecuteNonQuery();
        }

        foreach (var s in result.States)
        {
            using var cmd = connection.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = """
                INSERT INTO health_state(rule_key, active, since_ts, last_fired_ts, inactive_since)
                VALUES($k, $a, $s, $f, $i)
                ON CONFLICT(rule_key) DO UPDATE SET active = excluded.active, since_ts = excluded.since_ts,
                    last_fired_ts = excluded.last_fired_ts, inactive_since = excluded.inactive_since;
                """;
            cmd.Parameters.AddWithValue("$k", s.RuleKey);
            cmd.Parameters.AddWithValue("$a", s.Active ? 1 : 0);
            cmd.Parameters.AddWithValue("$s", s.SinceTs);
            cmd.Parameters.AddWithValue("$f", s.LastFiredTs);
            cmd.Parameters.AddWithValue("$i", s.InactiveSince);
            cmd.ExecuteNonQuery();
        }

        tx.Commit();
    }

    public Dictionary<string, RuleState> LoadStates()
    {
        var states = new Dictionary<string, RuleState>(StringComparer.Ordinal);
        using var cmd = db.Connection.CreateCommand();
        cmd.CommandText = "SELECT rule_key, active, since_ts, last_fired_ts, inactive_since FROM health_state;";
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            string key = reader.GetString(0);
            states[key] = new RuleState(key, reader.GetInt64(1) != 0, reader.GetInt64(2), reader.GetInt64(3), reader.GetInt64(4));
        }

        return states;
    }

    /// <summary>Henüz gösterilmemiş (ertelenmiş) olaylar, eskiden yeniye.</summary>
    public List<(long Id, HealthEvent Event)> Unnotified()
    {
        var list = new List<(long, HealthEvent)>();
        using var cmd = db.Connection.CreateCommand();
        cmd.CommandText = """
            SELECT e.id, e.ts, e.end_ts, e.kind, e.severity, e.rule_key, s.key, e.value, e.reference, e.message
            FROM events e LEFT JOIN sensors s ON s.id = e.sensor_id
            WHERE e.notified = 0 AND e.rule_key IS NOT NULL
            ORDER BY e.ts, e.id;
            """;
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            var severity = (HealthSeverity)reader.GetInt32(4);
            if (!Enum.TryParse<HealthKind>(reader.GetString(3), out var kind) || !Enum.IsDefined(severity))
            {
                continue; // Bozuk veya bilinmeyen değer; gösterilmez.
            }

            list.Add((reader.GetInt64(0), new HealthEvent(
                reader.GetInt64(1),
                reader.IsDBNull(2) ? null : reader.GetInt64(2),
                kind,
                severity,
                reader.GetString(5),
                reader.IsDBNull(6) ? null : reader.GetString(6),
                reader.IsDBNull(7) ? float.NaN : (float)reader.GetDouble(7),
                reader.IsDBNull(8) ? float.NaN : (float)reader.GetDouble(8),
                reader.GetString(9))));
        }

        return list;
    }

    /// <summary>Olayı bildirim süreci bitmiş olarak işaretler (gösterildi veya ayar gereği gösterilmeyecek).</summary>
    public void MarkNotified(long id) => MarkNotified([id]);

    /// <summary>Birden çok olayı tek işlemde işaretler.</summary>
    public void MarkNotified(IReadOnlyList<long> ids)
    {
        ArgumentNullException.ThrowIfNull(ids);
        if (ids.Count == 0)
        {
            return;
        }

        using var tx = db.Connection.BeginTransaction();
        using var cmd = db.Connection.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = "UPDATE events SET notified = 1 WHERE id = $id;";
        var p = cmd.Parameters.Add("$id", SqliteType.Integer);
        foreach (long id in ids)
        {
            p.Value = id;
            cmd.ExecuteNonQuery();
        }

        tx.Commit();
    }

    private static object Real(float value) => float.IsNaN(value) ? DBNull.Value : value;
}
