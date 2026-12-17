using Vigilo.Storage;
using Vigilo.Tests.Fakes;
using Vigilo.Tests.Storage;

namespace Vigilo.Tests.SelfTest;

public sealed class RecordingStatsTests
{
    [Fact]
    public void En_uzun_kesintisiz_donem_bosluklardan_ayrilir()
    {
        using var temp = new TempDatabase();
        using var db = VigiloDatabase.Open(temp.Path);
        var sensors = StorageFixture.Temperatures(2);
        long t0 = StorageFixture.T0;
        StorageFixture.WriteTicks(db, sensors, t0, t0 + 3_600, 2, (_, _) => 50);              // 1 saat
        StorageFixture.WriteTicks(db, sensors, t0 + 7_200, t0 + 7_200 + 18_000, 2, (_, _) => 50); // 1 saat boşluk, sonra 5 saat

        var stats = RecordingStatsQuery.Load(db.Connection, maxGapSeconds: 10);

        Assert.Equal(5.0, stats.LongestRunHours, 2);
        Assert.Equal(7.0, stats.RawSpanHours, 2);
        Assert.Equal(1_800 + 9_000, stats.RawRows);
    }

    [Fact]
    public void Bos_veritabaninda_sifir()
    {
        using var temp = new TempDatabase();
        using var db = VigiloDatabase.Open(temp.Path);
        Assert.Equal(new RecordingStats(0, 0, 0), RecordingStatsQuery.Load(db.Connection, 10));
    }
}
