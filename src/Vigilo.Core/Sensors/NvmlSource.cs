using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;

namespace Vigilo.Core.Sensors;

/// <summary>The small subset of NVML in use (testable boundary). Unreadable values are null.</summary>
internal interface INvml
{
    bool Init();

    void Shutdown();

    int DeviceCount();

    string Name(int device);

    uint? Temperature(int device);

    (uint Gpu, uint Memory)? Utilization(int device);

    (ulong Total, ulong Used)? Memory(int device);

    uint? Clock(int device, int clockType);

    uint? PowerMilliwatts(int device);
}

/// <summary>
/// Reads NVIDIA cards directly through NVML (instead of LHM's NVIDIA path). LHM makes dozens of calls per round,
/// including NVAPI, D3DKMT, I2C and NVML PCIe traffic (20 ms sampling); in the self-test one round took 39 ms of CPU and
/// broke the single-core peak budget (20 ms in 2 s). Here it is 6 light NVML calls per card per round; no PCIe.
/// Sensor ids and names match LHM's (history and panel layout stay intact). Without NVML the source is Unavailable
/// and LHM keeps reading NVIDIA (see <see cref="LhmOptions.SkipNvidiaGpu"/>).
/// nvml.dll is only loaded from System32 by full path.
/// </summary>
public sealed class NvmlSource : ISensorSource
{
    private const int ClockGraphics = 0, ClockMemory = 2;
    private const int PerDevice = 8;

    private readonly INvml _nvml;
    private SensorInfo[] _infos = [];
    private int _devices;

    [SupportedOSPlatform("windows")]
    public NvmlSource()
        : this(new NvmlNative())
    {
    }

    internal NvmlSource(INvml nvml) => _nvml = nvml;

    public string Name => "NVML";

    public SourceStatus Status { get; private set; } = SourceStatus.Closed;

    public string? StatusDetail { get; private set; }

    public IReadOnlyList<SensorInfo> Sensors => _infos;

    public void Open()
    {
        if (Status is SourceStatus.Full)
        {
            return;
        }

        try
        {
            if (!_nvml.Init())
            {
                Status = SourceStatus.Unavailable;
                StatusDetail = "NVML bulunamadı (NVIDIA sürücüsü yok)";
                return;
            }

            _devices = _nvml.DeviceCount();
            if (_devices <= 0)
            {
                _nvml.Shutdown();
                Status = SourceStatus.Unavailable;
                StatusDetail = "NVML: NVIDIA kart yok";
                return;
            }

            var infos = new List<SensorInfo>(_devices * PerDevice);
            for (int d = 0; d < _devices; d++)
            {
                string hw = _nvml.Name(d);
                string p = "/gpu-nvidia/" + d.ToString(System.Globalization.CultureInfo.InvariantCulture) + "/";
                infos.Add(Info(p + "temperature/0", hw, SensorKind.Temperature, "GPU Core"));
                infos.Add(Info(p + "load/0", hw, SensorKind.Load, "GPU Core"));
                infos.Add(Info(p + "load/1", hw, SensorKind.Load, "GPU Memory Controller"));
                infos.Add(Info(p + "clock/0", hw, SensorKind.Clock, "GPU Core"));
                infos.Add(Info(p + "clock/4", hw, SensorKind.Clock, "GPU Memory"));
                infos.Add(Info(p + "smalldata/1", hw, SensorKind.SmallData, "GPU Memory Used"));
                infos.Add(Info(p + "smalldata/2", hw, SensorKind.SmallData, "GPU Memory Total"));
                infos.Add(Info(p + "power/0", hw, SensorKind.Power, "GPU Package"));
            }

            _infos = [.. infos];
            Status = SourceStatus.Full;
            StatusDetail = null;
        }
#pragma warning disable CA1031 // A driver error must not crash the app; LHM reads as a fallback.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            _infos = [];
            Status = SourceStatus.Unavailable;
            StatusDetail = "NVML açılamadı: " + ex.Message;
        }
    }

    private static SensorInfo Info(string id, string hw, SensorKind kind, string name) =>
        new(id, HardwareKind.Gpu, hw, kind, name, LhmMapping.UnitOf(kind));

    public int Poll(Span<SensorReading> destination)
    {
        if (Status != SourceStatus.Full)
        {
            return 0;
        }

        if (destination.Length < _infos.Length)
        {
            throw new ArgumentException("Hedef dizi Sensors.Count'tan kısa.", nameof(destination));
        }

        for (int d = 0; d < _devices; d++)
        {
            var o = destination.Slice(d * PerDevice, PerDevice);
            o[0] = R(_nvml.Temperature(d));
            var util = _nvml.Utilization(d);
            o[1] = util is { } u ? new(u.Gpu) : SensorReading.Unavailable;
            o[2] = util is { } u2 ? new(u2.Memory) : SensorReading.Unavailable;
            o[3] = R(_nvml.Clock(d, ClockGraphics));
            o[4] = R(_nvml.Clock(d, ClockMemory));
            var mem = _nvml.Memory(d);
            o[5] = mem is { } m ? new(m.Used / (1024f * 1024f)) : SensorReading.Unavailable;
            o[6] = mem is { } m2 ? new(m2.Total / (1024f * 1024f)) : SensorReading.Unavailable;
            o[7] = _nvml.PowerMilliwatts(d) is { } mw ? new(mw / 1000f) : SensorReading.Unavailable;
        }

        return _infos.Length;
    }

    private static SensorReading R(uint? v) => v is { } x ? new(x) : SensorReading.Unavailable;

    public void Close()
    {
        if (Status == SourceStatus.Full)
        {
            try
            {
                _nvml.Shutdown();
            }
#pragma warning disable CA1031
            catch (Exception)
#pragma warning restore CA1031
            {
            }
        }

        _infos = [];
        _devices = 0;
        Status = SourceStatus.Closed;
    }

    public void Dispose() => Close();
}

