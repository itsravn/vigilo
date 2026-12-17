using System.Diagnostics;
using Microsoft.Data.Sqlite;
using Vigilo.Core.Sensors;
using Vigilo.Storage;
using Vigilo.Tests.Fakes;

namespace Vigilo.Tests.Storage;

internal static class StorageFixture
{
    public const long T0 = 1_767_225_600; // 2026-01-01 00:00 UTC
    public const long Day = 86_400;

    public static SensorInfo[] Temperatures(int count) =>
        [.. Enumerable.Range(0, count).Select(i =>
            new SensorInfo($"/gpu/0/temperature/{i}", HardwareKind.Gpu, "GPU", SensorKind.Temperature, $"T{i}", "°C"))];

    public static long Scalar(SqliteConnection connection, string sql)
    {
        using var cmd = connection.CreateCommand();
        cmd.CommandText = sql;
        return Convert.ToInt64(cmd.ExecuteScalar(), System.Globalization.CultureInfo.InvariantCulture);
    }

    /// <summary>Writes a tick every step seconds in [from, to); the value is value(sensorIndex, ts).</summary>
    public static void WriteTicks(VigiloDatabase db, SensorInfo[] sensors, long from, long to, long step, Func<int, long, float> value)
    {
        var writer = new BatchWriter(db, maxTicksPerBatch: 4096);
        writer.Initialize(sensors);
        var readings = new SensorReading[sensors.Length];
        var updated = Enumerable.Repeat(true, sensors.Length).ToArray();
        int pending = 0;
        for (long t = from; t < to; t += step)
        {
            for (int i = 0; i < sensors.Length; i++)
            {
                readings[i] = new SensorReading(value(i, t));
            }

            writer.OnSample(t, readings, updated);
            if (++pending == 4096)
            {
                writer.Flush();
                pending = 0;
            }
        }

        writer.Flush();
    }
}

public sealed class DatabaseTests
{
    [Fact]
    public void Yeni_veritabani_son_surume_goc_eder_ve_WAL_kullanir()
    {
        using var temp = new TempDatabase();
        using var db = VigiloDatabase.Open(temp.Path);

        Assert.Equal(VigiloDatabase.LatestVersion, db.UserVersion);
        Assert.Equal(1, StorageFixture.Scalar(db.Connection, "SELECT COUNT(*) FROM pragma_journal_mode WHERE journal_mode = 'wal';"));
        Assert.Equal(7, StorageFixture.Scalar(db.Connection,
            "SELECT COUNT(*) FROM sqlite_master WHERE type='table' AND name IN ('sensors','layouts','samples_raw','samples_min','samples_hour','events','sessions');"));
    }

    [Fact]
    public void Yeniden_acmak_veriyi_korur()
    {
        using var temp = new TempDatabase();
        using (var db = VigiloDatabase.Open(temp.Path))
        {
            SensorRegistry.Register(db, [TestSensors.GpuTemp]);
        }

        using var reopened = VigiloDatabase.Open(temp.Path);
        Assert.Equal(1, StorageFixture.Scalar(reopened.Connection, "SELECT COUNT(*) FROM sensors;"));
    }

    [Fact]
    public void Daha_yeni_surumlu_veritabani_acilmaz()
    {
        using var temp = new TempDatabase();
        using (var db = VigiloDatabase.Open(temp.Path))
        {
            VigiloDatabase.Execute(db.Connection, $"PRAGMA user_version = {VigiloDatabase.LatestVersion + 1};");
        }

        Assert.Throws<InvalidOperationException>(() => VigiloDatabase.Open(temp.Path));
    }

    [Fact]
    public void Sensor_ve_duzen_kaydi_ayni_girdi_icin_ayni_kimligi_doner()
    {
        using var temp = new TempDatabase();
        using var db = VigiloDatabase.Open(temp.Path);

        long[] first = SensorRegistry.Register(db, [TestSensors.GpuTemp, TestSensors.GpuLoad]);
        long[] second = SensorRegistry.Register(db, [TestSensors.GpuLoad, TestSensors.GpuTemp]);

        Assert.Equal(first[0], second[1]);
        Assert.Equal(LayoutRegistry.Register(db, first), LayoutRegistry.Register(db, first));
        Assert.NotEqual(LayoutRegistry.Register(db, first), LayoutRegistry.Register(db, second));
    }

