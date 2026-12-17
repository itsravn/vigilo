using Vigilo.Core.Sampling;
using Vigilo.Core.Dashboard;
using Vigilo.Core.Sensors;

namespace Vigilo.Tests.Fakes;

/// <summary>ISeriesReader returning a fixed series per sensor index; the last element is the "current" value.</summary>
internal sealed class FakeSeries : ISeriesReader
{
    private readonly Dictionary<int, float[]> _series = [];

    public FakeSeries Set(int index, params float[] values)
    {
        if (index >= 0)
        {
            _series[index] = values;
        }

        return this;
    }

    public float Latest(int sensorIndex) =>
        _series.TryGetValue(sensorIndex, out var v) && v.Length > 0 ? v[^1] : float.NaN;

    public SeriesStats Stats(int sensorIndex) =>
        _series.TryGetValue(sensorIndex, out var v) ? SeriesStats.From(v) : SeriesStats.Empty;
}

/// <summary>Sensor catalog of a typical gaming PC (AMD CPU + Intel iGPU + NVIDIA GPU + PDH).</summary>
internal static class DashboardCatalog
{
    public static List<SensorInfo> Full() =>
    [
        new("/amdcpu/0/load/0", HardwareKind.Cpu, "AMD Ryzen 7 7800X3D", SensorKind.Load, "CPU Total", "%"),
        new("/amdcpu/0/temperature/2", HardwareKind.Cpu, "AMD Ryzen 7 7800X3D", SensorKind.Temperature, "Core (Tctl/Tdie)", "°C"),
        new("/amdcpu/0/clock/1", HardwareKind.Cpu, "AMD Ryzen 7 7800X3D", SensorKind.Clock, "Core #1", "MHz"),
        new("/amdcpu/0/clock/2", HardwareKind.Cpu, "AMD Ryzen 7 7800X3D", SensorKind.Clock, "Core #2", "MHz"),
        new("/amdcpu/0/power/0", HardwareKind.Cpu, "AMD Ryzen 7 7800X3D", SensorKind.Power, "Package", "W"),
        new("/gpu-intel-integrated/0/load/0", HardwareKind.Gpu, "Intel UHD", SensorKind.Load, "D3D 3D", "%"),
        new("/gpu-nvidia/0/temperature/0", HardwareKind.Gpu, "NVIDIA GeForce RTX 4070", SensorKind.Temperature, "GPU Core", "°C"),
        new("/gpu-nvidia/0/load/0", HardwareKind.Gpu, "NVIDIA GeForce RTX 4070", SensorKind.Load, "GPU Core", "%"),
        new("/gpu-nvidia/0/clock/0", HardwareKind.Gpu, "NVIDIA GeForce RTX 4070", SensorKind.Clock, "GPU Core", "MHz"),
        new("/gpu-nvidia/0/power/0", HardwareKind.Gpu, "NVIDIA GeForce RTX 4070", SensorKind.Power, "GPU Package", "W"),
        new("/gpu-nvidia/0/smalldata/1", HardwareKind.Gpu, "NVIDIA GeForce RTX 4070", SensorKind.SmallData, "GPU Memory Used", "MB"),
        new("/gpu-nvidia/0/smalldata/2", HardwareKind.Gpu, "NVIDIA GeForce RTX 4070", SensorKind.SmallData, "GPU Memory Total", "MB"),
        new("/ram/data/0", HardwareKind.Memory, "Generic Memory", SensorKind.Data, "Memory Used", "GB"),
        new("/ram/data/1", HardwareKind.Memory, "Generic Memory", SensorKind.Data, "Memory Available", "GB"),
        new("/ram/load/0", HardwareKind.Memory, "Generic Memory", SensorKind.Load, "Memory", "%"),
        new("pdh/cpu/load", HardwareKind.Cpu, "CPU (PDH)", SensorKind.Load, "CPU Total (PDH)", "%"),
        new("pdh/disk/active", HardwareKind.Storage, "Disk (PDH)", SensorKind.Load, "Active Time", "%"),
        new("pdh/disk/read", HardwareKind.Storage, "Disk (PDH)", SensorKind.Throughput, "Read Rate", "B/s"),
        new("pdh/disk/write", HardwareKind.Storage, "Disk (PDH)", SensorKind.Throughput, "Write Rate", "B/s"),
        new("net/rx", HardwareKind.Network, "Network", SensorKind.Throughput, "Download", "B/s"),
        new("net/tx", HardwareKind.Network, "Network", SensorKind.Throughput, "Upload", "B/s"),
    ];
}
