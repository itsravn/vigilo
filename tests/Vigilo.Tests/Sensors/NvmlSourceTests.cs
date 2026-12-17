using LibreHardwareMonitor.Hardware;
using Vigilo.Core.Sensors;
using Vigilo.Tests.Fakes;

namespace Vigilo.Tests.Sensors;

public sealed class NvmlSourceTests
{
    private sealed class FakeNvml : INvml
    {
        public bool InitOk { get; init; } = true;
        public int Count { get; init; } = 1;
        public bool PowerSupported { get; init; } = true;
        public int Shutdowns { get; private set; }

        public bool Init() => InitOk;
        public void Shutdown() => Shutdowns++;
        public int DeviceCount() => Count;
        public string Name(int device) => "NVIDIA GeForce RTX 4050 Laptop GPU";
        public uint? Temperature(int device) => 61;
        public (uint Gpu, uint Memory)? Utilization(int device) => (97, 40);
        public (ulong Total, ulong Used)? Memory(int device) => (6144UL << 20, 962UL << 20);
        public uint? Clock(int device, int clockType) => clockType == 0 ? 2505u : 8001u;
        public uint? PowerMilliwatts(int device) => PowerSupported ? 85_250u : null;
    }

    [Fact]
    public void LHM_ile_ayni_kimliklerle_okur()
    {
        using var source = new NvmlSource(new FakeNvml { PowerSupported = false });
        source.Open();
        Assert.Equal(SourceStatus.Full, source.Status);
        var ids = source.Sensors.Select(s => s.Id).ToArray();
        Assert.Contains("/gpu-nvidia/0/temperature/0", ids);
        Assert.Contains("/gpu-nvidia/0/load/0", ids);
        Assert.Contains("/gpu-nvidia/0/clock/0", ids);
        Assert.Contains("/gpu-nvidia/0/smalldata/1", ids);
        Assert.Contains("/gpu-nvidia/0/power/0", ids);
        Assert.All(source.Sensors, s => Assert.Equal(HardwareKind.Gpu, s.Hardware));

        var r = new SensorReading[source.Sensors.Count];
        Assert.Equal(r.Length, source.Poll(r));
        float V(string id) => r[Array.IndexOf(ids, id)].Value;
        Assert.Equal(61f, V("/gpu-nvidia/0/temperature/0"));
        Assert.Equal(97f, V("/gpu-nvidia/0/load/0"));
        Assert.Equal(2505f, V("/gpu-nvidia/0/clock/0"));
        Assert.Equal(962f, V("/gpu-nvidia/0/smalldata/1"));
        Assert.Equal(6144f, V("/gpu-nvidia/0/smalldata/2"));
        Assert.True(float.IsNaN(V("/gpu-nvidia/0/power/0"))); // desteklenmiyor
    }

    [Fact]
    public void Panel_duzeni_NVML_sensorlerini_bulur()
    {
        using var source = new NvmlSource(new FakeNvml());
        source.Open();
        var layout = Vigilo.Core.Dashboard.DashboardLayout.Resolve(source.Sensors);
        Assert.True(layout.GpuTemp >= 0 && layout.GpuLoad >= 0 && layout.GpuClock >= 0 && layout.GpuPower >= 0 && layout.VramUsed >= 0);
    }

    [Theory]
    [InlineData(false, 1)]
    [InlineData(true, 0)]
    public void NVML_yoksa_kullanilamaz_olur(bool initOk, int count)
    {
        using var source = new NvmlSource(new FakeNvml { InitOk = initOk, Count = count });
        source.Open();
        Assert.Equal(SourceStatus.Unavailable, source.Status);
        Assert.Empty(source.Sensors);
        Assert.Equal(0, source.Poll(new SensorReading[1]));
    }

    [Fact]
    public void LHM_NVIDIA_kartini_istenince_atlar()
    {
        var host = new FakeLhmHost();
        var gpu = new FakeHardware("/gpu-nvidia/0", "RTX", HardwareType.GpuNvidia);
        gpu.AddSensor("GPU Core", SensorType.Temperature, 0, 60f);
        var cpu = new FakeHardware("/intelcpu/0", "i7", HardwareType.Cpu);
        cpu.AddSensor("CPU Total", SensorType.Load, 0, 5f);
        host.Items.Add(cpu);
        host.Items.Add(gpu);

        using var skip = new LhmSource(host, () => true, () => true, () => true);
        skip.Open();
        Assert.DoesNotContain(skip.Sensors, s => s.Hardware == HardwareKind.Gpu);
        skip.Poll(new SensorReading[skip.Sensors.Count]);
        Assert.Equal(0, gpu.UpdateCount);

        using var keep = new LhmSource(host, () => true, () => true, () => false);
        keep.Open();
        Assert.Contains(keep.Sensors, s => s.Hardware == HardwareKind.Gpu);
    }
}
