using Vigilo.Core.Health;
using Vigilo.Core.Health.Rules;
using Vigilo.Storage;
using Vigilo.Tests.Fakes;

namespace Vigilo.Tests.Health;

public sealed class HealthJobTests
{
    private static readonly TimeOnly Afternoon = new(14, 0);
    private static readonly TimeOnly Night = new(2, 0);

    private static HealthInput Pressure(long now) => RuleTests.Input(ram: RuleTests.Series(300, 95f)) with { NowUnix = now };

    private static HealthInput Calm(long now) => RuleTests.Input(ram: RuleTests.Series(0, 0, 50f)) with { NowUnix = now };

    private static HealthJob Job() => new([new RamPressureRule(), new IdleLoadRule()]);

    [Fact]
    public void Gunduz_uyari_hemen_gosterilir_ve_tekrar_gosterilmez()
    {
        using var temp = new TempDatabase();
        using var db = VigiloDatabase.Open(temp.Path);
        var job = Job();
        long t = 1_767_225_600;

        var first = job.Run(db, Pressure(t), new NotificationSettings(), Afternoon);
        var second = job.Run(db, Pressure(t + 600), new NotificationSettings(), Afternoon);

        Assert.Equal(HealthKind.RamPressure, Assert.Single(first).Kind);
        Assert.Empty(second);
    }

    [Fact]
    public void Gece_ertelenen_uyari_sabah_gosterilir()
    {
        using var temp = new TempDatabase();
        using var db = VigiloDatabase.Open(temp.Path);
        var job = Job();
        long t = 1_767_225_600;

        Assert.Empty(job.Run(db, Pressure(t), new NotificationSettings(), Night));
        var morning = job.Run(db, Calm(t + (6 * 3600)), new NotificationSettings(), new TimeOnly(9, 0));
        Assert.Single(morning);
    }

    [Fact]
    public void On_iki_saatten_eski_ertelenmis_uyari_gosterilmez()
    {
        using var temp = new TempDatabase();
        using var db = VigiloDatabase.Open(temp.Path);
        var job = Job();
        long t = 1_767_225_600;

        job.Run(db, Pressure(t), new NotificationSettings(), Night);
        Assert.Empty(job.Run(db, Calm(t + (13 * 3600)), new NotificationSettings(), Afternoon));
        Assert.Empty(new HealthStore(db).Unnotified());
    }

    [Fact]
    public void Yeniden_baslatmadan_sonra_ayni_uyari_tekrar_gelmez()
    {
        using var temp = new TempDatabase();
        long t = 1_767_225_600;
        using (var db = VigiloDatabase.Open(temp.Path))
        {
            Assert.Single(Job().Run(db, Pressure(t), new NotificationSettings(), Afternoon));
        }

        using var reopened = VigiloDatabase.Open(temp.Path);
        Assert.Empty(Job().Run(reopened, Pressure(t + 600), new NotificationSettings(), Afternoon));
    }

    [Fact]
    public void Bildirimler_kapaliysa_olay_kaydedilir_ama_gosterilmez()
    {
        using var temp = new TempDatabase();
        using var db = VigiloDatabase.Open(temp.Path);
        Assert.Empty(Job().Run(db, Pressure(1_767_225_600), new NotificationSettings { Enabled = false }, Afternoon));
        Assert.Equal(1, Storage.StorageFixture.Scalar(db.Connection, "SELECT COUNT(*) FROM events WHERE rule_key = 'ram-pressure' AND notified = 1;"));
    }

    [Fact]
    public void StorageWorker_birakilan_isi_kayit_turunda_calistirir()
    {
        using var temp = new TempDatabase();
        using var db = VigiloDatabase.Open(temp.Path);
        var writer = new BatchWriter(db);
        writer.Initialize([TestSensors.GpuTemp]);
        using var worker = new StorageWorker(writer, db, TimeProvider.System);
        int ran = 0;
        worker.Post(d => ran += d == db ? 1 : 100);
        worker.Post(_ => throw new InvalidOperationException("bozuk iş"));

        worker.RunOnce();

        Assert.Equal(1, ran);
        Assert.Contains("bozuk iş", worker.LastError, StringComparison.Ordinal);
    }

