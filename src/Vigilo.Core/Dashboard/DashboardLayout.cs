using Vigilo.Core.Sensors;

namespace Vigilo.Core.Dashboard;

/// <summary>
/// Which sensor feeds each panel card and the tray icon. Sensor names vary by motherboard and driver, so for each
/// value candidate names are tried in priority order. A value that is not found is -1.
/// </summary>
public sealed record DashboardLayout
{
    public int CpuLoad { get; init; } = -1;
    public int CpuTemp { get; init; } = -1;
    public int[] CpuClocks { get; init; } = [];
    public int CpuPower { get; init; } = -1;
    public int GpuTemp { get; init; } = -1;
    public int GpuLoad { get; init; } = -1;
    public int GpuClock { get; init; } = -1;
    public int GpuPower { get; init; } = -1;
    public int VramUsed { get; init; } = -1;
    public int VramTotal { get; init; } = -1;
    public int RamUsed { get; init; } = -1;
    public int RamAvailable { get; init; } = -1;
    public int RamLoad { get; init; } = -1;
    public int DiskActive { get; init; } = -1;
    public int DiskRead { get; init; } = -1;
    public int DiskWrite { get; init; } = -1;
    public int NetDown { get; init; } = -1;
    public int NetUp { get; init; } = -1;

    public string CpuName { get; init; } = "";
    public string GpuName { get; init; } = "";

    public static DashboardLayout Resolve(IReadOnlyList<SensorInfo> sensors)
    {
        ArgumentNullException.ThrowIfNull(sensors);
        string gpuHardware = PickGpu(sensors);
        string cpuHardware = FirstHardware(sensors, HardwareKind.Cpu);

        int Find(HardwareKind hw, SensorKind kind, string? hardwareName, params string[] names)
        {
            foreach (string name in names)
            {
                for (int i = 0; i < sensors.Count; i++)
                {
                    var s = sensors[i];
                    if (s.Hardware == hw && s.Kind == kind && Matches(s, hardwareName)
                        && string.Equals(s.Name, name, StringComparison.OrdinalIgnoreCase))
                    {
                        return i;
                    }
                }
            }

            return -1;
        }

        int FirstOf(HardwareKind hw, SensorKind kind, string? hardwareName)
        {
            for (int i = 0; i < sensors.Count; i++)
            {
                if (sensors[i].Hardware == hw && sensors[i].Kind == kind && Matches(sensors[i], hardwareName))
                {
                    return i;
                }
            }

            return -1;
        }

        int ById(string id)
        {
            for (int i = 0; i < sensors.Count; i++)
            {
                if (sensors[i].Id == id)
                {
                    return i;
                }
            }

            return -1;
        }

        int FindPhysicalMemory(SensorKind kind, string name)
        {
            for (int i = 0; i < sensors.Count; i++)
            {
                var s = sensors[i];
                if (s.Hardware == HardwareKind.Memory && s.Kind == kind
                    && !IsVirtualMemory(s)
                    && string.Equals(s.Name, name, StringComparison.OrdinalIgnoreCase))
                {
                    return i;
                }
            }

            return -1;
        }

        static int Or(int a, int b) => a >= 0 ? a : b;

        var cpuClocks = new List<int>();
        for (int i = 0; i < sensors.Count; i++)
        {
            var s = sensors[i];
            if (s.Hardware == HardwareKind.Cpu && s.Kind == SensorKind.Clock && Matches(s, cpuHardware)
                && (s.Name.StartsWith("Core #", StringComparison.OrdinalIgnoreCase)
                    || s.Name.StartsWith("P-Core #", StringComparison.OrdinalIgnoreCase)))
            {
                cpuClocks.Add(i);
            }
        }

        return new DashboardLayout
        {
            CpuName = cpuHardware,
            GpuName = gpuHardware,
            CpuLoad = Or(ById("pdh/cpu/load"), Find(HardwareKind.Cpu, SensorKind.Load, cpuHardware, "CPU Total")),
            CpuTemp = Or(
                Find(HardwareKind.Cpu, SensorKind.Temperature, cpuHardware, "Core (Tctl/Tdie)", "CPU Package", "Core (Tctl)", "Tctl/Tdie", "Core Average", "Core Max"),
                FirstOf(HardwareKind.Cpu, SensorKind.Temperature, cpuHardware)),
            CpuClocks = [.. cpuClocks],
            CpuPower = Or(Find(HardwareKind.Cpu, SensorKind.Power, cpuHardware, "Package", "CPU Package"), FirstOf(HardwareKind.Cpu, SensorKind.Power, cpuHardware)),
            GpuTemp = Or(Find(HardwareKind.Gpu, SensorKind.Temperature, gpuHardware, "GPU Core"), FirstOf(HardwareKind.Gpu, SensorKind.Temperature, gpuHardware)),
            GpuLoad = Or(Find(HardwareKind.Gpu, SensorKind.Load, gpuHardware, "GPU Core", "D3D 3D"), FirstOf(HardwareKind.Gpu, SensorKind.Load, gpuHardware)),
            GpuClock = Find(HardwareKind.Gpu, SensorKind.Clock, gpuHardware, "GPU Core"),
            GpuPower = Or(Find(HardwareKind.Gpu, SensorKind.Power, gpuHardware, "GPU Package", "GPU Power", "GPU Board Power"), FirstOf(HardwareKind.Gpu, SensorKind.Power, gpuHardware)),
            VramUsed = Find(HardwareKind.Gpu, SensorKind.SmallData, gpuHardware, "GPU Memory Used", "D3D Dedicated Memory Used"),
            VramTotal = Find(HardwareKind.Gpu, SensorKind.SmallData, gpuHardware, "GPU Memory Total", "D3D Dedicated Memory Total"),
            RamUsed = Or(FindPhysicalMemory(SensorKind.Data, "Memory Used"), Find(HardwareKind.Memory, SensorKind.Data, null, "Memory Used")),
            RamAvailable = Or(FindPhysicalMemory(SensorKind.Data, "Memory Available"), Find(HardwareKind.Memory, SensorKind.Data, null, "Memory Available")),
            RamLoad = Or(FindPhysicalMemory(SensorKind.Load, "Memory"), Find(HardwareKind.Memory, SensorKind.Load, null, "Memory")),
            DiskActive = ById("pdh/disk/active"),
            DiskRead = ById("pdh/disk/read"),
            DiskWrite = ById("pdh/disk/write"),
            NetDown = Or(ById("net/rx"), ById("pdh/net/rx")),
            NetUp = Or(ById("net/tx"), ById("pdh/net/tx")),
        };
    }

