using Microsoft.Data.Sqlite;
using Vigilo.Core.Health;
using Vigilo.Core.Health.Rules;
using Vigilo.Core.Sensors;
using Vigilo.Storage;
using Vigilo.Tests.Fakes;

namespace Vigilo.Tests.Health;

public sealed class TempDriftTests
{
    private const long Now = 1_767_225_600 + (40 * 86_400L);
    private const long Day = 86_400;

    /// <summary>`minutesPerDay` minutes per day with constant load and temperature; days [fromDay, toDay) counting back.</summary>
    private static IEnumerable<MinutePoint> Days(int fromDaysAgo, int toDaysAgo, int minutesPerDay, float load, float temp, float? loadMin = null)
    {
        for (int d = fromDaysAgo; d > toDaysAgo; d--)
        {
            long start = Now - (d * Day);
            for (int m = 0; m < minutesPerDay; m++)
            {
                yield return new MinutePoint(start + (m * 60L), load, loadMin ?? load, temp);
            }
        }
    }

    private static HealthFinding? Run(IEnumerable<MinutePoint>? minutes)
    {
        var input = RuleTests.Input() with { NowUnix = Now, GpuMinutes = minutes };
        var output = new List<HealthFinding>();
        new TempDriftRule().Evaluate(input, output);
        return output.SingleOrDefault();
    }

    private static IEnumerable<MinutePoint> Scenario(float recentTemp, float load = 95f, int minutesPerDay = 60) =>
        Days(35, 7, minutesPerDay, load, 70f).Concat(Days(7, 0, minutesPerDay, load, recentTemp));

    [Fact]
    public void Ayni_yukte_6_derece_artis_uyari_verir()
    {
        var f = Run(Scenario(76f));
        Assert.NotNull(f);
        Assert.True(f.Active);
        Assert.Equal(76f, f.Value);
        Assert.Equal(70f, f.Reference);
        Assert.Contains("%90–100 yükte son 7 günde ortalama 76 °C; önceki 28 günde 70 °C", f.Message, StringComparison.Ordinal);
        Assert.Contains("+6,0 °C", f.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Dort_derece_artis_ara_bolgede_bulgu_uretmez_iki_derece_kapali_bulgu()
    {
        Assert.Null(Run(Scenario(74f)));
        var calm = Run(Scenario(72f));
        Assert.NotNull(calm);
        Assert.False(calm.Active);
    }

    [Fact]
    public void Yeterli_veri_yoksa_kapali_bulgu_uretir_gecmis_yoksa_hic_bulgu_yok()
    {
        // 140 min < 180 in the last 7 days: an off finding comes so a stale on state does not linger.
        var f = Run(Scenario(80f, minutesPerDay: 20));
        Assert.NotNull(f);
        Assert.False(f.Active);
        Assert.Null(Run(null)); // non-daily round: state unchanged
    }

    [Fact]
    public void Acik_kayma_veri_kesilince_kapanir_ve_yeniden_uyarabilir()
    {
        var states = new Dictionary<string, RuleState>();
        long t = Now;
        void Step(IEnumerable<MinutePoint> minutes, List<HealthEvent> events)
        {
            var output = new List<HealthFinding>();
            new TempDriftRule().Evaluate(RuleTests.Input() with { NowUnix = t, GpuMinutes = minutes }, output);
            var r = HealthEngine.Process(output, states, t);
            events.AddRange(r.Events);
            foreach (var st in r.States)
            {
                states[st.RuleKey] = st;
            }
        }

        var events = new List<HealthEvent>();
        Step(Scenario(77f), events);
        Assert.Single(events);
        for (int d = 1; d <= 8; d++)
        {
            t = Now + (d * Day);
            Step([], events); // no heavy load: not enough data
        }

        Assert.False(states[TempDriftRule.Key].Active);
        t = Now + (9 * Day);
        Step(Scenario(77f).Select(m => m with { Ts = m.Ts + (9 * Day) }), events);
        Assert.Equal(2, events.Count);
    }

    [Fact]
    public void Bostaki_sicaklik_artisi_kayma_sayilmaz()
    {
        var idleHot = Days(35, 7, 60, 10f, 40f).Concat(Days(7, 0, 60, 10f, 55f));
        Assert.False(Run(idleHot)!.Active);
    }

    [Fact]
    public void Yuk_gecis_dakikalari_sayilmaz()
    {
        // The hot minutes of the last 7 days are in a load transition (lowest load in another bucket).
        var minutes = Days(35, 7, 60, 95f, 70f).Concat(Days(7, 0, 60, 95f, 80f, loadMin: 20f));
        Assert.False(Run(minutes)!.Active);
    }

    [Theory]
    [InlineData(float.NaN, -1)]
    [InlineData(0f, 0)]
    [InlineData(59.9f, 5)]
    [InlineData(95f, 9)]
    [InlineData(100f, 9)]
    public void Kova(float load, int bucket) => Assert.Equal(bucket, TempDriftRule.Bucket(load));

    [Fact]
    public void Dakikalik_gecmis_veritabanindan_ciftler_halinde_okunur()
    {
        using var temp = new TempDatabase();
        using var db = VigiloDatabase.Open(temp.Path);
        SensorInfo[] sensors =
        [
            new("/gpu/load/0", HardwareKind.Gpu, "GPU", SensorKind.Load, "GPU Core", "%"),
            new("/gpu/temperature/0", HardwareKind.Gpu, "GPU", SensorKind.Temperature, "GPU Core", "°C"),
        ];
        long[] ids = SensorRegistry.Register(db, sensors);
        long hour = Now - (2 * 3600);
        Insert(db.Connection, ids[0], hour, m => (m, m - 1));
        Insert(db.Connection, ids[1], hour, m => (50 + m, 0));

        var points = MinuteHistory.LoadTempPairs(db.Connection, sensors[0].Id, sensors[1].Id, hour + 600, Now).ToList();

        Assert.Equal(50, points.Count); // first 10 minutes out of range
        Assert.Equal(new MinutePoint(hour + 600, 10, 9, 60), points[0]);
        Assert.Empty(MinuteHistory.LoadTempPairs(db.Connection, "/yok", sensors[1].Id, hour, Now));
    }

    private static void Insert(SqliteConnection connection, long sensorId, long hour, Func<int, (float Avg, float Min)> value)
    {
        var packed = new float[180];
        for (int m = 0; m < 60; m++)
        {
            var (avg, min) = value(m);
            packed[m * 3] = avg;
            packed[(m * 3) + 1] = min;
            packed[(m * 3) + 2] = avg;
        }

        using var cmd = connection.CreateCommand();
        cmd.CommandText = "INSERT INTO samples_min(sensor_id, hour_ts, data) VALUES($s, $h, $d);";
        cmd.Parameters.AddWithValue("$s", sensorId);
        cmd.Parameters.AddWithValue("$h", hour);
        cmd.Parameters.AddWithValue("$d", SampleCodec.EncodeFloats(packed));
        cmd.ExecuteNonQuery();
    }
}
