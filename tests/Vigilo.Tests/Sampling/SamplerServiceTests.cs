using Vigilo.Core.Sampling;
using Vigilo.Core.Sensors;
using Vigilo.Tests.Fakes;

namespace Vigilo.Tests.Sampling;

public sealed class SamplerServiceTests
{
    private sealed class CapturingSink : ISampleSink
    {
        public IReadOnlyList<SensorInfo>? Catalog { get; private set; }
        public List<(long Ts, float[] Values, bool[] Updated)> Samples { get; } = [];

        public void Initialize(IReadOnlyList<SensorInfo> sensors) => Catalog = sensors;

        public void OnSample(long unixSeconds, ReadOnlySpan<SensorReading> readings, ReadOnlySpan<bool> updated)
        {
            var values = new float[readings.Length];
            for (int i = 0; i < readings.Length; i++)
            {
                values[i] = readings[i].Value;
            }

            Samples.Add((unixSeconds, values, updated.ToArray()));
        }
    }

    private static FakeSensorSource Source(SensorInfo[] sensors, params float[][] frames) => new(sensors, frames);

    [Fact]
    public void Open_kaynaklarin_sensorlerini_sirayla_birlestirir_ve_alicilari_hazirlar()
    {
        var time = ManualTimeProvider.AtUnix(1_000);
        var sink = new CapturingSink();
        using var sampler = new SamplerService(
            [
                new(Source([TestSensors.GpuTemp, TestSensors.GpuLoad], [60f, 90f]), TimeSpan.FromSeconds(2)),
                new(Source([TestSensors.CpuVoltage], [1.2f]), TimeSpan.FromSeconds(2)),
            ],
            [sink], time, TimeSpan.FromSeconds(2));

        sampler.Open();

        Assert.Equal(3, sampler.Sensors.Count);
        Assert.Same(TestSensors.CpuVoltage, sampler.Sensors[2]);
        Assert.Equal(sampler.Sensors, sink.Catalog);
    }

    [Fact]
    public void Tick_degerleri_ve_zamani_alicilara_iletir()
    {
        var time = ManualTimeProvider.AtUnix(1_000);
        var sink = new CapturingSink();
        using var sampler = new SamplerService(
            [new(Source([TestSensors.GpuTemp], [60f], [62f]), TimeSpan.FromSeconds(2))],
            [sink], time, TimeSpan.FromSeconds(2));
        sampler.Open();

        sampler.Tick();
        time.Advance(TimeSpan.FromSeconds(2));
        sampler.Tick();

        Assert.Equal(2, sink.Samples.Count);
        Assert.Equal(1_000, sink.Samples[0].Ts);
        Assert.Equal(60f, sink.Samples[0].Values[0]);
        Assert.Equal(1_002, sink.Samples[1].Ts);
        Assert.Equal(62f, sink.Samples[1].Values[0]);
        Assert.Equal(1_002, sampler.LastTickUnix);
    }

    [Fact]
    public void Yavas_kademe_yalnizca_araligi_dolunca_okunur_ve_updated_buna_gore_isaretlenir()
    {
        var time = ManualTimeProvider.AtUnix(0);
        var sink = new CapturingSink();
        var fast = Source([TestSensors.GpuLoad], [10f], [20f], [30f]);
        var slow = Source([TestSensors.GpuTemp], [55f], [99f]);
        using var sampler = new SamplerService(
            [new(fast, TimeSpan.FromSeconds(2)), new(slow, TimeSpan.FromSeconds(6))],
            [sink], time, TimeSpan.FromSeconds(2));
        sampler.Open();

        for (int i = 0; i < 4; i++)
        {
            sampler.Tick();
            time.Advance(TimeSpan.FromSeconds(2));
        }

        Assert.Equal([true, true, true, true], sink.Samples.Select(s => s.Updated[0]));
        Assert.Equal([true, false, false, true], sink.Samples.Select(s => s.Updated[1]));
        // On a tick where it is not read, the last value is kept.
        Assert.Equal([55f, 55f, 55f, 99f], sink.Samples.Select(s => s.Values[1]));
    }

    [Fact]
    public void Kullanilamayan_kaynak_NaN_yazar_ve_digerlerini_engellemez()
    {
        var time = ManualTimeProvider.AtUnix(0);
        var sink = new CapturingSink();
        var broken = new UnavailableSource([TestSensors.CpuVoltage]);
        using var sampler = new SamplerService(
            [new(broken, TimeSpan.FromSeconds(2)), new(Source([TestSensors.GpuTemp], [60f]), TimeSpan.FromSeconds(2))],
            [sink], time, TimeSpan.FromSeconds(2));
        sampler.Open();

        sampler.Tick();

        Assert.True(float.IsNaN(sink.Samples[0].Values[0]));
        Assert.Equal(60f, sink.Samples[0].Values[1]);
    }

    [Fact]
    public void Duvar_saati_geri_alininca_kaynaklar_okunmaya_devam_eder()
    {
        var time = ManualTimeProvider.AtUnix(10_000);
        var sink = new CapturingSink();
        using var sampler = new SamplerService(
            [new(Source([TestSensors.GpuLoad], [1f], [2f], [3f]), TimeSpan.FromSeconds(2))],
            [sink], time, TimeSpan.FromSeconds(2));
        sampler.Open();

        sampler.Tick();
        time.Advance(TimeSpan.FromSeconds(2));
        time.JumpWallClock(TimeSpan.FromHours(-1));
        sampler.Tick();

        Assert.True(sink.Samples[1].Updated[0]);
        Assert.Equal(2f, sink.Samples[1].Values[0]);
        Assert.Equal(10_002 - 3600, sink.Samples[1].Ts);
    }

