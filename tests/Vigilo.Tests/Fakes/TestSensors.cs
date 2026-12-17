using Vigilo.Core.Sensors;

namespace Vigilo.Tests.Fakes;

internal static class TestSensors
{
    public static SensorInfo Gpu(string name, SensorKind kind, string unit) =>
        new($"/gpu-nvidia/0/{kind.ToString().ToLowerInvariant()}/{name.Length}", HardwareKind.Gpu, "RTX 4070", kind, name, unit);

    public static readonly SensorInfo GpuTemp = new("/gpu-nvidia/0/temperature/0", HardwareKind.Gpu, "RTX 4070", SensorKind.Temperature, "GPU Core", "°C");
    public static readonly SensorInfo GpuLoad = new("/gpu-nvidia/0/load/0", HardwareKind.Gpu, "RTX 4070", SensorKind.Load, "GPU Core", "%");
    public static readonly SensorInfo CpuCore1Load = new("/amdcpu/0/load/1", HardwareKind.Cpu, "Ryzen 7", SensorKind.Load, "CPU Core #1", "%");
    public static readonly SensorInfo CpuVoltage = new("/amdcpu/0/voltage/0", HardwareKind.Cpu, "Ryzen 7", SensorKind.Voltage, "Core (SVI2 TFN)", "V");
}

/// <summary>SQLite in a temp file; each test opens its own database.</summary>
internal sealed class TempDatabase : IDisposable
{
    public TempDatabase()
    {
        Directory = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "vigilo-tests", Guid.NewGuid().ToString("N"));
        Path = System.IO.Path.Combine(Directory, "vigilo.db");
    }

    public string Directory { get; }

    public string Path { get; }

    public void Dispose()
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        try
        {
            System.IO.Directory.Delete(Directory, recursive: true);
        }
        catch (IOException)
        {
        }
    }
}
