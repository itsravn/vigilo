using System.Diagnostics;
using System.Runtime.Versioning;
using LibreHardwareMonitor.Hardware;
using Vigilo.Core.Platform;

namespace Vigilo.Core.Sensors;

/// <summary>Which hardware types LhmSource enables. Only the ones needed are enabled.</summary>
public sealed record LhmOptions
{
    /// <summary>Default for the fast tier (2 s): CPU, GPU, RAM.</summary>
    public static LhmOptions FastTier { get; } = new() { Cpu = true, Gpu = true, Memory = true };

    public bool Cpu { get; init; }
    public bool Gpu { get; init; }
    public bool Memory { get; init; }
    public bool Storage { get; init; }
    public bool Motherboard { get; init; }

    /// <summary>
    /// Diagnostic experiment (--no-nvml): turns off LHM's NVIDIA NVML connection after opening. NVML reads power and PCIe
    /// traffic on every round; per NVIDIA's documentation PCIe traffic samples for 20 ms. While off, GPU power and PCIe
    /// values are not read; GPU temperature, load and memory are still read through NVAPI.
    /// </summary>
    public bool DisableNvml { get; init; }

    /// <summary>
    /// If this returns true at open, NVIDIA cards are not read by LHM at all (their sensors are neither listed nor updated);
    /// <see cref="NvmlSource"/> reads them. NvmlSource must be opened before LHM in the sampler.
    /// </summary>
    public Func<bool>? SkipNvidiaGpu { get; init; }
}