/// <summary>Access to nvml.dll through function pointers (System32 only). Calls do not allocate.</summary>
[SupportedOSPlatform("windows")]
internal sealed unsafe class NvmlNative : INvml
{
    private const int Success = 0;

    private nint _lib;
    private bool _initialized;
    private nint[] _handles = [];
    private delegate* unmanaged<int> _init;
    private delegate* unmanaged<int> _shutdown;
    private delegate* unmanaged<uint*, int> _count;
    private delegate* unmanaged<uint, nint*, int> _handle;
    private delegate* unmanaged<nint, byte*, uint, int> _name;
    private delegate* unmanaged<nint, int, uint*, int> _temperature;
    private delegate* unmanaged<nint, uint*, int> _utilization; // nvmlUtilization_t { uint gpu, memory }
    private delegate* unmanaged<nint, ulong*, int> _memory; // nvmlMemory_t { ulong total, free, used }
    private delegate* unmanaged<nint, int, uint*, int> _clock;
    private delegate* unmanaged<nint, uint*, int> _power;

    public bool Init()
    {
        string path = Path.Combine(Environment.SystemDirectory, "nvml.dll");
        if (!File.Exists(path) || !NativeLibrary.TryLoad(path, out _lib))
        {
            return false;
        }

        try
        {
            _init = (delegate* unmanaged<int>)NativeLibrary.GetExport(_lib, "nvmlInit_v2");
            _shutdown = (delegate* unmanaged<int>)NativeLibrary.GetExport(_lib, "nvmlShutdown");
            _count = (delegate* unmanaged<uint*, int>)NativeLibrary.GetExport(_lib, "nvmlDeviceGetCount_v2");
            _handle = (delegate* unmanaged<uint, nint*, int>)NativeLibrary.GetExport(_lib, "nvmlDeviceGetHandleByIndex_v2");
            _name = (delegate* unmanaged<nint, byte*, uint, int>)NativeLibrary.GetExport(_lib, "nvmlDeviceGetName");
            _temperature = (delegate* unmanaged<nint, int, uint*, int>)NativeLibrary.GetExport(_lib, "nvmlDeviceGetTemperature");
            _utilization = (delegate* unmanaged<nint, uint*, int>)NativeLibrary.GetExport(_lib, "nvmlDeviceGetUtilizationRates");
            _memory = (delegate* unmanaged<nint, ulong*, int>)NativeLibrary.GetExport(_lib, "nvmlDeviceGetMemoryInfo");
            _clock = (delegate* unmanaged<nint, int, uint*, int>)NativeLibrary.GetExport(_lib, "nvmlDeviceGetClockInfo");
            _power = (delegate* unmanaged<nint, uint*, int>)NativeLibrary.GetExport(_lib, "nvmlDeviceGetPowerUsage");
            if (_init() == Success)
            {
                _initialized = true;
                return true;
            }
        }
        catch
        {
            FreeLibrary();
            throw;
        }

        FreeLibrary();
        return false;
    }

    public void Shutdown()
    {
        if (_initialized)
        {
            _initialized = false;
            _shutdown();
        }

        _handles = [];
        FreeLibrary();
    }

    private void FreeLibrary()
    {
        if (_lib != 0)
        {
            NativeLibrary.Free(_lib);
            _lib = 0;
        }
    }

    public int DeviceCount()
    {
        uint n;
        if (_count(&n) != Success)
        {
            return 0;
        }

        _handles = new nint[n];
        for (uint i = 0; i < n; i++)
        {
            nint h;
            if (_handle(i, &h) != Success)
            {
                return (int)i;
            }

            _handles[i] = h;
        }

        return (int)n;
    }

    public string Name(int device)
    {
        byte* buffer = stackalloc byte[96];
        if (_name(_handles[device], buffer, 96) != Success)
        {
            return "NVIDIA GPU";
        }

        int len = 0;
        while (len < 96 && buffer[len] != 0)
        {
            len++;
        }

        return Encoding.UTF8.GetString(buffer, len);
    }

    public uint? Temperature(int device)
    {
        uint v;
        return _temperature(_handles[device], 0, &v) == Success ? v : null;
    }

    public (uint Gpu, uint Memory)? Utilization(int device)
    {
        uint* v = stackalloc uint[2];
        return _utilization(_handles[device], v) == Success ? (v[0], v[1]) : null;
    }

    public (ulong Total, ulong Used)? Memory(int device)
    {
        ulong* v = stackalloc ulong[3];
        return _memory(_handles[device], v) == Success ? (v[0], v[2]) : null;
    }

    public uint? Clock(int device, int clockType)
    {
        uint v;
        return _clock(_handles[device], clockType, &v) == Success ? v : null;
    }

    public uint? PowerMilliwatts(int device)
    {
        uint v;
        return _power(_handles[device], &v) == Success ? v : null;
    }
}
