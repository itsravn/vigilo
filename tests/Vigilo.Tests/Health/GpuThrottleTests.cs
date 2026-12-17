using Vigilo.Core.Health;
using Vigilo.Core.Health.Rules;
using Vigilo.Core.Sampling;
using Vigilo.Core.Sensors;
using Vigilo.Storage;
using Vigilo.Tests.Fakes;

namespace Vigilo.Tests.Health;

public sealed class GpuThrottleTests
{
    private const long Now = 1_767_225_600;
    private const int Window = 300;

    /// <summary>300 örnek (2 sn); [slowFrom, slowFrom+slowCount) aralığında saat `slowClock`, kalanı 2500 MHz.</summary>
    private static HealthInput Input(int slowFrom = 0, int slowCount = 0, float slowClock = 1500f, float load = 99f,
        float temp = 70f, float slowTemp = 70f, float power = 80f, float slowPower = 60f, bool withTemp = true)
    {
        var times = new long[Window];
        var loads = new float[Window];
        var clocks = new float[Window];
        var temps = new float[Window];
        var powers = new float[Window];
        for (int i = 0; i < Window; i++)
        {
            bool slow = i >= slowFrom && i < slowFrom + slowCount;
            times[i] = Now - 600 + (i * 2L);
            loads[i] = load;
            clocks[i] = slow ? slowClock : 2500f;
            temps[i] = slow ? slowTemp : temp;
            powers[i] = slow ? slowPower : power;
        }

        return RuleTests.Input(gpu: loads) with
        {
            Times = times,
            GpuClock = clocks,
            GpuTemp = withTemp ? temps : [],
            GpuPower = powers,
        };
    }

    private static HealthFinding? Run(GpuThrottleRule rule, HealthInput input)
    {
        var output = new List<HealthFinding>();
        rule.Evaluate(input, output);
        return output.SingleOrDefault();
    }

    [Fact]
    public void Yirmi_saniye_isinarak_yavaslama_olay_uretir()
    {
        var f = Run(new GpuThrottleRule(), Input(100, 10, slowTemp: 87f));
        Assert.NotNull(f);
        Assert.True(f.Active);
        Assert.Equal(HealthSeverity.Info, f.Severity);
        Assert.Equal(HealthKind.Throttling, f.Kind);
        Assert.Equal(1500f, f.Value);
        Assert.Equal(2500f, f.Reference);
        Assert.Equal("RTX 4050 yük altında 20 sn boyunca saatini 1.500 MHz'e düşürdü (normali 2.500 MHz); olası neden ısınma (87 °C).", f.Message);
    }

    [Fact]
    public void Yirmi_saniyeden_kisa_yavaslama_sayilmaz()
    {
        var f = Run(new GpuThrottleRule(), Input(100, 9, slowTemp: 87f));
        Assert.NotNull(f);
        Assert.False(f.Active);
    }

    [Fact]
    public void Yuzde_85_ustundeki_dusus_sayilmaz() =>
        Assert.False(Run(new GpuThrottleRule(), Input(100, 60, slowClock: 2200f))!.Active);

    [Fact]
    public void Dusuk_yukte_saat_dususu_sayilmaz_ve_normal_ogrenilmez()
    {
        var rule = new GpuThrottleRule();
        Assert.Null(Run(rule, Input(100, 60, load: 50f)));
        Assert.True(float.IsNaN(rule.NormalClock));
    }

