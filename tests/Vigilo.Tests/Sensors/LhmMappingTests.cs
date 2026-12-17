using LibreHardwareMonitor.Hardware;
using Vigilo.Core.Sensors;

namespace Vigilo.Tests.Sensors;

public sealed class LhmMappingTests
{
    [Theory]
    [InlineData(HardwareType.GpuNvidia, HardwareKind.Gpu)]
    [InlineData(HardwareType.GpuAmd, HardwareKind.Gpu)]
    [InlineData(HardwareType.GpuIntel, HardwareKind.Gpu)]
    [InlineData(HardwareType.Cpu, HardwareKind.Cpu)]
    [InlineData(HardwareType.SuperIO, HardwareKind.Motherboard)]
    [InlineData(HardwareType.Storage, HardwareKind.Storage)]
    [InlineData(HardwareType.Psu, HardwareKind.Other)]
    public void Donanim_turleri_eslenir(HardwareType lhm, HardwareKind expected) =>
        Assert.Equal(expected, LhmMapping.ToHardwareKind(lhm));

    [Theory]
    [InlineData(SensorType.Temperature, "°C")]
    [InlineData(SensorType.Load, "%")]
    [InlineData(SensorType.Power, "W")]
    [InlineData(SensorType.Clock, "MHz")]
    [InlineData(SensorType.SmallData, "MB")]
    public void Sensor_birimleri_eslenir(SensorType lhm, string unit) =>
        Assert.Equal(unit, LhmMapping.UnitOf(LhmMapping.ToSensorKind(lhm)));

    [Fact]
    public void Her_LHM_sensor_turu_bir_SensorKind_degerine_eslenir()
    {
        foreach (var type in Enum.GetValues<SensorType>())
        {
            Assert.True(Enum.IsDefined(LhmMapping.ToSensorKind(type)));
        }
    }
}