    [Fact]
    public void Okuyucu_baglanti_salt_okunur_ve_yazicıyla_eszamanli_okur()
    {
        using var temp = new TempDatabase();
        using var db = VigiloDatabase.Open(temp.Path);
        SensorRegistry.Register(db, [TestSensors.GpuTemp]);
        using var reader = VigiloDatabase.OpenReader(temp.Path);

        Assert.Equal(1, StorageFixture.Scalar(reader, "SELECT COUNT(*) FROM sensors;"));
        Assert.Throws<SqliteException>(() => VigiloDatabase.Execute(reader, "DELETE FROM sensors;"));
    }
}

public sealed class BatchWriterTests
{
    private static void Sample(BatchWriter writer, long ts, params float[] values) =>
        writer.OnSample(ts, values.Select(v => new SensorReading(v)).ToArray(), Enumerable.Repeat(true, values.Length).ToArray());

    [Fact]
    public void Her_tik_tek_satir_ve_yalnizca_kayitli_sensorler_yazilir()
    {
        using var temp = new TempDatabase();
        using var db = VigiloDatabase.Open(temp.Path);
        var writer = new BatchWriter(db);
        writer.Initialize([TestSensors.GpuTemp, TestSensors.CpuCore1Load, TestSensors.GpuLoad]);

        Sample(writer, 100, 60f, 50f, float.NaN);
        Sample(writer, 102, 61f, 51f, 95f);
        int written = writer.Flush();

        Assert.Equal(2, writer.RecordedSensorCount);
        Assert.Equal(2, written);
        Assert.Equal(2, StorageFixture.Scalar(db.Connection, "SELECT COUNT(*) FROM samples_raw;"));
        Assert.Equal(2, StorageFixture.Scalar(db.Connection, "SELECT COUNT(*) FROM sensors;"));

        var values = new List<(long, float)>();
        RawReader.Scan(db.Connection, 0, 1000, SensorRegistry.Register(db, [TestSensors.GpuLoad])[0], (_, ts, v) => values.Add((ts, v)));
        Assert.Equal([(102L, 95f)], values);
        Assert.Equal(0, writer.Flush());
    }

    [Fact]
    public void Kayitli_sensorlerin_hicbiri_okunmadiysa_satir_yazilmaz()
    {
        using var temp = new TempDatabase();
        using var db = VigiloDatabase.Open(temp.Path);
        var writer = new BatchWriter(db);
        writer.Initialize([TestSensors.GpuTemp]);

        writer.OnSample(1, [new SensorReading(60f)], [false]);
        Sample(writer, 2, float.NaN);

        Assert.Equal(0, writer.Flush());
    }

    [Fact]
    public void Tampon_dolunca_tikler_sayilarak_atilir()
    {
        using var temp = new TempDatabase();
        using var db = VigiloDatabase.Open(temp.Path);
        var writer = new BatchWriter(db, maxTicksPerBatch: 2);
        writer.Initialize([TestSensors.GpuTemp]);

        Sample(writer, 1, 60f);
        Sample(writer, 2, 60f);
        Sample(writer, 3, 60f);

        Assert.Equal(1, writer.DroppedTicks);
        Assert.Equal(2, writer.Flush());
    }

    [Fact]
    public void Yazma_hatasi_kaybi_sayar_ve_hatayi_iletir()
    {
        using var temp = new TempDatabase();
        var db = VigiloDatabase.Open(temp.Path);
        var writer = new BatchWriter(db);
        writer.Initialize([TestSensors.GpuTemp]);
        Sample(writer, 1, 60f);
        db.Connection.Close();

        Assert.ThrowsAny<Exception>(() => writer.Flush());
        Assert.Equal(1, writer.FailedTicks);
        db.Dispose();
    }

    [Fact]
    public void OnSample_bellek_ayirmaz()
    {
        using var temp = new TempDatabase();
        using var db = VigiloDatabase.Open(temp.Path);
        var writer = new BatchWriter(db, maxTicksPerBatch: 2000);
        writer.Initialize([TestSensors.GpuTemp, TestSensors.GpuLoad]);
        var readings = new[] { new SensorReading(60f), new SensorReading(90f) };
        var updated = new[] { true, true };
        writer.OnSample(0, readings, updated);

        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 1; i < 1000; i++)
        {
            writer.OnSample(i, readings, updated);
        }