/// <summary>
/// Source based on LibreHardwareMonitorLib. Low-level access goes only through PawnIO;
/// without PawnIO it runs in limited mode (sensors such as CPU temperature cannot be read, the app does not crash).
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class LhmSource : ISensorSource
{
    private readonly ILhmHost _host;
    private readonly Func<bool> _isPawnIoInstalled;
    private readonly Func<bool> _isElevated;

    private IHardware[] _updateOrder = [];
    private long[] _updateMaxTicks = [];
    private long[] _updateMaxCycles = [];
    private bool[] _skipUpdate = [];
    private ISensor[] _sensors = [];
    private bool[] _sensorSkipped = [];
    private SensorInfo[] _infos = [];
    private readonly Func<bool>? _skipNvidia;

    public LhmSource(LhmOptions options, Func<bool> isElevated)
        : this(new ComputerHost(options), static () => LibreHardwareMonitor.PawnIo.PawnIo.IsInstalled, isElevated, options.SkipNvidiaGpu)
    {
    }

    internal LhmSource(ILhmHost host, Func<bool> isPawnIoInstalled, Func<bool> isElevated, Func<bool>? skipNvidia = null)
    {
        _host = host;
        _skipNvidia = skipNvidia;
        _isPawnIoInstalled = isPawnIoInstalled;
        _isElevated = isElevated;
    }

    public string Name => "LHM";

    public SourceStatus Status { get; private set; } = SourceStatus.Closed;

    public string? StatusDetail { get; private set; }

    public IReadOnlyList<SensorInfo> Sensors => _infos;

    public void Open()
    {
        if (Status is SourceStatus.Full or SourceStatus.Limited)
        {
            return;
        }

        bool pawnIo = SafeCall(_isPawnIoInstalled);
        bool elevated = SafeCall(_isElevated);

        try
        {
            _host.Open();
        }
#pragma warning disable CA1031 // A driver/hardware error must never crash the app.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            Status = SourceStatus.Unavailable;
            StatusDetail = "LibreHardwareMonitor açılamadı: " + ex.Message;
            return;
        }

        var hardware = new List<IHardware>();
        var sensors = new List<ISensor>();
        bool skipNvidia = _skipNvidia is not null && SafeCall(_skipNvidia);
        foreach (var hw in _host.Hardware)
        {
            if (skipNvidia && hw.HardwareType == HardwareType.GpuNvidia)
            {
                continue; // NvmlSource okuyor
            }

            Collect(hw, hardware, sensors);
        }

        _updateOrder = [.. hardware];
        _updateMaxTicks = new long[_updateOrder.Length];
        _updateMaxCycles = new long[_updateOrder.Length];
        _sensors = [.. sensors];
        _infos = new SensorInfo[_sensors.Length];
        for (int i = 0; i < _sensors.Length; i++)
        {
            _infos[i] = Describe(_sensors[i]);

            // By default LHM keeps a 24-hour value history for every sensor in memory
            // (~260 KB per sensor). RingBuffer and SQLite keep the history, so we turn it off.
            _sensors[i].ValuesTimeWindow = TimeSpan.Zero;
        }

        // Hardware to skip is decided before the warm-up round; otherwise the expensive CPU round runs once in limited mode.
        MarkSkipped(limited: !pawnIo || !elevated);

        // First read: some sensors (e.g. some LHM GPU values) are only listed after the first Update,
        // but we fix the sensor list in Open. We call Update once to warm up the values.
        UpdateAll();

        if (!pawnIo || !elevated)
        {
            Status = SourceStatus.Limited;
            StatusDetail = (pawnIo, elevated) switch
            {
                (false, false) => "Sınırlı mod: PawnIO kurulu değil ve uygulama yönetici olarak çalışmıyor. CPU sıcaklığı ve anakart sensörleri okunamaz.",
                (false, true) => "Sınırlı mod: PawnIO kurulu değil. CPU sıcaklığı ve anakart sensörleri okunamaz. GPU verileri sürücü API'leriyle okunmaya devam eder.",
                _ => "Sınırlı mod: uygulama yönetici olarak çalışmıyor, PawnIO kullanılamaz. CPU sıcaklığı ve anakart sensörleri okunamaz.",
            };
        }
        else
        {
            Status = SourceStatus.Full;
            StatusDetail = null;
        }
    }

    /// <summary>
    /// In limited mode (no PawnIO) LHM's CPU read only provides load. Temperature and clock values are empty or 0.
    /// Yet on every round it moves the thread to each core in turn and sleeps 1 ms per core; in the self-test a single
    /// round took 359 ms. CPU load is already read from PDH, so in this mode the CPU hardware is never updated and its
    /// sensors are reported as unreadable.
    /// Assumption: PdhSource provides CPU load (DashboardLayout picks pdh/cpu/load first).
    /// </summary>
    private void MarkSkipped(bool limited)
    {
        _skipUpdate = new bool[_updateOrder.Length];
        for (int i = 0; i < _updateOrder.Length; i++)
        {
            _skipUpdate[i] = limited && Root(_updateOrder[i]).HardwareType == HardwareType.Cpu;
        }

        _sensorSkipped = new bool[_sensors.Length];
        for (int i = 0; i < _sensors.Length; i++)
        {
            _sensorSkipped[i] = limited && Root(_sensors[i].Hardware).HardwareType == HardwareType.Cpu;
        }
    }

    private static IHardware Root(IHardware hw)
    {
        while (hw.Parent is not null)
        {
            hw = hw.Parent;
        }

        return hw;
    }

    public int Poll(Span<SensorReading> destination)
    {
        if (Status is not (SourceStatus.Full or SourceStatus.Limited))
        {
            return 0;
        }

        var sensors = _sensors;
        if (destination.Length < sensors.Length)
        {
            throw new ArgumentException("Hedef dizi Sensors.Count'tan kısa.", nameof(destination));
        }

        UpdateAll();

        var skipped = _sensorSkipped;
        for (int i = 0; i < sensors.Length; i++)
        {
            float? value = i < skipped.Length && skipped[i] ? null : sensors[i].Value;
            destination[i] = new SensorReading(value ?? float.NaN);
        }

        return sensors.Length;
    }

    public void Close()
    {
        if (Status is SourceStatus.Closed)
        {
            return;
        }

        try
        {
            _host.Close();
        }
#pragma warning disable CA1031 // Driver errors on shutdown are swallowed.
        catch (Exception)
#pragma warning restore CA1031
        {
        }

        _updateOrder = [];
        _skipUpdate = [];
        _sensors = [];
        _sensorSkipped = [];
        _infos = [];
        Status = SourceStatus.Closed;
        StatusDetail = null;
    }

    public void Dispose() => Close();

    /// <summary>
    /// Longest Update time of each hardware item since the last reset, slowest first (self-test diagnostics: shows which
    /// hardware makes the sampling round longer). Called from the UI; allocates, not on the hot path.
    /// </summary>
    public IReadOnlyList<(string Name, TimeSpan Max, long MaxCycles)> UpdateTimings()
    {
        var order = _updateOrder;
        var max = _updateMaxTicks;
        var cycles = _updateMaxCycles;
        var skip = _skipUpdate;
        var list = new List<(string Name, TimeSpan Max, long MaxCycles)>(order.Length);
        for (int i = 0; i < order.Length && i < max.Length && i < cycles.Length; i++)
        {
            if (i < skip.Length && skip[i])
            {
                continue;
            }

            list.Add((order[i].Name, Stopwatch.GetElapsedTime(0, Volatile.Read(ref max[i])), Volatile.Read(ref cycles[i])));
        }

        list.Sort(static (a, b) => b.Max.CompareTo(a.Max));
        return list;
    }

    /// <summary>Can run concurrently with the sampling thread; at worst a single round at reset time is counted (diagnostics only).</summary>
    public void ResetUpdateTimings()
    {
        Array.Clear(_updateMaxTicks);
        Array.Clear(_updateMaxCycles);
    }

    private void UpdateAll()
    {
        var order = _updateOrder;
        var max = _updateMaxTicks;
        var maxCycles = _updateMaxCycles;
        var skip = _skipUpdate;
        for (int i = 0; i < order.Length; i++)
        {
            if (i < skip.Length && skip[i])
            {
                continue;
            }

            long started = Stopwatch.GetTimestamp();
            long cycles = ThreadCpu.Cycles();
            try
            {
                order[i].Update();
            }
#pragma warning disable CA1031 // An error in one hardware item must not stop the others.
            catch (Exception)
#pragma warning restore CA1031
            {
            }

            if (i < max.Length && i < maxCycles.Length)
            {
                ThreadCpu.RecordMax(ref max[i], Stopwatch.GetTimestamp() - started);
                ThreadCpu.RecordMax(ref maxCycles[i], ThreadCpu.Cycles() - cycles);
            }
        }
    }

    private static void Collect(IHardware hw, List<IHardware> hardware, List<ISensor> sensors)
    {
        hardware.Add(hw);
        foreach (var sensor in hw.Sensors)
        {
            sensors.Add(sensor);
        }

        foreach (var sub in hw.SubHardware)
        {
            Collect(sub, hardware, sensors);
        }
    }

    private static SensorInfo Describe(ISensor sensor)
    {
        var hw = sensor.Hardware;
        var root = Root(hw);

        var kind = LhmMapping.ToSensorKind(sensor.SensorType);
        return new SensorInfo(
            Id: sensor.Identifier.ToString(),
            Hardware: LhmMapping.ToHardwareKind(root.HardwareType),
            HardwareName: hw.Name,
            Kind: kind,
            Name: sensor.Name,
            Unit: LhmMapping.UnitOf(kind));
    }

    private static bool SafeCall(Func<bool> probe)
    {
        try
        {
            return probe();
        }
#pragma warning disable CA1031 // A detection error counts as "not present".
        catch (Exception)
#pragma warning restore CA1031
        {
            return false;
        }
    }
}

