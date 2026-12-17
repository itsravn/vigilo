using LibreHardwareMonitor.Hardware;

namespace Vigilo.Core.Sensors;

/// <summary>LibreHardwareMonitor türlerini Vigilo modellerine çevirir.</summary>
internal static class LhmMapping
{
    public static HardwareKind ToHardwareKind(HardwareType type) => type switch
    {
        HardwareType.Cpu => HardwareKind.Cpu,
        HardwareType.GpuNvidia or HardwareType.GpuAmd or HardwareType.GpuIntel => HardwareKind.Gpu,
        HardwareType.Memory => HardwareKind.Memory,
        HardwareType.Storage => HardwareKind.Storage,
        HardwareType.Network => HardwareKind.Network,
        HardwareType.Motherboard or HardwareType.SuperIO or HardwareType.EmbeddedController => HardwareKind.Motherboard,
        _ => HardwareKind.Other,
    };

    public static SensorKind ToSensorKind(SensorType type) => type switch
    {
        SensorType.Load => SensorKind.Load,
        SensorType.Temperature => SensorKind.Temperature,
        SensorType.Clock => SensorKind.Clock,
        SensorType.Power => SensorKind.Power,
        SensorType.Voltage => SensorKind.Voltage,
        SensorType.Current => SensorKind.Current,
        SensorType.Fan => SensorKind.Fan,
        SensorType.Data => SensorKind.Data,
        SensorType.SmallData => SensorKind.SmallData,
        SensorType.Throughput => SensorKind.Throughput,
        SensorType.Level => SensorKind.Level,
        SensorType.Control => SensorKind.Control,
        SensorType.Frequency => SensorKind.Frequency,
        SensorType.Energy => SensorKind.Energy,
        SensorType.TimeSpan => SensorKind.TimeSpan,
        _ => SensorKind.Other,
    };

    public static string UnitOf(SensorKind kind) => kind switch
    {
        SensorKind.Load or SensorKind.Level or SensorKind.Control => "%",
        SensorKind.Temperature => "°C",
        SensorKind.Clock => "MHz",
        SensorKind.Power => "W",
        SensorKind.Voltage => "V",
        SensorKind.Current => "A",
        SensorKind.Fan => "RPM",
        SensorKind.Data => "GB",
        SensorKind.SmallData => "MB",
        SensorKind.Throughput => "B/s",
        SensorKind.Frequency => "Hz",
        SensorKind.Energy => "mWh",
        SensorKind.TimeSpan => "s",
        _ => "",
    };
}