        Assert.Equal(0, GC.GetAllocatedBytesForCurrentThread() - before);
    }

    [Fact]
    public void Altmis_sensorle_bir_saatlik_kayit_ve_ozet_disk_butcesinin_altinda_kalir()
    {
        // 60 recorded sensors, every 2 s, a flush every 60 s, then hourly maintenance. Budget: < 2 MB/hour growth.
        using var temp = new TempDatabase();
        var sensors = StorageFixture.Temperatures(60);
        long sizeBefore;
        using (var db = VigiloDatabase.Open(temp.Path))
        {
            var writer = new BatchWriter(db);
            writer.Initialize(sensors);
            sizeBefore = new FileInfo(temp.Path).Length;
            var rnd = new Random(42);
            var readings = new SensorReading[sensors.Length];
            var updated = Enumerable.Repeat(true, sensors.Length).ToArray();
            for (int t = 0; t < 1800; t++)
            {
                for (int i = 0; i < readings.Length; i++)
                {
                    readings[i] = new SensorReading(40f + (float)(rnd.NextDouble() * 40));
                }

                writer.OnSample(StorageFixture.T0 + (t * 2), readings, updated);
                if (t % 30 == 29)
                {
                    writer.Flush();
                }
            }

            Maintenance.Run(db, StorageFixture.T0 + 3600 + 300, RetentionPolicy.Default);
        }

        double growthMb = (new FileInfo(temp.Path).Length - sizeBefore) / 1024.0 / 1024.0;
        Assert.True(growthMb < 2.0, $"1 saatlik büyüme {growthMb:0.00} MB");
    }
}

public sealed class MaintenanceTests
{
    private const long T0 = StorageFixture.T0;
    private const long Day = StorageFixture.Day;

    [Fact]
    public void Saatlik_ozet_dakika_ve_saat_ortalama_min_max_hesaplar()
    {
        using var temp = new TempDatabase();
        using var db = VigiloDatabase.Open(temp.Path);
        var sensors = new[] { TestSensors.GpuTemp };
        // First minute 50..79 (2 s steps), then a constant 60; two hours.
        StorageFixture.WriteTicks(db, sensors, T0, T0 + 7200, 2, (_, t) => t < T0 + 60 ? 50 + ((t - T0) / 2) : 60);

        Maintenance.Run(db, T0 + 7200 + 300, RetentionPolicy.Default);

        using var reader = VigiloDatabase.OpenReader(temp.Path);
        var minutes = HistoryQuery.Load(reader, TestSensors.GpuTemp.Id, T0, T0 + (7 * 3600), T0 + (7 * 3600), RetentionPolicy.Default);
        Assert.Equal(120, minutes.Count);
        Assert.Equal(new HistoryPoint(T0, 64.5f, 50f, 79f), minutes[0]);
        Assert.Equal(new HistoryPoint(T0 + 60, 60f, 60f, 60f), minutes[1]);

        Assert.Equal(2, StorageFixture.Scalar(db.Connection, "SELECT COUNT(*) FROM samples_hour;"));
        Assert.Equal(79, StorageFixture.Scalar(db.Connection, $"SELECT max FROM samples_hour WHERE ts = {T0};"));
        Assert.Equal(T0 + 7200, db.GetMeta(Maintenance.Watermark, -1));
    }

    [Fact]
    public void Tamamlanmamis_saat_ozetlenmez_ve_sonraki_calismada_devam_edilir()
    {
        using var temp = new TempDatabase();
        using var db = VigiloDatabase.Open(temp.Path);
        StorageFixture.WriteTicks(db, [TestSensors.GpuTemp], T0, T0 + 7200, 2, (_, _) => 60);

        Maintenance.Rollup(db, T0 + 3600 + 60); // within the delay margin: the first hour is not closed yet
        Assert.Equal(-1, db.GetMeta(Maintenance.Watermark, -1));
        Assert.Equal(0, StorageFixture.Scalar(db.Connection, "SELECT COUNT(*) FROM samples_hour;"));

        Maintenance.Rollup(db, T0 + 3600 + 300);
        Assert.Equal(T0 + 3600, db.GetMeta(Maintenance.Watermark, -1));

        Maintenance.Rollup(db, T0 + 7200 + 300);
        Assert.Equal(2, StorageFixture.Scalar(db.Connection, "SELECT COUNT(*) FROM samples_hour;"));
    }

