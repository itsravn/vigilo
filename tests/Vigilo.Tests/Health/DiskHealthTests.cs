using Vigilo.Core.Health;
using Vigilo.Core.Health.Rules;
using Vigilo.Core.Sensors;
using Vigilo.Tests.Fakes;

namespace Vigilo.Tests.Health;

public sealed class DiskHealthTests
{
    private const string Model = "SAMSUNG MZVL41T0HBLB-00B07";

    private static SensorInfo S(string id, SensorKind kind, string name, string unit = "%") =>
        new(id, HardwareKind.Storage, Model, kind, name, unit);

    /// <summary>Sensor list taken from a real NVMe dump (--dump --storage).</summary>
    private static readonly SensorInfo[] Nvme =
    [
        S("/nvme/0/temperature/0", SensorKind.Temperature, "Composite Temperature", "°C"),
        S("/nvme/0/temperature/1", SensorKind.Temperature, "Temperature #1", "°C"),
        S("/nvme/0/temperature/10", SensorKind.Temperature, "Warning Temperature", "°C"),
        S("/nvme/0/temperature/11", SensorKind.Temperature, "Critical Temperature", "°C"),
        S("/nvme/0/level/20", SensorKind.Level, "Life"),
        S("/nvme/0/load/30", SensorKind.Load, "Used Space"),
        S("/nvme/0/level/100", SensorKind.Level, "Available Spare"),
        S("/nvme/0/level/101", SensorKind.Level, "Available Spare Threshold"),
        S("/nvme/0/level/102", SensorKind.Level, "Percentage Used"),
    ];

    private static float[] Frame(float temp = 42f, float life = 93f, float spare = 100f, float used = 7f) =>
        [temp, 41.9f, 80f, 84f, life, 54.7f, spare, 10f, used];

    private static DiskSnapshot Snap(float used = 7f, float spare = 100f, float threshold = 10f, float temp = 42f) =>
        new("/nvme/0", Model, used, spare, threshold, temp);

    private static List<HealthFinding> Run(DiskHealthRule rule, params DiskSnapshot[] disks)
    {
        var output = new List<HealthFinding>();
        rule.Evaluate(RuleTests.Input() with { Disks = disks }, output);
        return output;
    }

    private static HealthFinding Find(List<HealthFinding> f, string key) => f.Single(x => x.RuleKey == key);

    [Fact]
    public void Disk_values_are_collected_from_dump()
    {
        var readings = Frame().Select(v => new SensorReading(v)).ToArray();
        var d = Assert.Single(DiskSnapshot.From(Nvme, readings));
        Assert.Equal(new DiskSnapshot("/nvme/0", Model, 7f, 100f, 10f, 42f, 80f), d);
    }

    [Fact]
    public void Life_is_used_without_Percentage_Used_disk_without_health_is_skipped()
    {
        SensorInfo[] sensors =
        [
            S("/ssd/0/level/20", SensorKind.Level, "Life"),
            S("/hdd/1/load/30", SensorKind.Load, "Used Space"),
            TestSensors.GpuLoad,
        ];
        var d = Assert.Single(DiskSnapshot.From(sensors, [new(88f), new(50f), new(99f)]));
        Assert.Equal("/ssd/0", d.Key);
        Assert.Equal(12f, d.PercentageUsed);
        Assert.True(float.IsNaN(d.AvailableSpare));
    }

    [Fact]
    public void Healthy_disk_gives_no_on_finding()
    {
        var f = Run(new DiskHealthRule(), Snap());
        Assert.All(f, x => Assert.False(x.Active));
        Assert.Equal(5, f.Count); // 3 wear thresholds + spare + temperature (5 °C below threshold: off finding)
    }

