using Vigilo.Core.Health;
using Vigilo.Core.Sessions;
using Vigilo.Storage;
using Vigilo.Tests.Fakes;

namespace Vigilo.Tests.Sessions;

public sealed class SessionTests
{
    private const long T0 = 1_767_225_600;

    /// <summary>Calls every `step` s; returns the last transition.</summary>
    private static SessionTransition Feed(GameSessionDetector d, ref long t, int seconds, bool fullScreen, float gpu, int step = 10)
    {
        var last = SessionTransition.None;
        for (int s = 0; s < seconds; s += step)
        {
            var tr = d.Update(t, fullScreen, gpu);
            last = tr != SessionTransition.None ? tr : last;
            t += step;
        }

        return last;
    }

    [Fact]
    public void Tam_ekran_bir_dakika_surunce_baslar_uc_dakika_bosta_bitince_biter()
    {
        var d = new GameSessionDetector();
        long t = T0;
        Assert.Equal(SessionTransition.None, Feed(d, ref t, 50, true, 10f));
        Assert.Equal(SessionTransition.Started, Feed(d, ref t, 20, true, 10f));
        Assert.Equal(T0, d.StartedAt);

        Feed(d, ref t, 3600, true, 95f);
        long lastPlay = t - 10;
        Assert.Equal(SessionTransition.None, Feed(d, ref t, 120, false, 5f)); // short break: not split
        Assert.True(d.Active);
        Feed(d, ref t, 600, true, 95f);
        lastPlay = t - 10;
        Assert.Equal(SessionTransition.Ended, Feed(d, ref t, 200, false, 5f));
        Assert.Equal(lastPlay, d.EndedAt);
        Assert.False(d.Active);
    }

    [Fact]
    public void Kisa_GPU_tepesi_oturum_baslatmaz_uzun_GPU_yuku_baslatir()
    {
        var d = new GameSessionDetector();
        long t = T0;
        Feed(d, ref t, 30, false, 99f);
        Assert.Equal(SessionTransition.None, Feed(d, ref t, 60, false, 10f));
        long start = t;
        Assert.Equal(SessionTransition.Started, Feed(d, ref t, 130, false, 80f));
        Assert.Equal(start, d.StartedAt);
        Assert.Equal(SessionTransition.None, d.Update(t, false, float.NaN)); // NaN: counts as not playing but does not end immediately
    }

    [Fact]
    public void Biriktirici_NaN_atlar_ortalama_ve_tepeyi_hesaplar()
    {
        var acc = new SessionAccumulator();
        acc.Add(float.NaN, 20f, 60f, 90f);
        acc.Add(float.NaN, 40f, 80f, 100f);
        var s = acc.Build(T0, T0 + 6120, "game.exe", 2);
        Assert.True(float.IsNaN(s.CpuTempAvg));
        Assert.Equal(30f, s.CpuLoadAvg);
        Assert.Equal(70f, s.GpuTempAvg);
        Assert.Equal(80f, s.GpuTempMax);
        Assert.Equal("1 sa 42 dk · GPU ort. 70 °C (en çok 80) · yük %95 · 2 yavaşlama", SessionFormat.Line(s));
        acc.Reset();
        Assert.True(float.IsNaN(acc.Build(T0, T0, null, 0).GpuTempAvg));
        Assert.Equal("8 dk · özet yok (uygulama kapandı)", SessionFormat.Line(SessionSummary.Unfinished(T0, T0 + 480, null)));
    }

    [Fact]
    public void Oturumlar_kaydedilir_yarim_kalanlar_kapatilir_olaylar_sayilir()
    {
        using var temp = new TempDatabase();
        using var db = VigiloDatabase.Open(temp.Path);
        long a = SessionStore.Begin(db, T0, "game.exe");
        var acc = new SessionAccumulator();
        acc.Add(55f, 30f, 70f, 95f);
        SessionStore.End(db, a, acc.Build(T0, T0 + 3600, "game.exe", 1));
        SessionStore.Begin(db, T0 + 7200, null); // app closed
        Assert.Equal(1, SessionStore.CloseOrphans(db, T0 + 9000));

        using var reader = VigiloDatabase.OpenReader(temp.Path);
        var list = SessionStore.Recent(reader, 10);
        Assert.Equal(2, list.Count);
        Assert.True(list[0].Incomplete);
        Assert.Equal(T0 + 7200, list[0].End);
        Assert.Equal("game.exe", list[1].Process);
        Assert.Equal(70f, list[1].GpuTempAvg);
        Assert.True(float.IsNaN(list[0].GpuTempAvg));

        new HealthStore(db).Save(new HealthRunResult(
        [
            new HealthEvent(T0 + 100, T0 + 160, HealthKind.Throttling, HealthSeverity.Info, "throttling/gpu", null, 1500f, 2500f, "yavaşladı"),
            new HealthEvent(T0 + 200, null, HealthKind.RamPressure, HealthSeverity.Warning, "ram-pressure", null, 95f, 90f, "bellek"),
            new HealthEvent(T0 + 5000, null, HealthKind.Throttling, HealthSeverity.Info, "throttling/gpu", null, 1500f, 2500f, "sonra"),
        ], []));
        Assert.Equal(1, EventQuery.Count(db.Connection, HealthKind.Throttling, T0, T0 + 3600));
        var events = EventQuery.Recent(reader, T0, 2);
        Assert.Equal(["sonra", "bellek"], events.Select(e => e.Message));
    }

    [Fact]
    public void Yarim_kalan_oturum_son_ham_ornekte_biter()
    {
        using var temp = new TempDatabase();
        using var db = VigiloDatabase.Open(temp.Path);
        Storage.StorageFixture.WriteTicks(db, [TestSensors.GpuTemp], T0, T0 + 1800, 2, (_, _) => 70);
        SessionStore.Begin(db, T0 + 600, "game.exe");

        Assert.Equal(1, SessionStore.CloseOrphans(db, T0 + 9000));

        using var reader = VigiloDatabase.OpenReader(temp.Path);
        var s = Assert.Single(SessionStore.Recent(reader, 5));
        Assert.True(s.Incomplete);
        Assert.InRange(s.End, T0 + 1790, T0 + 1800);
    }

    [Fact]
    public void Bitis_beklenirken_Playing_false_olur()
    {
        var d = new GameSessionDetector();
        long t = T0;
        Feed(d, ref t, 120, fullScreen: true, gpu: 0);
        Assert.True(d.Active);
        Assert.True(d.Playing);
        long last = d.LastActive;

        d.Update(t, false, 0);
        Assert.True(d.Active);
        Assert.False(d.Playing);
        Assert.Equal(last, d.LastActive);
    }
}