    [Fact]
    public void Istisna_firlatan_kaynak_ve_alici_ornekleyiciyi_durdurmaz()
    {
        var time = ManualTimeProvider.AtUnix(0);
        var sink = new CapturingSink();
        using var sampler = new SamplerService(
            [
                new(new ThrowingSource([TestSensors.CpuVoltage]), TimeSpan.FromSeconds(2)),
                new(Source([TestSensors.GpuTemp], [60f]), TimeSpan.FromSeconds(2)),
            ],
            [new ThrowingSink(), sink], time, TimeSpan.FromSeconds(2));
        sampler.Open();

        sampler.Tick();

        Assert.Single(sink.Samples);
        Assert.True(float.IsNaN(sink.Samples[0].Values[0]));
        Assert.Equal(60f, sink.Samples[0].Values[1]);
        Assert.NotNull(sampler.LastError);
    }

    [Fact]
    public void Tick_kararli_durumda_bellek_ayirmaz()
    {
        var time = ManualTimeProvider.AtUnix(0);
        var ring = new RingBuffer(300);
        using var sampler = new SamplerService(
            [new(Source([TestSensors.GpuTemp, TestSensors.GpuLoad], [60f, 90f]), TimeSpan.FromSeconds(2))],
            [ring], time, TimeSpan.FromSeconds(2));
        sampler.Open();
        sampler.Tick();

        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 1000; i++)
        {
            time.Advance(TimeSpan.FromSeconds(2));
            sampler.Tick();
        }

        Assert.Equal(0, GC.GetAllocatedBytesForCurrentThread() - before);
    }

    [Fact]
    public void Start_ve_Stop_is_parcacigini_baslatir_ve_temiz_kapatir()
    {
        var sink = new CapturingSink();
        using var sampler = new SamplerService(
            [new(Source([TestSensors.GpuTemp], [60f]), TimeSpan.FromSeconds(1))],
            [sink], TimeProvider.System, TimeSpan.FromMilliseconds(100));

        sampler.Start();
        SpinWait.SpinUntil(() => sink.Samples.Count > 0, TimeSpan.FromSeconds(5));
        sampler.Stop();

        Assert.NotEmpty(sink.Samples);
    }

    [Fact]
    public void Duraklatilinca_ornek_alinmaz_devam_edince_surer()
    {
        var sink = new CapturingSink();
        using var sampler = new SamplerService(
            [new(Source([TestSensors.GpuTemp], [60f]), TimeSpan.FromMilliseconds(100))],
            [sink], TimeProvider.System, TimeSpan.FromMilliseconds(100));

        sampler.Paused = true;
        sampler.Start();
        Thread.Sleep(400);
        Assert.Empty(sink.Samples);
        Assert.Equal(0, sampler.LastTickUnix);

        sampler.Paused = false;
        Assert.True(SpinWait.SpinUntil(() => sink.Samples.Count > 0, TimeSpan.FromSeconds(5)));
        sampler.Stop();
    }

    private sealed class ThrowingSource(SensorInfo[] sensors) : ISensorSource
    {
        public string Name => "THROW";
        public SourceStatus Status => SourceStatus.Full;
        public string? StatusDetail => null;
        public IReadOnlyList<SensorInfo> Sensors => sensors;
        public void Open() { }
        public int Poll(Span<SensorReading> destination) => throw new InvalidOperationException("bozuk");
        public void Close() { }
        public void Dispose() { }
    }

    private sealed class ThrowingSink : ISampleSink
    {
        public void Initialize(IReadOnlyList<SensorInfo> sensors) { }
        public void OnSample(long unixSeconds, ReadOnlySpan<SensorReading> readings, ReadOnlySpan<bool> updated) =>
            throw new InvalidOperationException("alıcı bozuk");
    }

    private sealed class UnavailableSource(SensorInfo[] sensors) : ISensorSource
    {
        public string Name => "BROKEN";
        public SourceStatus Status => SourceStatus.Unavailable;
        public string? StatusDetail => "test";
        public IReadOnlyList<SensorInfo> Sensors => sensors;
        public void Open() { }
        public int Poll(Span<SensorReading> destination) => 0;
        public void Close() { }
        public void Dispose() { }
    }

    [Fact]
    public void SourceTimings_kaynak_basina_en_uzun_Poll_suresini_verir_ve_sifirlanir()
    {
        var time = ManualTimeProvider.AtUnix(1_000);
        var slow = new FakeSensorSource([TestSensors.GpuTemp], [[60f]]) { Name = "YAVAŞ", PollDelay = TimeSpan.FromMilliseconds(40) };
        var fast = new FakeSensorSource([TestSensors.CpuVoltage], [[1.2f]]) { Name = "HIZLI" };
        using var sampler = new SamplerService(
            [new(slow, TimeSpan.FromSeconds(2)), new(fast, TimeSpan.FromSeconds(2))],
            [], time, TimeSpan.FromSeconds(2));
        sampler.Open();

        sampler.Tick();
        var timings = sampler.SourceTimings();

        Assert.Equal(["YAVAŞ", "HIZLI"], timings.Select(t => t.Name));
        Assert.True(timings[0].Max >= TimeSpan.FromMilliseconds(35), timings[0].Max.ToString());
        Assert.True(timings[1].Max < timings[0].Max);

        sampler.ResetDiagnostics();
        Assert.All(sampler.SourceTimings(), t => Assert.Equal(TimeSpan.Zero, t.Max));
    }
}
