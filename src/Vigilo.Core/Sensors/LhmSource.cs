using System.Diagnostics;
using System.Runtime.Versioning;
using LibreHardwareMonitor.Hardware;
using Vigilo.Core.Platform;

namespace Vigilo.Core.Sensors;

/// <summary>LhmSource'un hangi donanım türlerini açacağı. Yalnızca gerekenler açılır.</summary>
public sealed record LhmOptions
{
    /// <summary>Hızlı kademe (2 sn) için varsayılan: CPU, GPU, RAM.</summary>
    public static LhmOptions FastTier { get; } = new() { Cpu = true, Gpu = true, Memory = true };

    public bool Cpu { get; init; }
    public bool Gpu { get; init; }
    public bool Memory { get; init; }
    public bool Storage { get; init; }
    public bool Motherboard { get; init; }

    /// <summary>
    /// Tanı deneyi (--no-nvml): LHM'nin NVIDIA NVML bağlantısını açılıştan sonra kapatır. NVML her turda güç ve
    /// PCIe trafiği okur; PCIe trafiği NVIDIA belgesine göre 20 ms'lik örnekleme yapar. Kapalıyken GPU gücü ve
    /// PCIe değerleri okunmaz; GPU sıcaklığı, yükü ve belleği NVAPI ile okunmaya devam eder.
    /// </summary>
    public bool DisableNvml { get; init; }

    /// <summary>
    /// Açılışta true dönerse NVIDIA kartları LHM'de hiç okunmaz (sensörleri listelenmez, güncellenmez); onları
    /// <see cref="NvmlSource"/> okur. NvmlSource, örnekleyicide LHM'den önce açılmalıdır.
    /// </summary>
    public Func<bool>? SkipNvidiaGpu { get; init; }
}

/// <summary>
/// LibreHardwareMonitorLib tabanlı kaynak. Düşük seviye erişim yalnızca PawnIO üzerindendir;
/// PawnIO yoksa sınırlı modda çalışır (CPU sıcaklığı gibi sensörler okunamaz, uygulama çökmez).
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
#pragma warning disable CA1031 // Sürücü/donanım hatası hiçbir koşulda uygulamayı çökertmemeli.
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

            // LHM varsayılan olarak her sensörün 24 saatlik değer geçmişini bellekte tutar
            // (sensör başına ~260 KB). Geçmişi RingBuffer ve SQLite tuttuğu için kapatıyoruz.
            _sensors[i].ValuesTimeWindow = TimeSpan.Zero;
        }

        // Atlanacak donanım ısıtma turundan önce belirlenir; yoksa sınırlı modda pahalı CPU turu bir kez çalışır.
        MarkSkipped(limited: !pawnIo || !elevated);

        // İlk okuma: bazı sensörler (ör. LHM bazı GPU değerleri) ancak ilk Update'ten sonra listelenir,
        // ama sensör listesini Open'da sabitliyoruz. Değerleri ısıtmak için bir kez Update çağırıyoruz.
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
    /// Sınırlı modda (PawnIO yok) LHM'nin CPU okuması yalnızca yük verir. Sıcaklık ve saat değerleri
    /// boş ya da 0 gelir. Buna karşın her turda her çekirdek için iş parçacığını o çekirdeğe taşır ve
    /// çekirdek başına 1 ms uyur; öz testte tek tur 359 ms sürdü. CPU yükü zaten PDH'den okunduğu
    /// için bu modda CPU donanımı hiç güncellenmez, sensörleri "okunamadı" olarak bildirilir.
    /// Varsayım: CPU yükünü PdhSource sağlar (DashboardLayout önce pdh/cpu/load'u seçer).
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
#pragma warning disable CA1031 // Kapanışta sürücü hatası yutulur.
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
    /// Her donanımın son sıfırlamadan beri en uzun Update süresi, yavaştan hızlıya (öz test tanısı:
    /// örnekleme turunu hangi donanımın uzattığını gösterir). UI'dan çağrılır; bellek ayırır, sıcak yolda değildir.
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

    /// <summary>Örnekleme iş parçacığıyla eşzamanlı çalışabilir; en kötü ihtimalle sıfırlama anındaki tek bir tur sayılır (yalnızca tanı).</summary>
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
#pragma warning disable CA1031 // Tek bir donanımın hatası diğerlerini durdurmamalı.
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
#pragma warning disable CA1031 // Algılama hatası "yok" sayılır.
        catch (Exception)
#pragma warning restore CA1031
        {
            return false;
        }
    }
}

/// <summary>LHM Computer nesnesinin test edilebilir sınırı.</summary>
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

    /// <summary>NvidiaML LHM içinde internal; sürüm Directory.Packages.props'ta sabit. Bulunamazsa hiçbir şey yapmaz.</summary>
    private static void CloseNvml()
    {
        var type = typeof(Computer).Assembly.GetType("LibreHardwareMonitor.Interop.NvidiaML");
        var close = type?.GetMethod("Close", System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static);
        try
        {
            close?.Invoke(null, null);
        }
#pragma warning disable CA1031 // Tanı deneyi; başarısız olursa NVML açık kalır.
        catch (Exception)
#pragma warning restore CA1031
        {
        }
    }

    public void Close() => _computer.Close();
}
