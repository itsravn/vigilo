using System.Runtime.Versioning;

namespace Vigilo.Core.Sensors;

/// <summary>
/// Windows performance counters (PDH). Reads percentage/rate values such as CPU load and disk speeds
/// very cheaply, without a driver.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class PdhSource : ISensorSource
{
    private enum Combine
    {
        Single,
        InvertPercent,
    }

    private readonly record struct CounterDef(string Path, Combine Combine, SensorInfo Info);

    private static readonly CounterDef[] Definitions =
    [
        new(@"\Processor Information(_Total)\% Processor Utility", Combine.Single,
            new("pdh/cpu/load", HardwareKind.Cpu, "İşlemci (PDH)", SensorKind.Load, "CPU Utility", "%")),
        new(@"\PhysicalDisk(_Total)\% Idle Time", Combine.InvertPercent,
            new("pdh/disk/active", HardwareKind.Storage, "Diskler (PDH)", SensorKind.Load, "Etkin süre", "%")),
        new(@"\PhysicalDisk(_Total)\Disk Read Bytes/sec", Combine.Single,
            new("pdh/disk/read", HardwareKind.Storage, "Diskler (PDH)", SensorKind.Throughput, "Okuma", "B/s")),
        new(@"\PhysicalDisk(_Total)\Disk Write Bytes/sec", Combine.Single,
            new("pdh/disk/write", HardwareKind.Storage, "Diskler (PDH)", SensorKind.Throughput, "Yazma", "B/s")),
        // Network counters are not here: PDH's Network Interface object was the most expensive part of the round (see NetSource).
    ];

    private readonly SensorInfo[] _infos;
    private readonly nint[] _counters = new nint[Definitions.Length];
    private nint _query;

    public PdhSource()
    {
        _infos = new SensorInfo[Definitions.Length];
        for (int i = 0; i < Definitions.Length; i++)
        {
            _infos[i] = Definitions[i].Info;
        }
    }

    public string Name => "PDH";

    public SourceStatus Status { get; private set; } = SourceStatus.Closed;

    public string? StatusDetail { get; private set; }

    public IReadOnlyList<SensorInfo> Sensors => _infos;

    public void Open()
    {
        if (_query != 0)
        {
            return;
        }

        uint rc;
        try
        {
            rc = PdhNative.PdhOpenQuery(null, 0, out _query);
        }
#pragma warning disable CA1031 // If pdh.dll cannot be loaded the source becomes unavailable; the app does not crash.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            Status = SourceStatus.Unavailable;
            StatusDetail = "PDH yüklenemedi: " + ex.Message;
            return;
        }

        if (rc != PdhNative.ErrorSuccess)
        {
            _query = 0;
            Status = SourceStatus.Unavailable;
            StatusDetail = $"PdhOpenQuery başarısız: 0x{rc:X8}";
            return;
        }

        int failed = 0;
        for (int i = 0; i < Definitions.Length; i++)
        {
            rc = PdhNative.PdhAddEnglishCounter(_query, Definitions[i].Path, 0, out _counters[i]);
            if (rc != PdhNative.ErrorSuccess)
            {
                _counters[i] = 0;
                failed++;
            }
        }

        // Rate counters need two samples; we take the first one here.
        _ = PdhNative.PdhCollectQueryData(_query);

        if (failed == Definitions.Length)
        {
            Status = SourceStatus.Unavailable;
            StatusDetail = "Hiçbir PDH sayacı eklenemedi.";
        }
        else if (failed > 0)
        {
            Status = SourceStatus.Limited;
            StatusDetail = $"{failed} PDH sayacı eklenemedi.";
        }
        else
        {
            Status = SourceStatus.Full;
            StatusDetail = null;
        }
    }

    public int Poll(Span<SensorReading> destination)
    {
        if (Status is not (SourceStatus.Full or SourceStatus.Limited))
        {
            return 0;
        }

        if (destination.Length < _infos.Length)
        {
            throw new ArgumentException("Hedef dizi Sensors.Count'tan kısa.", nameof(destination));
        }

        bool collected = PdhNative.PdhCollectQueryData(_query) == PdhNative.ErrorSuccess;

        for (int i = 0; i < Definitions.Length; i++)
        {
            nint counter = _counters[i];
            if (!collected || counter == 0)
            {
                destination[i] = SensorReading.Unavailable;
                continue;
            }

            double value = ReadSingle(counter);

            if (Definitions[i].Combine == Combine.InvertPercent && !double.IsNaN(value))
            {
                value = 100.0 - value;
            }

            if (Definitions[i].Info.Unit == "%" && !double.IsNaN(value))
            {
                value = Math.Clamp(value, 0.0, 100.0);
            }

            destination[i] = new SensorReading((float)value);
        }

        return _infos.Length;
    }

    public void Close()
    {
        if (_query != 0)
        {
            _ = PdhNative.PdhCloseQuery(_query);
            _query = 0;
        }

        Array.Clear(_counters);
        Status = SourceStatus.Closed;
        StatusDetail = null;
    }

    public void Dispose()
    {
        Close();
        GC.SuppressFinalize(this);
    }

    ~PdhSource()
    {
        Close();
    }

    private static double ReadSingle(nint counter)
    {
        uint rc = PdhNative.PdhGetFormattedCounterValue(
            counter, PdhNative.PdhFmtDouble | PdhNative.PdhFmtNoCap100, out _, out var value);
        return rc == PdhNative.ErrorSuccess && IsValid(value.CStatus) ? value.DoubleValue : double.NaN;
    }

    private static bool IsValid(uint cstatus) =>
        cstatus is PdhNative.PdhCstatusValidData or PdhNative.PdhCstatusNewData;
}
