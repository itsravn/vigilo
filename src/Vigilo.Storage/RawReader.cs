using Microsoft.Data.Sqlite;

namespace Vigilo.Storage;

/// <summary>
/// Reads raw rows and aggregates them into time buckets (minute, hour) per sensor. Shared by rollup and history queries.
/// </summary>
internal static class RawReader
{
    /// <summary>Accumulator for one bucket. Count == 0 means the bucket is empty.</summary>
    internal struct Accumulator
    {
        public double Sum;
        public float Min;
        public float Max;
        public int Count;

        public void Add(float value)
        {
            if (Count == 0)
            {
                Min = value;
                Max = value;
            }
            else
            {
                Min = Math.Min(Min, value);
                Max = Math.Max(Max, value);
            }

            Sum += value;
            Count++;
        }

        public void Merge(Accumulator other)
        {
            if (other.Count == 0)
            {
                return;
            }

            if (Count == 0)
            {
                Min = other.Min;
                Max = other.Max;
            }
            else
            {
                Min = Math.Min(Min, other.Min);
                Max = Math.Max(Max, other.Max);
            }

            Sum += other.Sum;
            Count += other.Count;
        }

        public readonly float Average => Count == 0 ? float.NaN : (float)(Sum / Count);
    }

    /// <summary>
    /// Reads raw rows in [fromUnix, toUnix). If <paramref name="onlySensor"/> is given, only that sensor.
    /// <paramref name="visit"/>(sensorId, ts, value) is called for every valid value.
    /// </summary>
    public static void Scan(SqliteConnection connection, long fromUnix, long toUnix, long? onlySensor, Action<long, long, float> visit)
    {
        var layouts = LoadLayouts(connection);
        var indexCache = new Dictionary<long, int>();

        using var cmd = connection.CreateCommand();
        cmd.CommandText = "SELECT ts, layout_id, data FROM samples_raw WHERE ts >= $from AND ts < $to ORDER BY ts;";
        cmd.Parameters.AddWithValue("$from", fromUnix);
        cmd.Parameters.AddWithValue("$to", toUnix);
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            long ts = reader.GetInt64(0);
            long layoutId = reader.GetInt64(1);
            if (!layouts.TryGetValue(layoutId, out long[]? ids))
            {
                continue;
            }

            byte[] data = (byte[])reader.GetValue(2);
            int count = Math.Min(ids.Length, SampleCodec.FloatCount(data));
            if (onlySensor is long wanted)
            {
                if (!indexCache.TryGetValue(layoutId, out int index))
                {
                    index = Array.IndexOf(ids, wanted);
                    indexCache[layoutId] = index;
                }

                if (index >= 0 && index < count)
                {
                    float v = SampleCodec.ReadFloat(data, index);
                    if (!float.IsNaN(v))
                    {
                        visit(wanted, ts, v);
                    }
                }

                continue;
            }

            for (int i = 0; i < count; i++)
            {
                float v = SampleCodec.ReadFloat(data, i);
                if (!float.IsNaN(v))
                {
                    visit(ids[i], ts, v);
                }
            }
        }
    }

    public static Dictionary<long, long[]> LoadLayouts(SqliteConnection connection)
    {
        var layouts = new Dictionary<long, long[]>();
        using var cmd = connection.CreateCommand();
        cmd.CommandText = "SELECT id, sensor_ids FROM layouts;";
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            layouts[reader.GetInt64(0)] = SampleCodec.DecodeIds((byte[])reader.GetValue(1));
        }

        return layouts;
    }

    public static long FloorTo(long value, long bucket) => value - (((value % bucket) + bucket) % bucket);
}