/// <summary>Testable boundary of the LHM Computer object.</summary>
internal interface ILhmHost
{
    IList<IHardware> Hardware { get; }

    void Open();

    void Close();
}

[SupportedOSPlatform("windows")]
internal sealed class ComputerHost(LhmOptions options) : ILhmHost
{
    private readonly Computer _computer = new()
    {
        IsCpuEnabled = options.Cpu,
        IsGpuEnabled = options.Gpu,
        IsMemoryEnabled = options.Memory,
        IsStorageEnabled = options.Storage,
        IsMotherboardEnabled = options.Motherboard,
        IsNetworkEnabled = false,
        IsControllerEnabled = false,
        IsPsuEnabled = false,
        IsBatteryEnabled = false,
        IsPowerMonitorEnabled = false,
    };

    public IList<IHardware> Hardware => _computer.Hardware;

    public void Open()
    {
        _computer.Open();
        if (options.DisableNvml)
        {
            CloseNvml();
        }
    }

    /// <summary>NvidiaML is internal in LHM; the version is pinned in Directory.Packages.props. Does nothing if not found.</summary>
    private static void CloseNvml()
    {
        var type = typeof(Computer).Assembly.GetType("LibreHardwareMonitor.Interop.NvidiaML");
        var close = type?.GetMethod("Close", System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static);
        try
        {
            close?.Invoke(null, null);
        }
#pragma warning disable CA1031 // Diagnostic experiment; if it fails, NVML stays on.
        catch (Exception)
#pragma warning restore CA1031
        {
        }
    }

    public void Close() => _computer.Close();
}
