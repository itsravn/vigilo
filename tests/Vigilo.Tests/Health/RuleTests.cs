using Vigilo.Core.Dashboard;
using Vigilo.Core.Health;
using Vigilo.Core.Health.Rules;
using Vigilo.Core.Sampling;
using Vigilo.Core.Sensors;
using Vigilo.Tests.Fakes;

namespace Vigilo.Tests.Health;

public sealed class RuleTests
{
    private const long Now = 1_767_225_600;
    private const int Window = 300; // 10 dk × 2 sn

    internal static readonly HealthSensors Sensors = new(0, 1, 2, "/ram/load/0", "/vmem/load/0", "/gpu-nvidia/0/load/0", "RTX 4050");

    /// <summary>The first `high` samples are `highValue`, the rest `lowValue`.</summary>
    internal static float[] Series(int high, float highValue, float lowValue = 40f, int length = Window)
    {
        var values = new float[length];
        for (int i = 0; i < length; i++)
        {
            values[i] = i < high ? highValue : lowValue;
        }

        return values;
    }

    internal static HealthInput Input(float[]? ram = null, float[]? commit = null, float[]? gpu = null, double idle = 0, bool fullScreen = false) =>
        new(Now, Sensors, ram ?? Series(0, 0), commit ?? Series(0, 0), gpu ?? Series(0, 0), idle, fullScreen);

    private static HealthFinding? Run(IHealthRule rule, HealthInput input)
    {
        var output = new List<HealthFinding>();
        rule.Evaluate(input, output);
        return output.SingleOrDefault();
    }

    [Fact]
    public void Warns_when_RAM_is_mostly_above_90_percent()
    {
        var f = Run(new RamPressureRule(), Input(ram: Series(250, 94f)));
        Assert.NotNull(f);
        Assert.True(f.Active);
        Assert.Equal(RamPressureRule.Key, f.RuleKey);
        Assert.Equal("/ram/load/0", f.SensorKey);
        Assert.Contains("RAM", f.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Short_RAM_spike_does_not_warn()
    {
        var f = Run(new RamPressureRule(), Input(ram: Series(120, 97f)));
        Assert.NotNull(f);
        Assert.False(f.Active);
    }

    [Fact]
    public void RAM_at_89_percent_does_not_warn()
    {
        var f = Run(new RamPressureRule(), Input(ram: Series(Window, 89f)));
        Assert.False(f!.Active);
    }

    [Fact]
    public void Virtual_memory_message_when_only_virtual_memory_is_full()
    {
        var f = Run(new RamPressureRule(), Input(ram: Series(0, 0, 60f), commit: Series(Window, 95f)));
        Assert.True(f!.Active);
        Assert.Equal("/vmem/load/0", f.SensorKey);
        Assert.Contains("Sanal bellek", f.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void RAM_rule_gives_no_finding_without_enough_data()
    {
        Assert.Null(Run(new RamPressureRule(), Input(ram: Series(100, 95f, 95f, length: 100), commit: [])));
        Assert.Null(Run(new RamPressureRule(), Input(ram: Series(Window, float.NaN, float.NaN), commit: [])));
    }

    [Fact]
    public void Warns_if_GPU_works_while_idle()
    {
        var f = Run(new IdleLoadRule(), Input(gpu: Series(280, 55f, 5f), idle: 900));
        Assert.NotNull(f);
        Assert.True(f.Active);
        Assert.Contains("15 dakikadır boşta", f.Message, StringComparison.Ordinal);
        Assert.Contains("RTX 4050", f.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(300, false)] // user touched it 5 min ago
    [InlineData(900, true)]  // fullscreen (movie) open
    public void No_warning_when_user_present_or_fullscreen(double idle, bool fullScreen)
    {
        var f = Run(new IdleLoadRule(), Input(gpu: Series(Window, 80f), idle: idle, fullScreen: fullScreen));
        Assert.False(f!.Active);
    }

    [Fact]
    public void Low_GPU_load_while_idle_does_not_warn()
    {
        var f = Run(new IdleLoadRule(), Input(gpu: Series(Window, 25f), idle: 3600));
        Assert.False(f!.Active);
        var spike = Run(new IdleLoadRule(), Input(gpu: Series(100, 90f, 5f), idle: 3600));
        Assert.False(spike!.Active);
    }

    [Fact]
    public void Idle_rule_gives_no_finding_without_GPU_data() =>
        Assert.Null(Run(new IdleLoadRule(), Input(gpu: [], idle: 3600)));

    [Fact]
    public void Sensors_separate_physical_and_virtual_memory()
    {
        SensorInfo[] sensors =
        [
            new("/vram/load/0", HardwareKind.Memory, "Virtual Memory", SensorKind.Load, "Memory", "%"),
            new("/ram/load/0", HardwareKind.Memory, "Total Memory", SensorKind.Load, "Memory", "%"),
            TestSensors.GpuLoad,
        ];
        var s = HealthSensors.Resolve(sensors, DashboardLayout.Resolve(sensors));

        Assert.Equal(1, s.RamLoad);
        Assert.Equal(0, s.CommitLoad);
        Assert.Equal(2, s.GpuLoad);
        Assert.Equal("RTX 4070", s.GpuName);
        Assert.Equal(TestSensors.GpuLoad.Id, s.GpuKey);
        Assert.Null(s.GpuTempKey); // no temperature sensor
    }

    [Fact]
    public void Sensors_find_GPU_temperature()
    {
        SensorInfo[] sensors = [TestSensors.GpuLoad, TestSensors.GpuTemp];
        var s = HealthSensors.Resolve(sensors, DashboardLayout.Resolve(sensors));
        Assert.Equal(TestSensors.GpuTemp.Id, s.GpuTempKey);
    }

    [Fact]
    public void Input_is_copied_from_RingBuffer()
    {
        var ring = new RingBuffer(5);
        ring.Initialize([TestSensors.GpuLoad]);
        for (int i = 0; i < 7; i++)
        {
            ring.OnSample(Now + i, [new SensorReading(i)], [true]);
        }

        var input = HealthInput.From(ring, new HealthSensors(-1, -1, 0, null, null, null, ""), Now, 0, false);
        Assert.Equal([2f, 3f, 4f, 5f, 6f], input.GpuLoad);
        Assert.Empty(input.RamLoad);
    }

    [Fact]
    public void Input_skips_samples_older_than_10_minutes()
    {
        var ring = new RingBuffer(10);
        ring.Initialize([TestSensors.GpuLoad]);
        ring.OnSample(Now - 7200, [new SensorReading(99)], [true]); // before the pause
        ring.OnSample(Now - 601, [new SensorReading(98)], [true]);
        ring.OnSample(Now - 600, [new SensorReading(1)], [true]);
        ring.OnSample(Now - 2, [new SensorReading(2)], [true]);

        var input = HealthInput.From(ring, new HealthSensors(-1, -1, 0, null, null, null, ""), Now, 0, false);
        Assert.Equal([1f, 2f], input.GpuLoad);
    }
}
