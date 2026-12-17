using Vigilo.Core.Sensors;

namespace Vigilo.Storage;

/// <summary>Sensör kararlı kimliklerini (SensorInfo.Id) veritabanındaki tamsayı kimliklere eşler.</summary>
public static class SensorRegistry
{
    /// <summary>Sensörleri ekler veya günceller; her sensörün veritabanı kimliğini aynı sırayla döndürür.</summary>
    public static long[] Register(VigiloDatabase db, IReadOnlyList<SensorInfo> sensors)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(sensors);
        var ids = new long[sensors.Count];
        using var tx = db.Connection.BeginTransaction();
        using var cmd = db.Connection.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            INSERT INTO sensors(key, hw_type, hw_name, sensor_type, name, unit)
            VALUES($key, $hw, $hwName, $type, $name, $unit)
            ON CONFLICT(key) DO UPDATE SET
                hw_type = excluded.hw_type, hw_name = excluded.hw_name, sensor_type = excluded.sensor_type,
                name = excluded.name, unit = excluded.unit
            RETURNING id;
            """;
        var pKey = cmd.Parameters.Add("$key", Microsoft.Data.Sqlite.SqliteType.Text);
        var pHw = cmd.Parameters.Add("$hw", Microsoft.Data.Sqlite.SqliteType.Text);
        var pHwName = cmd.Parameters.Add("$hwName", Microsoft.Data.Sqlite.SqliteType.Text);
        var pType = cmd.Parameters.Add("$type", Microsoft.Data.Sqlite.SqliteType.Text);
        var pName = cmd.Parameters.Add("$name", Microsoft.Data.Sqlite.SqliteType.Text);
        var pUnit = cmd.Parameters.Add("$unit", Microsoft.Data.Sqlite.SqliteType.Text);
        cmd.Prepare();

        for (int i = 0; i < sensors.Count; i++)
        {
            var s = sensors[i];
            pKey.Value = s.Id;
            pHw.Value = s.Hardware.ToString();
            pHwName.Value = s.HardwareName;
            pType.Value = s.Kind.ToString();
            pName.Value = s.Name;
            pUnit.Value = s.Unit;
            ids[i] = (long)cmd.ExecuteScalar()!;
        }

        tx.Commit();
        return ids;
    }
}

/// <summary>Bir sensör kimliği dizisini (ham satırların sütun düzeni) kalıcı bir düzen kimliğine eşler.</summary>
public static class LayoutRegistry
{
    public static long Register(VigiloDatabase db, ReadOnlySpan<long> sensorIds)
    {
        ArgumentNullException.ThrowIfNull(db);
        using var cmd = db.Connection.CreateCommand();
        cmd.CommandText = """
            INSERT INTO layouts(sensor_ids) VALUES($ids)
            ON CONFLICT(sensor_ids) DO UPDATE SET sensor_ids = excluded.sensor_ids
            RETURNING id;
            """;
        cmd.Parameters.AddWithValue("$ids", SampleCodec.EncodeIds(sensorIds));
        return (long)cmd.ExecuteScalar()!;
    }
}