    private static bool Matches(SensorInfo sensor, string? hardwareName) =>
        hardwareName is null || string.Equals(sensor.HardwareName, hardwareName, StringComparison.Ordinal);

    private static bool IsVirtualMemory(SensorInfo sensor) =>
        sensor.HardwareName.Contains("Virtual", StringComparison.OrdinalIgnoreCase)
        || sensor.Name.Contains("Virtual", StringComparison.OrdinalIgnoreCase)
        || sensor.Id.StartsWith("/vram/", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// With several GPUs, picks the one that matters for gaming: NVIDIA, discrete AMD, others, integrated AMD, Intel last.
    /// (With a Ryzen APU + discrete NVIDIA or discrete AMD, the discrete card is picked instead of the integrated GPU.)
    /// </summary>
    private static string PickGpu(IReadOnlyList<SensorInfo> sensors)
    {
        string best = "";
        int bestRank = int.MaxValue;
        foreach (var s in sensors)
        {
            if (s.Hardware != HardwareKind.Gpu)
            {
                continue;
            }

            int rank = s.Id.Contains("nvidia", StringComparison.OrdinalIgnoreCase) ? 0
                : s.Id.Contains("amd", StringComparison.OrdinalIgnoreCase) ? (IsIntegratedAmd(s.HardwareName) ? 3 : 1)
                : s.Id.Contains("intel", StringComparison.OrdinalIgnoreCase) ? 4
                : 2;
            if (rank < bestRank)
            {
                best = s.HardwareName;
                bestRank = rank;
            }
        }

        return best;
    }

    private static bool IsIntegratedAmd(string hardwareName) =>
        hardwareName.Equals("AMD Radeon(TM) Graphics", StringComparison.OrdinalIgnoreCase)
        || hardwareName.Equals("AMD Radeon Graphics", StringComparison.OrdinalIgnoreCase);

    /// <summary>Name of the first LHM hardware item (PDH's "(PDH)" virtual hardware is skipped).</summary>
    private static string FirstHardware(IReadOnlyList<SensorInfo> sensors, HardwareKind kind)
    {
        foreach (var s in sensors)
        {
            if (s.Hardware == kind && !s.Id.StartsWith("pdh/", StringComparison.Ordinal))
            {
                return s.HardwareName;
            }
        }

        return "";
    }
}
