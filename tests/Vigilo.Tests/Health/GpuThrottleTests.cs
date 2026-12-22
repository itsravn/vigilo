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

    /// <summary>300 samples (2 s); clock is `slowClock` in [slowFrom, slowFrom+slowCount), 2500 MHz elsewhere.</summary>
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
    public void Twenty_seconds_of_thermal_throttling_creates_event()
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
    public void Throttling_shorter_than_twenty_seconds_is_not_counted()
    {
        var f = Run(new GpuThrottleRule(), Input(100, 9, slowTemp: 87f));
        Assert.NotNull(f);
        Assert.False(f.Active);
    }

    [Fact]
    public void Drop_above_85_percent_is_not_counted() =>
        Assert.False(Run(new GpuThrottleRule(), Input(100, 60, slowClock: 2200f))!.Active);

    [Fact]
    public void Clock_drop_at_low_load_is_not_counted_or_learned()
    {
        var rule = new GpuThrottleRule();
        Assert.Null(Run(rule, Input(100, 60, load: 50f)));
        Assert.True(float.IsNaN(rule.NormalClock));
    }

    [Fact]
    public void Power_limit_and_unknown_cause_are_distinguished()
    {
        var power = Run(new GpuThrottleRule(), Input(100, 30, slowPower: 79f));
        Assert.Contains("olası neden güç sınırı (79 W)", power!.Message, StringComparison.Ordinal);

        var unknown = Run(new GpuThrottleRule(), Input(100, 30, slowPower: 40f, withTemp: false));
        Assert.Contains("nedeni belirsiz", unknown!.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Normal_clock_is_remembered_fully_slow_window_is_caught()
    {
        var rule = new GpuThrottleRule();
        Assert.False(Run(rule, Input())!.Active); // normal: 2500
        var f = Run(rule, Input(0, Window, slowTemp: 90f));
        Assert.True(f!.Active);
        Assert.Equal(2500f, f.Reference);
    }

    [Fact]
    public void NaN_breaks_the_run()
    {
        var input = Input(100, 18);
        input.GpuClock[109] = float.NaN;
        Assert.False(Run(new GpuThrottleRule(), input)!.Active); // 9 + 8 samples, both < 20 s
    }

    [Fact]
    public void No_finding_without_clock_sensor() =>
        Assert.Null(Run(new GpuThrottleRule(), Input() with { GpuClock = [] }));

    [Fact]
    public void Info_severity_event_is_recorded_but_not_shown()
    {
        using var temp = new TempDatabase();
        using var db = VigiloDatabase.Open(temp.Path);
        var job = new HealthJob([new GpuThrottleRule()]);

        var shown = job.Run(db, Input(100, 30, slowTemp: 88f), new NotificationSettings(), new TimeOnly(14, 0));

        Assert.Empty(shown);
        Assert.Empty(new HealthStore(db).Unnotified()); // marked as not to be shown
        using var cmd = db.Connection.CreateCommand();
        cmd.CommandText = "SELECT COUNT(*), MIN(ts), MIN(end_ts) FROM events WHERE rule_key = 'throttling/gpu';";
        using var r = cmd.ExecuteReader();
        Assert.True(r.Read());
        Assert.Equal(1L, r.GetInt64(0));
        Assert.Equal(Now - 600 + 200, r.GetInt64(1)); // real start: sample 100
        Assert.Equal(Now - 600 + 200 + 60, r.GetInt64(2)); // 30 samples × 2 s
    }

    [Fact]
    public void Input_series_are_copied_aligned()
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
    public void Time_gap_breaks_the_run()
    {
        var input = Input(100, 10, slowTemp: 87f);
        for (int i = 105; i < Window; i++)
        {
            input.Times[i] += 300; // 5 min pause before sample 105
        }

        Assert.False(Run(new GpuThrottleRule(), input)!.Active); // 5 + 5 samples, separate runs
    }

    [Fact]
    public void Zero_clock_is_not_throttling() =>
        Assert.False(Run(new GpuThrottleRule(), Input(100, 30, slowClock: 0f, slowTemp: 90f))!.Active);

    [Fact]
    public void Single_power_spike_is_not_learned()
    {
        var rule = new GpuThrottleRule();
        var spike = Input();
        spike.GpuPower[5] = 300f;
        Run(rule, spike);
        Assert.Equal(80f, rule.MaxPower);
        Assert.Contains("güç sınırı", Run(rule, Input(100, 30, slowPower: 79f))!.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Cause_unknown_when_cool_without_power_sensor()
    {
        var input = Input(100, 30, slowTemp: 75f) with { GpuPower = [] };
        Assert.Contains("nedeni belirsiz", Run(new GpuThrottleRule(), input)!.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Each_episode_is_a_separate_event_consecutive_rounds_are_one()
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
        Step(Input(50, 30, slowTemp: 88f) with { NowUnix = Now + 600 }); // ongoing: same episode
        Step(Input() with { NowUnix = Now + 1200 }); // closes
        Step(Input(10, 30, slowTemp: 88f) with { NowUnix = Now + 1800 }); // new episode
        Assert.Equal(2, events.Count);
    }

    [Fact]
    public void Sensors_find_GPU_clock_temperature_and_power()
    {
        SensorInfo clock = new("/gpu-nvidia/0/clock/0", HardwareKind.Gpu, "RTX 4070", SensorKind.Clock, "GPU Core", "MHz");
        SensorInfo power = new("/gpu-nvidia/0/power/0", HardwareKind.Gpu, "RTX 4070", SensorKind.Power, "GPU Package", "W");
        SensorInfo[] sensors = [TestSensors.GpuLoad, TestSensors.GpuTemp, clock, power];
        var s = HealthSensors.Resolve(sensors, Vigilo.Core.Dashboard.DashboardLayout.Resolve(sensors));
        Assert.Equal((2, 1, 3), (s.GpuClock, s.GpuTemp, s.GpuPower));
        Assert.Equal(clock.Id, s.GpuClockKey);
    }

    [Fact]
    public void Multi_copy_rejects_bad_input_and_uses_shortest()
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

    [Fact]
    public void Battery_power_suppresses_throttling_and_baseline_learning()
    {
        var rule = new GpuThrottleRule();
        var onBattery = Input(100, 30, slowTemp: 88f) with { OnBattery = true };
        Assert.Null(Run(rule, onBattery));
        Assert.True(float.IsNaN(rule.NormalClock));
    }

    [Fact]
    public void HealthJob_persists_and_restores_learned_clock_and_power_across_restarts()
    {
        using var temp = new TempDatabase();
        using (var db = Vigilo.Storage.VigiloDatabase.Open(temp.Path))
        {
            var first = new GpuThrottleRule();
            var job = new Vigilo.Storage.HealthJob([first]);
            job.Run(db, Input(), new NotificationSettings(), new TimeOnly(14, 0));
            Assert.Equal(2500f, first.NormalClock);
            Assert.Equal(80f, first.MaxPower);
        }

        using (var reopened = Vigilo.Storage.VigiloDatabase.Open(temp.Path))
        {
            var second = new GpuThrottleRule();
            var job = new Vigilo.Storage.HealthJob([second]);
            // Even when the whole window is throttled right after restart, restored baseline catches it.
            var allSlow = Input(0, Window, slowClock: 1500f, slowTemp: 88f);
            job.Run(reopened, allSlow, new NotificationSettings(), new TimeOnly(14, 0));
            Assert.Equal(2500f, second.NormalClock);
            Assert.Equal(80f, second.MaxPower);
            Assert.Equal(1, Vigilo.Storage.EventQuery.Count(reopened.Connection, HealthKind.Throttling, 0, Now + 1000));
        }
    }
}