    [Fact]
    public void Saat_geri_alininca_gelecekteki_filigran_geri_cekilir_ve_veri_kaybolmaz()
    {
        using var temp = new TempDatabase();
        using var db = VigiloDatabase.Open(temp.Path);
        db.SetMeta(Maintenance.Watermark, T0 + (30 * Day)); // watermark written with a clock running ahead
        StorageFixture.WriteTicks(db, [TestSensors.GpuTemp], T0, T0 + 3600, 2, (_, _) => 60);

        Maintenance.Rollup(db, T0 + 3600 + 300);
        Assert.Equal(T0 + 3600, db.GetMeta(Maintenance.Watermark, -1));

        // After the watermark is pulled back, the new hour is rolled up normally.
        StorageFixture.WriteTicks(db, [TestSensors.GpuTemp], T0 + 3600, T0 + 7200, 2, (_, _) => 61);
        Maintenance.Rollup(db, T0 + 7200 + 300);
        Assert.Equal(61, StorageFixture.Scalar(db.Connection, $"SELECT avg FROM samples_hour WHERE ts = {T0 + 3600};"));
    }

    [Fact]
    public void Ozetlenmemis_ham_veri_saklama_suresi_dolsa_da_silinmez()
    {
        // 48 hours of old raw data, never rolled up (maintenance has not run for a long time). One run rolls up at most 24 hours.
        using var temp = new TempDatabase();
        using var db = VigiloDatabase.Open(temp.Path);
        StorageFixture.WriteTicks(db, [TestSensors.GpuTemp], T0, T0 + (2 * Day), 60, (_, _) => 60);

        Maintenance.Run(db, T0 + (30 * Day), RetentionPolicy.Default);

        Assert.Equal(T0 + Day, db.GetMeta(Maintenance.Watermark, -1));
        Assert.Equal(24, StorageFixture.Scalar(db.Connection, "SELECT COUNT(*) FROM samples_hour;"));
        // The first rolled-up day was deleted; the second day, not yet rolled up, stays even though it is older than 7 days.
        Assert.Equal(1440, StorageFixture.Scalar(db.Connection, "SELECT COUNT(*) FROM samples_raw;"));
        Assert.Equal(T0 + Day, StorageFixture.Scalar(db.Connection, "SELECT MIN(ts) FROM samples_raw;"));
    }

    [Fact]
    public void Saklama_ham_7_gun_dakika_90_gun_saat_suresiz()
    {
        using var temp = new TempDatabase();
        using var db = VigiloDatabase.Open(temp.Path);
        long now = T0 + (100 * Day);
        long id = SensorRegistry.Register(db, [TestSensors.GpuTemp])[0];
        long layout = LayoutRegistry.Register(db, [id]);
        // 8 days of raw data (60 s steps): anything older than 7 days must be deleted. Also exercises the 5,000-row chunks (11,520 rows).
        using (var tx = db.Connection.BeginTransaction())
        using (var cmd = db.Connection.CreateCommand())
        {
            cmd.Transaction = tx;
            cmd.CommandText = "INSERT INTO samples_raw VALUES($t, $l, x'00007042');";
            var pT = cmd.Parameters.Add("$t", SqliteType.Integer);
            cmd.Parameters.AddWithValue("$l", layout);
            for (long t = now - (8 * Day); t < now; t += 60)
            {
                pT.Value = t;
                cmd.ExecuteNonQuery();
            }

            tx.Commit();
        }

        VigiloDatabase.Execute(db.Connection, $"""
            INSERT INTO samples_min VALUES({id}, {now - (95 * Day)}, x''), ({id}, {now - (10 * Day)}, x'');
            INSERT INTO samples_hour VALUES({now - (99 * Day)}, {id}, 1, 1, 1);
            """);
        db.SetMeta(Maintenance.Watermark, RawReader.FloorTo(now - 300, 3600));

        Maintenance.Run(db, now, RetentionPolicy.Default);

        Assert.Equal(now - (7 * Day), StorageFixture.Scalar(db.Connection, "SELECT MIN(ts) FROM samples_raw;"));
        Assert.Equal(1, StorageFixture.Scalar(db.Connection, "SELECT COUNT(*) FROM samples_min;"));
        Assert.Equal(1, StorageFixture.Scalar(db.Connection, $"SELECT COUNT(*) FROM samples_hour WHERE ts = {now - (99 * Day)};"));
    }
}

