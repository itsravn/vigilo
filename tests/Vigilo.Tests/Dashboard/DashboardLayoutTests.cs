using Vigilo.Core.Dashboard;
using Vigilo.Core.Sensors;
using Vigilo.Tests.Fakes;

namespace Vigilo.Tests.Dashboard;

public sealed class DashboardLayoutTests
{
    [Fact]
    public void Full_catalog_maps_every_field()
    {
        var layout = DashboardLayout.Resolve(DashboardCatalog.Full());

        Assert.Equal(15, layout.CpuLoad); // PDH "CPU Utility", the same value as Task Manager
        Assert.Equal(1, layout.CpuTemp);
        Assert.Equal([2, 3], layout.CpuClocks);
        Assert.Equal(4, layout.CpuPower);
        Assert.Equal(6, layout.GpuTemp);
        Assert.Equal(7, layout.GpuLoad);
        Assert.Equal(8, layout.GpuClock);
        Assert.Equal(9, layout.GpuPower);
        Assert.Equal(10, layout.VramUsed);
        Assert.Equal(11, layout.VramTotal);
        Assert.Equal(12, layout.RamUsed);
        Assert.Equal(13, layout.RamAvailable);
        Assert.Equal(14, layout.RamLoad);
        Assert.Equal(16, layout.DiskActive);
        Assert.Equal(17, layout.DiskRead);
        Assert.Equal(18, layout.DiskWrite);
        Assert.Equal(19, layout.NetDown);
        Assert.Equal(20, layout.NetUp);
        Assert.Equal("AMD Ryzen 7 7800X3D", layout.CpuName);
    }

    [Fact]
    public void Discrete_GPU_is_preferred_over_integrated_Intel()
    {
        var layout = DashboardLayout.Resolve(DashboardCatalog.Full());
        Assert.Equal("NVIDIA GeForce RTX 4070", layout.GpuName);
        Assert.NotEqual(5, layout.GpuLoad);
    }

    [Fact]
    public void Integrated_GPU_is_used_when_it_is_the_only_one()
    {
        var sensors = DashboardCatalog.Full().Where(s => !s.Id.StartsWith("/gpu-nvidia", StringComparison.Ordinal)).ToList();
        var layout = DashboardLayout.Resolve(sensors);
        Assert.Equal("Intel UHD", layout.GpuName);
        Assert.Equal(5, layout.GpuLoad);
        Assert.Equal(-1, layout.GpuTemp);
    }

    [Fact]
    public void CPU_load_falls_back_to_LHM_total_without_PDH()
    {
        var sensors = DashboardCatalog.Full().Where(s => !s.Id.StartsWith("pdh/", StringComparison.Ordinal)).ToList();
        var layout = DashboardLayout.Resolve(sensors);
        Assert.Equal(0, layout.CpuLoad);
        Assert.Equal(-1, layout.DiskActive);
        Assert.True(layout.NetDown >= 0); // network comes from NetSource, not PDH
    }

    [Fact]
    public void Old_PDH_network_id_is_recognized_too()
    {
        var sensors = new List<SensorInfo>
        {
            new("pdh/net/rx", HardwareKind.Network, "Ağ (PDH)", SensorKind.Throughput, "İndirme", "B/s"),
        };
        Assert.Equal(0, DashboardLayout.Resolve(sensors).NetDown);
    }

    [Fact]
    public void Intel_CPU_temperature_is_found_from_candidate_names()
    {
        var sensors = new List<SensorInfo>
        {
            new("/intelcpu/0/temperature/0", HardwareKind.Cpu, "Intel Core i5-13600K", SensorKind.Temperature, "CPU Core #1", "°C"),
            new("/intelcpu/0/temperature/9", HardwareKind.Cpu, "Intel Core i5-13600K", SensorKind.Temperature, "CPU Package", "°C"),
            new("/intelcpu/0/clock/1", HardwareKind.Cpu, "Intel Core i5-13600K", SensorKind.Clock, "P-Core #1", "MHz"),
        };
        var layout = DashboardLayout.Resolve(sensors);
        Assert.Equal(1, layout.CpuTemp);
        Assert.Equal([2], layout.CpuClocks);
    }

    [Fact]
    public void Empty_catalog_gives_minus_one_everywhere()
    {
        var layout = DashboardLayout.Resolve([]);
        Assert.Equal(-1, layout.CpuLoad);
        Assert.Equal(-1, layout.GpuTemp);
        Assert.Empty(layout.CpuClocks);
        Assert.Equal("", layout.GpuName);
    }

    [Fact]
    public void APU_and_discrete_NVIDIA_picks_NVIDIA()
    {
        var sensors = new List<SensorInfo>
        {
            new("/gpu-amd/0/temperature/0", HardwareKind.Gpu, "AMD Radeon(TM) Graphics", SensorKind.Temperature, "GPU Core", "°C"),
            new("/gpu-nvidia/0/temperature/0", HardwareKind.Gpu, "NVIDIA GeForce RTX 4060", SensorKind.Temperature, "GPU Core", "°C"),
        };
        var layout = DashboardLayout.Resolve(sensors);
        Assert.Equal("NVIDIA GeForce RTX 4060", layout.GpuName);
        Assert.Equal(1, layout.GpuTemp);
    }

    [Fact]
    public void APU_and_discrete_AMD_picks_discrete_AMD()
    {
        var sensors = new List<SensorInfo>
        {
            new("/gpu-amd/0/temperature/0", HardwareKind.Gpu, "AMD Radeon(TM) Graphics", SensorKind.Temperature, "GPU Core", "°C"),
            new("/gpu-amd/1/temperature/0", HardwareKind.Gpu, "AMD Radeon RX 7800 XT", SensorKind.Temperature, "GPU Core", "°C"),
        };
        var layout = DashboardLayout.Resolve(sensors);
        Assert.Equal("AMD Radeon RX 7800 XT", layout.GpuName);
        Assert.Equal(1, layout.GpuTemp);
    }

    [Fact]
    public void Physical_RAM_is_preferred_over_virtual_memory_listed_first()
    {
        var sensors = new List<SensorInfo>
        {
            new("/vram/data/2", HardwareKind.Memory, "Virtual Memory", SensorKind.Data, "Memory Used", "GB"),
            new("/vram/data/3", HardwareKind.Memory, "Virtual Memory", SensorKind.Data, "Memory Available", "GB"),
            new("/vram/load/1", HardwareKind.Memory, "Virtual Memory", SensorKind.Load, "Memory", "%"),
            new("/ram/data/0", HardwareKind.Memory, "Total Memory", SensorKind.Data, "Memory Used", "GB"),
            new("/ram/data/1", HardwareKind.Memory, "Total Memory", SensorKind.Data, "Memory Available", "GB"),
            new("/ram/load/0", HardwareKind.Memory, "Total Memory", SensorKind.Load, "Memory", "%"),
        };
        var layout = DashboardLayout.Resolve(sensors);
        Assert.Equal(3, layout.RamUsed);
        Assert.Equal(4, layout.RamAvailable);
        Assert.Equal(5, layout.RamLoad);
    }
}
