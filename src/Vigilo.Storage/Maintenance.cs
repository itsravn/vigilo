using Microsoft.Data.Sqlite;

namespace Vigilo.Storage;

/// <summary>Retention periods. Plan: raw 7 days, per-minute 90 days, hourly forever.</summary>
public sealed record RetentionPolicy(TimeSpan Raw, TimeSpan Minute)
{
    public static RetentionPolicy Default { get; } = new(TimeSpan.FromDays(7), TimeSpan.FromDays(90));
}

/// <summary>
/// Hourly maintenance: builds per-minute and hourly aggregates from raw data (rollup), then deletes expired data.
/// Raw data that has not been rolled up is never deleted. Deletes happen in chunks of at most <see cref="ChunkRows"/> rows.
/// </summary>
public static class Maintenance
{
    public const int ChunkRows = 5000;
    internal const string Watermark = "rollup_upto";

    /// <summary>Safety margin so late raw data (60 s batched writes) is included.</summary>
    private const long LateArrivalSeconds = 120;

    /// <summary>Maximum hours rolled up in one run (catching up slowly after a long shutdown).</summary>
    private const int MaxHoursPerRun = 24;

    public static void Run(VigiloDatabase db, long nowUnix, RetentionPolicy policy)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(policy);
        Rollup(db, nowUnix);

        long watermark = db.GetMeta(Watermark, -1);
        if (watermark < 0)
        {
            return; // Nothing is deleted if there are no aggregates.
        }

        PurgeRaw(db, Math.Min(nowUnix - (long)policy.Raw.TotalSeconds, watermark));
        PurgeMinutes(db, Math.Min(nowUnix - (long)policy.Minute.TotalSeconds, watermark));
    }

    /// <summary>Rolls up completed hours. The watermark (rollup_upto) is the end of the last rolled-up hour.</summary>
    internal static void Rollup(VigiloDatabase db, long nowUnix)
    {
        long upto = RawReader.FloorTo(nowUnix - LateArrivalSeconds, 3600);
        long from = db.GetMeta(Watermark, -1);
        if (from < 0)
        {
            long first = EarliestRawTs(db);
            if (first < 0)
            {
                return;
            }

            from = RawReader.FloorTo(first, 3600);
        }

        if (from > upto)
        {
            // The clock was set back: the watermark is in the future. Pull it back; later hours are rolled up again (REPLACE).
            db.SetMeta(Watermark, upto);
            return;
        }

        for (int n = 0; n < MaxHoursPerRun && from < upto; n++, from += 3600)
        {
            RollupHour(db, from);
        }
    }

    private static void RollupHour(VigiloDatabase db, long hourStart)
    {
        var minutes = new Dictionary<long, RawReader.Accumulator[]>();
        RawReader.Scan(db.Connection, hourStart, hourStart + 3600, onlySensor: null, (sensorId, ts, value) =>
        {
            if (!minutes.TryGetValue(sensorId, out var slots))
            {
                slots = new RawReader.Accumulator[60];
                minutes[sensorId] = slots;
            }

            slots[(ts - hourStart) / 60].Add(value);
        });

        using var tx = db.Connection.BeginTransaction();
        using var minCmd = db.Connection.CreateCommand();
        minCmd.Transaction = tx;
        minCmd.CommandText = "INSERT OR REPLACE INTO samples_min(sensor_id, hour_ts, data) VALUES($s, $h, $d);";
        var mS = minCmd.Parameters.Add("$s", SqliteType.Integer);
        var mH = minCmd.Parameters.Add("$h", SqliteType.Integer);
        var mD = minCmd.Parameters.Add("$d", SqliteType.Blob);

        using var hourCmd = db.Connection.CreateCommand();
        hourCmd.Transaction = tx;
        hourCmd.CommandText = "INSERT OR REPLACE INTO samples_hour(ts, sensor_id, avg, min, max) VALUES($h, $s, $a, $lo, $hi);";
        var hS = hourCmd.Parameters.Add("$s", SqliteType.Integer);
        var hH = hourCmd.Parameters.Add("$h", SqliteType.Integer);
        var hA = hourCmd.Parameters.Add("$a", SqliteType.Real);
        var hLo = hourCmd.Parameters.Add("$lo", SqliteType.Real);
        var hHi = hourCmd.Parameters.Add("$hi", SqliteType.Real);

        var packed = new float[60 * 3];
        foreach (var (sensorId, slots) in minutes)
        {
            var hour = default(RawReader.Accumulator);
            for (int m = 0; m < 60; m++)
            {
                var slot = slots[m];
                packed[m * 3] = slot.Average;
                packed[(m * 3) + 1] = slot.Count == 0 ? float.NaN : slot.Min;
                packed[(m * 3) + 2] = slot.Count == 0 ? float.NaN : slot.Max;
                if (slot.Count > 0)
                {
                    hour.Merge(slot);
                }
            }

            mS.Value = sensorId;
            mH.Value = hourStart;
            mD.Value = SampleCodec.EncodeFloats(packed);
            minCmd.ExecuteNonQuery();

            hS.Value = sensorId;
            hH.Value = hourStart;
            hA.Value = (double)hour.Average;
            hLo.Value = (double)hour.Min;
            hHi.Value = (double)hour.Max;
            hourCmd.ExecuteNonQuery();
        }

        db.SetMeta(Watermark, hourStart + 3600, tx);
        tx.Commit();
    }

    private static void PurgeRaw(VigiloDatabase db, long cutoffUnix)
    {
        using var cmd = db.Connection.CreateCommand();
        cmd.CommandText = $"DELETE FROM samples_raw WHERE ts IN (SELECT ts FROM samples_raw WHERE ts < $cut ORDER BY ts LIMIT {ChunkRows});";
        cmd.Parameters.AddWithValue("$cut", cutoffUnix);
        while (cmd.ExecuteNonQuery() == ChunkRows)
        {
            // Delete in chunks: each DELETE in its own short transaction, so the writer is not locked for long.
        }
    }

    private static void PurgeMinutes(VigiloDatabase db, long cutoffUnix)
    {
        using var ids = db.Connection.CreateCommand();
        ids.CommandText = "SELECT id FROM sensors;";
        var sensorIds = new List<long>();
        using (var reader = ids.ExecuteReader())
        {
            while (reader.Read())
            {
                sensorIds.Add(reader.GetInt64(0));
            }
        }

        using var cmd = db.Connection.CreateCommand();
        cmd.CommandText = $"""
            DELETE FROM samples_min WHERE sensor_id = $s AND hour_ts IN (
                SELECT hour_ts FROM samples_min WHERE sensor_id = $s AND hour_ts < $cut ORDER BY hour_ts LIMIT {ChunkRows});
            """;
        var pS = cmd.Parameters.Add("$s", SqliteType.Integer);
        cmd.Parameters.AddWithValue("$cut", cutoffUnix);
        foreach (long id in sensorIds)
        {
            pS.Value = id;
            while (cmd.ExecuteNonQuery() == ChunkRows)
            {
            }
        }
    }

    private static long EarliestRawTs(VigiloDatabase db)
    {
        using var cmd = db.Connection.CreateCommand();
        cmd.CommandText = "SELECT MIN(ts) FROM samples_raw;";
        return cmd.ExecuteScalar() is long ts ? ts : -1;
    }
}