public sealed class HistoryQueryTests
{
    private const long T0 = StorageFixture.T0;
    private const long Day = StorageFixture.Day;

    [Theory]
    [InlineData(0, 1, HistoryResolution.Raw)]
    [InlineData(0, 24, HistoryResolution.Minute)]
    [InlineData(0, 24 * 7, HistoryResolution.Minute)]
    [InlineData(0, 24 * 30, HistoryResolution.Hour)]
    [InlineData(10 * 24, 1, HistoryResolution.Minute)]   // 1 hour, 10 days ago: raw data deleted
    [InlineData(100 * 24, 24, HistoryResolution.Hour)]   // 1 day, 100 days ago: minute data deleted
    public void Cozunurluk_aralik_ve_veri_yasina_gore_secilir(int hoursAgo, int rangeHours, HistoryResolution expected)
    {
        long now = T0 + (200 * Day);
        long from = now - (hoursAgo * 3600L) - (rangeHours * 3600L);
        Assert.Equal(expected, HistoryQuery.ResolutionFor(from, from + (rangeHours * 3600L), now, RetentionPolicy.Default));
    }

    [Fact]
    public void Ozetlenmemis_son_saat_ham_veriden_hesaplanir()
    {
        using var temp = new TempDatabase();
        using var db = VigiloDatabase.Open(temp.Path);
        StorageFixture.WriteTicks(db, [TestSensors.GpuTemp], T0, T0 + 5400, 2, (_, t) => t < T0 + 3600 ? 50 : 70);
        Maintenance.Run(db, T0 + 3600 + 300, RetentionPolicy.Default); // only the first hour was rolled up

        using var reader = VigiloDatabase.OpenReader(temp.Path);
        var day = HistoryQuery.Load(reader, TestSensors.GpuTemp.Id, T0, T0 + Day, T0 + 5400, RetentionPolicy.Default);
        var month = HistoryQuery.Load(reader, TestSensors.GpuTemp.Id, T0 - (29 * Day), T0 + Day, T0 + 5400, RetentionPolicy.Default);

        Assert.Equal(90, day.Count);
        Assert.Equal(50f, day[59].Average);
        Assert.Equal(70f, day[60].Average);
        Assert.Equal([T0, T0 + 3600], month.Select(p => p.Timestamp));
        Assert.Equal(70f, month[1].Average);
    }

    [Fact]
    public void Bilinmeyen_sensor_bos_liste_doner()
    {
        using var temp = new TempDatabase();
        using var db = VigiloDatabase.Open(temp.Path);
        using var reader = VigiloDatabase.OpenReader(temp.Path);

        Assert.Empty(HistoryQuery.Load(reader, "/yok/0", T0, T0 + 3600, T0 + 3600, RetentionPolicy.Default));
    }

    [Fact]
    public void Gunluk_haftalik_ve_aylik_sorgu_200_ms_altinda()
    {
        // 60 recorded sensors × 30 days: hourly aggregates + 7 days of minute aggregates + the last 6 hours raw.
        using var temp = new TempDatabase();
        using var db = VigiloDatabase.Open(temp.Path);
        var sensors = StorageFixture.Temperatures(60);
        long[] ids = SensorRegistry.Register(db, sensors);
        long now = T0 + (30 * Day);
        var minuteBlob = SampleCodec.EncodeFloats(Enumerable.Repeat(60f, 180).ToArray());
        using (var tx = db.Connection.BeginTransaction())
        using (var hour = db.Connection.CreateCommand())
        using (var minute = db.Connection.CreateCommand())
        {
            hour.Transaction = tx;
            hour.CommandText = "INSERT INTO samples_hour VALUES($t, $s, 60, 50, 70);";
            var hT = hour.Parameters.Add("$t", SqliteType.Integer);
            var hS = hour.Parameters.Add("$s", SqliteType.Integer);
            minute.Transaction = tx;
            minute.CommandText = "INSERT INTO samples_min VALUES($s, $t, $d);";
            var mS = minute.Parameters.Add("$s", SqliteType.Integer);
            var mT = minute.Parameters.Add("$t", SqliteType.Integer);
            minute.Parameters.AddWithValue("$d", minuteBlob);
            for (long t = T0; t < now; t += 3600)
            {
                foreach (long id in ids)
                {
                    hT.Value = t;
                    hS.Value = id;
                    hour.ExecuteNonQuery();
                    if (t >= now - (8 * Day))
                    {
                        mS.Value = id;
                        mT.Value = t;
                        minute.ExecuteNonQuery();
                    }
                }
            }

            db.SetMeta(Maintenance.Watermark, now - (6 * 3600), tx);
            tx.Commit();
        }

        StorageFixture.WriteTicks(db, sensors, now - (6 * 3600), now, 2, (i, _) => 60 + i);

        using var reader = VigiloDatabase.OpenReader(temp.Path);
        string key = sensors[17].Id;
        var sw = Stopwatch.StartNew();
        var monthPoints = HistoryQuery.Load(reader, key, now - (30 * Day), now, now, RetentionPolicy.Default);
        long monthMs = sw.ElapsedMilliseconds;
        sw.Restart();
        var weekPoints = HistoryQuery.Load(reader, key, now - (7 * Day), now, now, RetentionPolicy.Default);
        long weekMs = sw.ElapsedMilliseconds;
        sw.Restart();
        var rawPoints = HistoryQuery.Load(reader, key, now - (6 * 3600), now, now, RetentionPolicy.Default);
        long rawMs = sw.ElapsedMilliseconds;

        Assert.Equal(720, monthPoints.Count);
        Assert.Equal(7 * 1440, weekPoints.Count);
        Assert.Equal(6 * 1800, rawPoints.Count);
        Assert.Equal(77f, rawPoints[0].Average);
        Assert.True(monthMs < 200, $"30 gün: {monthMs} ms");
        Assert.True(weekMs < 200, $"7 gün: {weekMs} ms");
        Assert.True(rawMs < 200, $"6 saat ham: {rawMs} ms");
    }
}