    [Fact]
    public void StorageWorker_kapanista_bekleyen_isleri_calistirir()
    {
        using var temp = new TempDatabase();
        using var db = VigiloDatabase.Open(temp.Path);
        var writer = new BatchWriter(db);
        writer.Initialize([TestSensors.GpuTemp]);
        using var worker = new StorageWorker(writer, db, TimeProvider.System);
        worker.Start();
        int ran = 0;
        worker.Post(_ => ran++);

        worker.Stop();

        Assert.Equal(1, ran);
    }

    [Fact]
    public void Ertelenen_bosta_yuk_uyarisi_bir_saatten_sonra_gosterilmez()
    {
        using var temp = new TempDatabase();
        using var db = VigiloDatabase.Open(temp.Path);
        var job = Job();
        long t = 1_767_225_600;
        var idle = RuleTests.Input(ram: RuleTests.Series(0, 0, 50f), gpu: RuleTests.Series(300, 70f), idle: 1200) with { NowUnix = t };

        Assert.Empty(job.Run(db, idle, new NotificationSettings(), Night));
        Assert.Empty(job.Run(db, Calm(t + 3700), new NotificationSettings(), Afternoon));
        Assert.Empty(new HealthStore(db).Unnotified());
    }

    private sealed class HistoryProbe : IHealthRule
    {
        public int Loaded { get; private set; }

        public bool Throw { get; set; }

        public void Evaluate(HealthInput input, List<HealthFinding> output)
        {
            if (input.GpuMinutes is null)
            {
                return;
            }

            if (Throw)
            {
                throw new Microsoft.Data.Sqlite.SqliteException("test", 1);
            }

            Loaded++;
            _ = input.GpuMinutes.Count();
        }
    }

    private static HealthInput WithGpu(long now, bool fullScreen = false, bool temp = true) =>
        Calm(now) with
        {
            Sensors = RuleTests.Sensors with { GpuTempKey = temp ? "/gpu-nvidia/0/temperature/0" : null },
            FullScreen = fullScreen,
        };

    [Fact]
    public void Gunluk_gecmis_gunde_bir_kez_yuklenir()
    {
        using var temp = new TempDatabase();
        using var db = VigiloDatabase.Open(temp.Path);
        var probe = new HistoryProbe();
        var job = new HealthJob([probe, new RamPressureRule()]);
        long t = 1_767_225_600 + 3600;

        job.Run(db, WithGpu(t), new NotificationSettings(), Afternoon);
        job.Run(db, WithGpu(t + 600), new NotificationSettings(), Afternoon);
        Assert.Equal(1, probe.Loaded);

        job.Run(db, WithGpu(t + 86_400), new NotificationSettings(), Afternoon);
        Assert.Equal(2, probe.Loaded);
    }

    [Fact]
    public void Gunluk_gecmis_tam_ekranda_veya_sensor_yokken_ertelenir()
    {
        using var temp = new TempDatabase();
        using var db = VigiloDatabase.Open(temp.Path);
        var probe = new HistoryProbe();
        var job = new HealthJob([probe]);
        long t = 1_767_225_600 + 3600;

        job.Run(db, WithGpu(t, fullScreen: true), new NotificationSettings(), Afternoon);
        job.Run(db, WithGpu(t + 600, temp: false), new NotificationSettings(), Afternoon);
        Assert.Equal(0, probe.Loaded);

        job.Run(db, WithGpu(t + 1200), new NotificationSettings(), Afternoon);
        Assert.Equal(1, probe.Loaded);
    }

    [Fact]
    public void Gecmis_okunamazsa_diger_kurallar_calisir_ve_sonra_yeniden_denenir()
    {
        using var temp = new TempDatabase();
        using var db = VigiloDatabase.Open(temp.Path);
        var probe = new HistoryProbe { Throw = true };
        var job = new HealthJob([probe, new RamPressureRule()]);
        long t = 1_767_225_600 + 3600;

        var shown = job.Run(db, WithGpu(t) with { RamLoad = RuleTests.Series(300, 95f) }, new NotificationSettings(), Afternoon);
        Assert.Equal(HealthKind.RamPressure, Assert.Single(shown).Kind);

        probe.Throw = false;
        job.Run(db, WithGpu(t + 600), new NotificationSettings(), Afternoon);
        Assert.Equal(1, probe.Loaded);
    }
}
