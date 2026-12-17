using Vigilo.Core.Dashboard;
using Vigilo.Core.Health;
using Vigilo.Core.Sessions;
using Vigilo.Storage;
using Vigilo.Tests.Fakes;
using Vigilo.Tests.Storage;

namespace Vigilo.Tests.Sessions;

public sealed class PanelHistoryTests
{
    private const long T0 = 1_767_225_600;

    [Fact]
    public void Buckets_are_equal_width_empty_is_NaN_peak_is_kept()
    {
        var points = new List<HistoryPoint>
        {
            new(T0 + 10, 50f, 40f, 60f),
            new(T0 + 20, 70f, 60f, 95f),
            new(T0 + 950, 30f, 30f, 30f),
            new(T0 - 5, 99f, 99f, 120f), // out of range
        };

        var (values, peak) = PanelHistory.Bucket(points, T0, T0 + 1000, 10);

        Assert.Equal(10, values.Length);
        Assert.Equal(60f, values[0]);
        Assert.True(float.IsNaN(values[5]));
        Assert.Equal(30f, values[9]);
        Assert.Equal(95f, peak);
    }

    [Fact]
    public void All_buckets_empty_and_peak_NaN_without_data()
    {
        var (values, peak) = PanelHistory.Bucket([], T0, T0 + 1000, 4);
        Assert.All(values, v => Assert.True(float.IsNaN(v)));
        Assert.True(float.IsNaN(peak));
    }

    [Fact]
    public void Load_returns_charts_sessions_and_events_together()
    {
        using var temp = new TempDatabase();
        using var db = VigiloDatabase.Open(temp.Path);
        long now = T0 + 7200;
        StorageFixture.WriteTicks(db, [TestSensors.GpuTemp], T0, now, 2, (_, t) => t < T0 + 3600 ? 50 : 80);
        long id = SessionStore.Begin(db, T0 + 3600, "game.exe");
        SessionStore.End(db, id, new SessionAccumulator().Build(T0 + 3600, now, "game.exe", 0));
        new HealthStore(db).Save(new HealthRunResult(
        [
            new HealthEvent(T0 + 4000, null, HealthKind.RamPressure, HealthSeverity.Warning, "ram-pressure", null, 95f, 90f, "bellek"),
            new HealthEvent(T0 - (31L * 86400), null, HealthKind.RamPressure, HealthSeverity.Warning, "ram-pressure", null, 95f, 90f, "eski"),
        ], []));

        using var reader = VigiloDatabase.OpenReader(temp.Path);
        var data = PanelHistory.Load(reader, [TestSensors.GpuTemp.Id, null], HistoryRange.Day, now, RetentionPolicy.Default);

        Assert.Equal(2, data.Series.Count);
        Assert.True(data.Series[0].HasData);
        Assert.Equal(80f, data.Series[0].Peak);
        Assert.Equal(PanelHistory.Buckets, data.Series[0].Values.Length);
        Assert.False(data.Series[1].HasData);
        Assert.Single(data.Sessions);
        Assert.Equal(["bellek"], data.Events.Select(e => e.Message));
    }

    [Theory]
    [InlineData(HistoryRange.Day, 24)]
    [InlineData(HistoryRange.Week, 7 * 24)]
    [InlineData(HistoryRange.Month, 30 * 24)]
    public void Aralik_sureleri(HistoryRange range, int hours) =>
        Assert.Equal(TimeSpan.FromHours(hours), PanelHistory.Span(range));

    [Fact]
    public void Short_date_uses_Turkish_month_name()
    {
        var istanbul = TimeZoneInfo.CreateCustomTimeZone("TR", TimeSpan.FromHours(3), "TR", "TR");
        // 2026-12-17 18:04 UTC = 21:04 (UTC+3)
        long t = new DateTimeOffset(2026, 12, 17, 18, 4, 0, TimeSpan.Zero).ToUnixTimeSeconds();
        Assert.Equal("17 Ara 21:04", TrFormat.DateTime(t, istanbul));
        Assert.Equal("1 Oca 03:00", TrFormat.DateTime(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero).ToUnixTimeSeconds(), istanbul));
    }
}
