using Vigilo.Core.Dashboard;
using Vigilo.Core.Sensors;
using Vigilo.Tests.Fakes;

namespace Vigilo.Tests.Dashboard;

public sealed class DashboardLayoutTests
{
    [Fact]
    public void Tam_katalogda_tum_alanlar_eslenir()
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
    public void Harici_GPU_tumlesik_Intele_tercih_edilir()
    {
        var layout = DashboardLayout.Resolve(DashboardCatalog.Full());
        Assert.Equal("NVIDIA GeForce RTX 4070", layout.GpuName);
        Assert.NotEqual(5, layout.GpuLoad);
    }

    [Fact]
    public void Yalnizca_tumlesik_GPU_varsa_o_kullanilir()
    {
        var sensors = DashboardCatalog.Full().Where(s => !s.Id.StartsWith("/gpu-nvidia", StringComparison.Ordinal)).ToList();
        var layout = DashboardLayout.Resolve(sensors);
        Assert.Equal("Intel UHD", layout.GpuName);
        Assert.Equal(5, layout.GpuLoad);
        Assert.Equal(-1, layout.GpuTemp);
    }

    [Fact]
    public void PDH_yoksa_CPU_yuku_LHM_toplamina_duser()
    {
        var sensors = DashboardCatalog.Full().Where(s => !s.Id.StartsWith("pdh/", StringComparison.Ordinal)).ToList();
        var layout = DashboardLayout.Resolve(sensors);
        Assert.Equal(0, layout.CpuLoad);
        Assert.Equal(-1, layout.DiskActive);
        Assert.True(layout.NetDown >= 0); // network comes from NetSource, not PDH
    }

    [Fact]
    public void Eski_PDH_ag_kimligi_de_taninir()
    {
        var sensors = new List<SensorInfo>
        {
            new("pdh/net/rx", HardwareKind.Network, "Ağ (PDH)", SensorKind.Throughput, "İndirme", "B/s"),
        };
        Assert.Equal(0, DashboardLayout.Resolve(sensors).NetDown);
    }

    [Fact]
    public void Intel_CPU_sicakligi_aday_adlardan_bulunur()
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
    public void Bos_katalogda_her_alan_eksi_bir()
    {
        var layout = DashboardLayout.Resolve([]);
        Assert.Equal(-1, layout.CpuLoad);
        Assert.Equal(-1, layout.GpuTemp);
        Assert.Empty(layout.CpuClocks);
        Assert.Equal("", layout.GpuName);
    }

    [Fact]
    public void APU_ve_harici_NVIDIA_varsa_NVIDIA_secilir()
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
}