    [Fact]
    public void Guc_siniri_ve_belirsiz_neden_ayrilir()
    {
        var power = Run(new GpuThrottleRule(), Input(100, 30, slowPower: 79f));
        Assert.Contains("olası neden güç sınırı (79 W)", power!.Message, StringComparison.Ordinal);

        var unknown = Run(new GpuThrottleRule(), Input(100, 30, slowPower: 40f, withTemp: false));
        Assert.Contains("nedeni belirsiz", unknown!.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Normal_saat_hatirlanir_tumu_yavas_pencere_de_yakalanir()
    {
        var rule = new GpuThrottleRule();
        Assert.False(Run(rule, Input())!.Active); // normal: 2500
        var f = Run(rule, Input(0, Window, slowTemp: 90f));
        Assert.True(f!.Active);
        Assert.Equal(2500f, f.Reference);
    }

    [Fact]
    public void NaN_seriyi_boler()
    {
        var input = Input(100, 18);
        input.GpuClock[109] = float.NaN;
        Assert.False(Run(new GpuThrottleRule(), input)!.Active); // 9 + 8 örnek, ikisi de < 20 sn
    }

    [Fact]
    public void Saat_sensoru_yoksa_bulgu_yok() =>
        Assert.Null(Run(new GpuThrottleRule(), Input() with { GpuClock = [] }));

    [Fact]
    public void Bilgi_onemli_olay_kaydedilir_ama_gosterilmez()
    {
        using var temp = new TempDatabase();
        using var db = VigiloDatabase.Open(temp.Path);
        var job = new HealthJob([new GpuThrottleRule()]);

        var shown = job.Run(db, Input(100, 30, slowTemp: 88f), new NotificationSettings(), new TimeOnly(14, 0));

        Assert.Empty(shown);
        Assert.Empty(new HealthStore(db).Unnotified()); // gösterilmeyecek diye işaretlendi
        using var cmd = db.Connection.CreateCommand();
        cmd.CommandText = "SELECT COUNT(*), MIN(ts), MIN(end_ts) FROM events WHERE rule_key = 'throttling/gpu';";
        using var r = cmd.ExecuteReader();
        Assert.True(r.Read());
        Assert.Equal(1L, r.GetInt64(0));
        Assert.Equal(Now - 600 + 200, r.GetInt64(1)); // gerçek başlangıç: 100. örnek
        Assert.Equal(Now - 600 + 200 + 60, r.GetInt64(2)); // 30 örnek × 2 sn
    }

    [Fact]
    public void Girdi_serileri_hizali_kopyalanir()
    {
        SensorInfo[] sensors = [TestSensors.GpuLoad, TestSensors.GpuTemp];
        var ring = new RingBuffer(10);
        ring.Initialize(sensors);
        for (int i = 0; i < 4; i++)
        {
            ring.OnSample(Now - 6 + (i * 2), [new SensorReading(i), new SensorReading(50 + i)], [true, true]);
        }

        var hs = new HealthSensors(-1, -1, 0, null, null, null, "") { GpuTemp = 1 };
        var input = HealthInput.From(ring, hs, Now, 0, false);

        Assert.Equal([Now - 6, Now - 4, Now - 2, Now], input.Times);
        Assert.Equal([0f, 1f, 2f, 3f], input.GpuLoad);
        Assert.Equal([50f, 51f, 52f, 53f], input.GpuTemp);
        Assert.Empty(input.GpuClock);
    }

    [Fact]
    public void Zaman_boslugu_koşuyu_boler()
    {
        var input = Input(100, 10, slowTemp: 87f);
        for (int i = 105; i < Window; i++)
        {
            input.Times[i] += 300; // 105. örnekten önce 5 dk duraklama
        }

        Assert.False(Run(new GpuThrottleRule(), input)!.Active); // 5 + 5 örnek, ayrı koşular
    }

    [Fact]
    public void Sifir_saat_yavaslama_sayilmaz() =>
        Assert.False(Run(new GpuThrottleRule(), Input(100, 30, slowClock: 0f, slowTemp: 90f))!.Active);

    [Fact]
    public void Tek_guc_sicramasi_ogrenilmez()
    {
        var rule = new GpuThrottleRule();
        var spike = Input();
        spike.GpuPower[5] = 300f;
        Run(rule, spike);
        Assert.Equal(80f, rule.MaxPower);
        Assert.Contains("güç sınırı", Run(rule, Input(100, 30, slowPower: 79f))!.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Serin_ve_guc_sensoru_yokken_neden_belirsiz()
    {
        var input = Input(100, 30, slowTemp: 75f) with { GpuPower = [] };
        Assert.Contains("nedeni belirsiz", Run(new GpuThrottleRule(), input)!.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Her_bolum_ayri_olay_ardisik_turlar_tek_bolum()
    {
        var rule = new GpuThrottleRule();
        var states = new Dictionary<string, RuleState>();
        var events = new List<HealthEvent>();
        void Step(HealthInput input)
        {
            var output = new List<HealthFinding>();
            rule.Evaluate(input, output);
            var r = HealthEngine.Process(output, states, input.NowUnix);
            events.AddRange(r.Events);
            foreach (var st in r.States)
            {
                states[st.RuleKey] = st;
            }
        }

        Step(Input(100, 30, slowTemp: 88f));
        Step(Input(50, 30, slowTemp: 88f) with { NowUnix = Now + 600 }); // sürüyor: aynı bölüm
        Step(Input() with { NowUnix = Now + 1200 }); // kapanır
        Step(Input(10, 30, slowTemp: 88f) with { NowUnix = Now + 1800 }); // yeni bölüm
        Assert.Equal(2, events.Count);
    }

    [Fact]
    public void Sensorler_GPU_saat_sicaklik_ve_gucunu_bulur()
    {
        SensorInfo clock = new("/gpu-nvidia/0/clock/0", HardwareKind.Gpu, "RTX 4070", SensorKind.Clock, "GPU Core", "MHz");
        SensorInfo power = new("/gpu-nvidia/0/power/0", HardwareKind.Gpu, "RTX 4070", SensorKind.Power, "GPU Package", "W");
        SensorInfo[] sensors = [TestSensors.GpuLoad, TestSensors.GpuTemp, clock, power];
        var s = HealthSensors.Resolve(sensors, Vigilo.Core.Dashboard.DashboardLayout.Resolve(sensors));
        Assert.Equal((2, 1, 3), (s.GpuClock, s.GpuTemp, s.GpuPower));
        Assert.Equal(clock.Id, s.GpuClockKey);
    }

    [Fact]
    public void Coklu_kopyalama_hatali_girdiyi_reddeder_ve_en_kisaya_iner()
    {
        var ring = new RingBuffer(10);
        ring.Initialize([TestSensors.GpuLoad, TestSensors.GpuTemp]);
        for (int i = 0; i < 5; i++)
        {
            ring.OnSample(Now + i, [new SensorReading(i), new SensorReading(i)], [true, true]);
        }

        var times = new long[10];
        Assert.Throws<ArgumentOutOfRangeException>(() => ring.CopyHistory([0, 1], times, [new float[10]]));
        Assert.Throws<ArgumentOutOfRangeException>(() => ring.CopyHistory([0, 2], times, [new float[10], new float[10]]));
        Assert.Throws<ArgumentNullException>(() => ring.CopyHistory([0], times, [null!]));
        Assert.Equal(3, ring.CopyHistory([0, 1, -1], times, [new float[10], new float[3], []]));
    }
}