public sealed class StorageWorkerTests
{
    [Fact]
    public void RunOnce_flush_yapar_bakim_bes_dakika_dolmadan_calismaz_sonra_calisir()
    {
        using var temp = new TempDatabase();
        using var db = VigiloDatabase.Open(temp.Path);
        var time = ManualTimeProvider.AtUnix(StorageFixture.T0);
        var writer = new BatchWriter(db);
        writer.Initialize([TestSensors.GpuTemp]);
        using var worker = new StorageWorker(writer, db, time);
        writer.OnSample(time.UnixNow, [new SensorReading(60f)], [true]);

        worker.RunOnce();
        Assert.Equal(1, writer.WrittenTicks);
        Assert.Equal(-1, db.GetMeta(Maintenance.Watermark, -1));
        Assert.Equal(1, worker.FlushRuns);
        Assert.Equal(0, worker.MaintenanceRuns);

        time.Advance(TimeSpan.FromHours(2));
        worker.RunOnce();
        Assert.Equal(StorageFixture.T0 + 3600, db.GetMeta(Maintenance.Watermark, -1));
        Assert.Equal(2, worker.FlushRuns);
        Assert.Equal(1, worker.MaintenanceRuns);
        Assert.Null(worker.LastError);
    }

    [Theory]
    [InlineData(60, 20)]
    [InlineData(5, 5)]
    public void Ilk_flush_aciliste_erken_yapilir(int intervalSeconds, int expectedSeconds) =>
        Assert.Equal(TimeSpan.FromSeconds(expectedSeconds), StorageWorker.FirstFlushWait(TimeSpan.FromSeconds(intervalSeconds)));

    [Fact]
    public void Stop_kalan_ornekleri_yazar()
    {
        using var temp = new TempDatabase();
        using var db = VigiloDatabase.Open(temp.Path);
        var writer = new BatchWriter(db);
        writer.Initialize([TestSensors.GpuTemp]);
        var worker = new StorageWorker(writer, db, TimeProvider.System);
        worker.Start();
        writer.OnSample(1, [new SensorReading(60f)], [true]);

        worker.Dispose();

        Assert.Equal(1, writer.WrittenTicks);
    }

    [Fact]
    public void Veritabani_hatasi_cokertmez_LastError_doldurulur()
    {
        using var temp = new TempDatabase();
        var db = VigiloDatabase.Open(temp.Path);
        var writer = new BatchWriter(db);
        writer.Initialize([TestSensors.GpuTemp]);
        using var worker = new StorageWorker(writer, db, TimeProvider.System);
        writer.OnSample(1, [new SensorReading(60f)], [true]);
        db.Connection.Close();

        worker.RunOnce();

        Assert.NotNull(worker.LastError);
        db.Dispose();
    }
}