    [Theory]
    [InlineData(69f, 0, HealthSeverity.Warning)]
    [InlineData(70f, 1, HealthSeverity.Warning)]
    [InlineData(95f, 1, HealthSeverity.Warning)]
    [InlineData(100f, 1, HealthSeverity.Critical)]
    public void Asinma_esikleri(float used, int activeCount, HealthSeverity worst)
    {
        var active = Run(new DiskHealthRule(), Snap(used: used)).Where(x => x.Active).ToList();
        Assert.Equal(activeCount, active.Count);
        if (activeCount > 0)
        {
            Assert.Equal(worst, active.Max(x => x.Severity));
            Assert.Contains("ömrünün %" + used.ToString(System.Globalization.CultureInfo.InvariantCulture), active[0].Message, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void Spare_below_threshold_is_critical()
    {
        var f = Find(Run(new DiskHealthRule(), Snap(spare: 9f)), "disk-spare/nvme/0");
        Assert.True(f.Active);
        Assert.Equal(HealthSeverity.Critical, f.Severity);
        Assert.False(Find(Run(new DiskHealthRule(), Snap(spare: 10f)), "disk-spare/nvme/0").Active);
        Assert.True(Find(Run(new DiskHealthRule(), Snap(spare: 19f, threshold: 20f)), "disk-spare/nvme/0").Active);
        Assert.Contains("yedek alanı %9 (üreticinin kritik eşiği %10)", f.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(5f, float.NaN)] // threshold not reported
    [InlineData(0f, 0f)] // bridge could not read it: LHM reports 0
    [InlineData(5f, 150f)] // nonsensical threshold
    public void Yedek_alan_esigi_gecersizse_kontrol_yapilmaz(float spare, float threshold) =>
        Assert.DoesNotContain(Run(new DiskHealthRule(), Snap(spare: spare, threshold: threshold)), x => x.RuleKey == "disk-spare/nvme/0");

    [Fact]
    public void Wear_gives_one_notification_and_does_not_repeat()
    {
        var rule = new DiskHealthRule();
        var states = new Dictionary<string, RuleState>();
        var events = new List<HealthEvent>();
        long t = 1_767_225_600;
        void Step(float used)
        {
            var output = new List<HealthFinding>();
            rule.Evaluate(RuleTests.Input() with { NowUnix = t, Disks = [Snap(used: used)] }, output);
            var r = HealthEngine.Process(output, states, t);
            events.AddRange(r.Events);
            foreach (var st in r.States)
            {
                states[st.RuleKey] = st;
            }

            t += 600;
        }

        Step(95f); // first seen at 95 %: only the 90 threshold
        Step(95f);
        Step(96f);
        Assert.Equal("disk-wear/nvme/0/90", Assert.Single(events).RuleKey);
        Step(100f); // new threshold: critical
        Assert.Equal(2, events.Count);
        Assert.Equal(HealthSeverity.Critical, events[1].Severity);
    }

    [Fact]
    public void Warns_after_three_consecutive_readings_above_70()
    {
        var rule = new DiskHealthRule();
        const string key = "disk-temp/nvme/0";
        Assert.DoesNotContain(Run(rule, Snap(temp: 72f)), x => x.RuleKey == key);
        Assert.DoesNotContain(Run(rule, Snap(temp: 71f)), x => x.RuleKey == key);
        var hot = Find(Run(rule, Snap(temp: 73f)), key);
        Assert.True(hot.Active);
        Assert.Contains("(disk 0) son 3 ölçümde (yaklaşık 20 dk) 73 °C; uyarı sınırı 70 °C", hot.Message, StringComparison.Ordinal);

        Assert.DoesNotContain(Run(rule, Snap(temp: 67f)), x => x.RuleKey == key); // middle zone
        Assert.False(Find(Run(rule, Snap(temp: 60f)), key).Active);
    }

    [Theory]
    [InlineData("/nvme/0", 80f, 80f)] // the disk's own warning temperature
    [InlineData("/nvme/0", float.NaN, 70f)]
    [InlineData("/ssd/0", float.NaN, 70f)]
    [InlineData("/hdd/0", float.NaN, 55f)]
    [InlineData("/nvme/0", 255f, 70f)] // nonsensical value is ignored
    public void Temperature_threshold_prefers_drive_warning_value(string key, float warning, float expected) =>
        Assert.Equal(expected, DiskHealthRule.HotTemp(new DiskSnapshot(key, "", float.NaN, float.NaN, float.NaN, 40f, warning)));

    [Fact]
    public void Uses_disk_warning_temperature_when_available()
    {
        var rule = new DiskHealthRule();
        var warm = Snap(temp: 75f) with { WarningTemperature = 80f };
        for (int i = 0; i < 4; i++)
        {
            Assert.DoesNotContain(Run(rule, warm), x => x.Active);
        }

        var hot = warm with { Temperature = 81f };
        Run(rule, hot);
        Run(rule, hot);
        Assert.Contains(Run(rule, hot), x => x.Active && x.RuleKey == "disk-temp/nvme/0");
    }

    [Fact]
    public void A_cool_reading_in_between_resets_the_counter()
    {
        var rule = new DiskHealthRule();
        Run(rule, Snap(temp: 75f));
        Run(rule, Snap(temp: 75f));
        Run(rule, Snap(temp: 50f));
        Run(rule, Snap(temp: 75f));
        Assert.DoesNotContain(Run(rule, Snap(temp: 75f)), x => x.Active);
    }

    [Fact]
    public void Unreadable_value_gives_no_finding_no_read_gives_none()
    {
        Assert.Empty(Run(new DiskHealthRule(), Snap(used: float.NaN, spare: float.NaN, temp: float.NaN)));
        var output = new List<HealthFinding>();
        new DiskHealthRule().Evaluate(RuleTests.Input(), output);
        Assert.Empty(output);
    }

    [Fact]
    public void Long_gap_between_reads_resets_counter()
    {
        var rule = new DiskHealthRule();
        long t = 1_767_225_600;
        List<HealthFinding> At(long ts, float temp)
        {
            var output = new List<HealthFinding>();
            rule.Evaluate(RuleTests.Input() with { NowUnix = ts, Disks = [Snap(temp: temp)] }, output);
            return output;
        }

        At(t, 75f);
        At(t + 600, 75f);
        Assert.DoesNotContain(At(t + 86_400, 75f), x => x.Active); // next day: new series
        At(t + 86_400 + 600, 75f);
        Assert.Contains(At(t + 86_400 + 1200, 75f), x => x.Active);
    }

    [Fact]
    public void Disk_temperature_counters_are_independent()
    {
        var rule = new DiskHealthRule();
        var other = Snap(temp: 40f) with { Key = "/ssd/1" };
        Run(rule, Snap(temp: 75f), other);
        Run(rule, Snap(temp: 75f), other with { Temperature = 75f });
        var f = Run(rule, Snap(temp: 75f), other with { Temperature = 75f });
        Assert.True(Find(f, "disk-temp/nvme/0").Active);
        Assert.DoesNotContain(f, x => x.RuleKey == "disk-temp/ssd/1");
    }

    [Theory]
    [InlineData(0f)]
    [InlineData(127f)]
    public void Nonsensical_temperature_is_ignored(float temp)
    {
        var rule = new DiskHealthRule();
        for (int i = 0; i < 4; i++)
        {
            Assert.DoesNotContain(Run(rule, Snap(temp: temp)), x => x.RuleKey == "disk-temp/nvme/0");
        }
    }

    [Fact]
    public void SATA_disk_reads_Temperature_and_Life()
    {
        SensorInfo[] sensors =
        [
            S("/ssd/1/temperature/0", SensorKind.Temperature, "Temperature", "°C"),
            S("/ssd/1/level/20", SensorKind.Level, "Life"),
        ];
        var d = Assert.Single(DiskSnapshot.From(sensors, [new(38f), new(97f)]));
        Assert.Equal(38f, d.Temperature);
        Assert.Equal(3f, d.PercentageUsed);
        Assert.True(float.IsNaN(d.WarningTemperature));
        Assert.False(d.IsHdd);
    }

    [Fact]
    public void NVMe_health_page_and_identify_are_parsed()
    {
        var log = new byte[NvmeHealthLog.LogSize];
        log[1] = 59; // 315 K = 42 °C (little-endian)
        log[2] = 1;
        log[3] = 100;
        log[4] = 10;
        log[5] = 7;
        var identify = new byte[NvmeHealthLog.IdentifySize];
        identify[266] = 97; // 353 K = 80 °C
        identify[267] = 1;

        var d = NvmeHealthLog.Parse("/nvme/0", Model, log, identify);

        Assert.Equal(new DiskSnapshot("/nvme/0", Model, 7f, 100f, 10f, 42f, 80f), d);
        Assert.True(float.IsNaN(NvmeHealthLog.Parse("/nvme/0", Model, log, []).WarningTemperature));
        Assert.True(float.IsNaN(NvmeHealthLog.Parse("/nvme/0", Model, new byte[NvmeHealthLog.LogSize], []).Temperature));
    }

    [Fact]
    public void Reader_reads_and_turns_off_for_session_on_error()
    {
        int calls = 0;
        bool fail = false;
        var reader = new DiskHealthReader(() =>
        {
            calls++;
            return fail ? throw new InvalidOperationException("IOCTL") : [Snap()];
        });

        Assert.Single(reader.Read()!);
        fail = true;
        Assert.Null(reader.Read());
        Assert.True(reader.Failed);
        fail = false;
        Assert.Null(reader.Read());
        Assert.Equal(2, calls);
    }
}
