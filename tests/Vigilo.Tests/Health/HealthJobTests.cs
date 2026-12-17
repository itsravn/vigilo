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
    public void Daytime_warning_is_shown_immediately_and_not_again()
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
    public void Warning_postponed_at_night_is_shown_in_morning()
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
    public void Postponed_warning_older_than_twelve_hours_is_not_shown()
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
    public void Same_warning_does_not_return_after_restart()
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
    public void With_notifications_off_event_is_recorded_but_not_shown()
    {
        using var temp = new TempDatabase();
        using var db = VigiloDatabase.Open(temp.Path);
        Assert.Empty(Job().Run(db, Pressure(1_767_225_600), new NotificationSettings { Enabled = false }, Afternoon));
        Assert.Equal(1, Storage.StorageFixture.Scalar(db.Connection, "SELECT COUNT(*) FROM events WHERE rule_key = 'ram-pressure' AND notified = 1;"));
    }

    [Fact]
    public void StorageWorker_runs_posted_work_in_its_round()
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
    public void StorageWorker_runs_pending_work_on_shutdown()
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
    public void Postponed_idle_load_warning_is_not_shown_after_an_hour()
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
    public void Daily_history_is_loaded_once_a_day()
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
    public void Daily_history_is_postponed_in_fullscreen_or_without_sensor()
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
    public void Other_rules_run_and_retry_later_if_history_is_unreadable()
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
