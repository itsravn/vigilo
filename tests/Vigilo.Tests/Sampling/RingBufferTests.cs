using Vigilo.Core.Sampling;
using Vigilo.Core.Sensors;
using Vigilo.Tests.Fakes;

namespace Vigilo.Tests.Sampling;

public sealed class RingBufferTests
{
    private static void Push(RingBuffer ring, long ts, params float[] values)
    {
        var readings = values.Select(v => new SensorReading(v)).ToArray();
        ring.OnSample(ts, readings, Enumerable.Repeat(true, values.Length).ToArray());
    }

    [Fact]
    public void Pencere_ve_tik_suresinden_kapasite_hesaplanir() =>
        Assert.Equal(300, RingBuffer.ForWindow(TimeSpan.FromMinutes(10), TimeSpan.FromSeconds(2)).Capacity);

    [Fact]
    public void Sifir_veya_negatif_pencere_reddedilir()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => RingBuffer.ForWindow(TimeSpan.Zero, TimeSpan.FromSeconds(2)));
        Assert.Throws<ArgumentOutOfRangeException>(() => RingBuffer.ForWindow(TimeSpan.FromMinutes(1), TimeSpan.Zero));
    }

    [Fact]
    public void Gecmis_eskiden_yeniye_kopyalanir_ve_dolunca_en_eski_dusurulur()
    {
        var ring = new RingBuffer(3);
        ring.Initialize([TestSensors.GpuTemp, TestSensors.GpuLoad]);
        for (int i = 1; i <= 5; i++)
        {
            Push(ring, i * 2, 50f + i, 10f * i);
        }

        var ts = new long[10];
        var values = new float[10];
        int n = ring.CopyHistory(1, ts, values);

        Assert.Equal(3, n);
        Assert.Equal([6L, 8L, 10L], ts[..n]);
        Assert.Equal([30f, 40f, 50f], values[..n]);
        Assert.Equal(55f, ring.Latest(0).Value);
    }

    [Fact]
    public void Kisa_hedefe_en_yeni_ornekler_sigar()
    {
        var ring = new RingBuffer(5);
        ring.Initialize([TestSensors.GpuTemp]);
        for (int i = 1; i <= 5; i++)
        {
            Push(ring, i, i);
        }

        var ts = new long[2];
        var values = new float[2];
        int n = ring.CopyHistory(0, ts, values);

        Assert.Equal(2, n);
        Assert.Equal([4L, 5L], ts);
    }

    [Fact]
    public void Bos_tampon_okunamaz_deger_doner()
    {
        var ring = new RingBuffer(3);
        ring.Initialize([TestSensors.GpuTemp]);

        Assert.False(ring.Latest(0).IsAvailable);
        Assert.False(ring.Latest(5).IsAvailable);
        Assert.Equal(0, ring.Count);
    }

    [Fact]
    public void Stats_pencerenin_son_min_ort_maks_degerini_verir_ve_NaN_atlar()
    {
        var ring = new RingBuffer(4);
        ring.Initialize([TestSensors.GpuTemp, TestSensors.GpuLoad]);
        Push(ring, 1, 99, 1);   // will fall out of the window
        Push(ring, 2, 50, float.NaN);
        Push(ring, 3, 70, float.NaN);
        Push(ring, 4, float.NaN, float.NaN);
        Push(ring, 5, 60, float.NaN);

        var stats = ring.Stats(0);
        Assert.Equal(new SeriesStats(60, 50, 60, 70, 3), stats);
        Assert.Equal(SeriesStats.Empty, ring.Stats(1));
        Assert.Equal(SeriesStats.Empty, ring.Stats(-1));
        Assert.Equal(SeriesStats.Empty, ring.Stats(7));
    }

    [Fact]
    public void ISeriesReader_son_degeri_NaN_olarak_doner()
    {
        var ring = new RingBuffer(2);
        ring.Initialize([TestSensors.GpuTemp]);
        ISeriesReader reader = ring;
        Assert.True(float.IsNaN(reader.Latest(0)));
        Assert.True(float.IsNaN(reader.Latest(-1)));
        Push(ring, 1, 42);
        Assert.Equal(42f, reader.Latest(0));
    }

    [Fact]
    public void SeriesStats_From_bos_ve_NaN_dizide_bos_doner()
    {
        Assert.Equal(SeriesStats.Empty, SeriesStats.From([]));
        Assert.Equal(SeriesStats.Empty, SeriesStats.From([float.NaN]));
        Assert.Equal(new SeriesStats(3, 1, 2, 3, 3), SeriesStats.From([1, float.NaN, 2, 3]));
    }
}
