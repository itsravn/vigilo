using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Vigilo.Core.Sensors;

/// <summary>Raw source of the network counters: total received/sent bytes of physical interfaces. Interface for tests.</summary>
public interface INetCounters
{
    /// <summary>Total byte counters; false if unreadable.</summary>
    bool TryRead(out ulong received, out ulong sent);
}

/// <summary>
/// Network download/upload speed, directly from iphlpapi (GetIfEntry2). PDH's "Network Interface" object gathered all
/// NDIS interfaces through perflib on every round and was the most expensive part of the sampling round; here only the
/// counters of physical interfaces are read and the speed is computed from the difference between two reads.
/// </summary>
public sealed class NetSource : ISensorSource
{
    private static readonly SensorInfo[] Infos =
    [
        new("net/rx", HardwareKind.Network, "Ağ", SensorKind.Throughput, "İndirme", "B/s"),
        new("net/tx", HardwareKind.Network, "Ağ", SensorKind.Throughput, "Yükleme", "B/s"),
    ];

    private readonly INetCounters _counters;
    private readonly Func<long> _clock;
    private NetRate _rate;

    public NetSource()
        : this(new IpHelperCounters(), Stopwatch.GetTimestamp)
    {
    }

    internal NetSource(INetCounters counters, Func<long> clock)
    {
        _counters = counters;
        _clock = clock;
    }

    public string Name => "Ağ";

    public SourceStatus Status { get; private set; } = SourceStatus.Closed;

    public string? StatusDetail { get; private set; }

    public IReadOnlyList<SensorInfo> Sensors => Infos;

    public void Open()
    {
        _rate = default;
        Status = SourceStatus.Full;
        StatusDetail = null;
    }

    public int Poll(Span<SensorReading> destination)
    {
        if (Status != SourceStatus.Full)
        {
            return 0;
        }

        if (destination.Length < Infos.Length)
        {
            throw new ArgumentException("Hedef dizi Sensors.Count'tan kısa.", nameof(destination));
        }

        float rx = float.NaN, tx = float.NaN;
        if (_counters.TryRead(out ulong received, out ulong sent))
        {
            (rx, tx) = _rate.Update(received, sent, _clock());
        }
        else
        {
            _rate = default;
        }

        destination[0] = new SensorReading(rx);
        destination[1] = new SensorReading(tx);
        return Infos.Length;
    }

    public void Close() => Status = SourceStatus.Closed;

    public void Dispose()
    {
        Close();
        (_counters as IDisposable)?.Dispose();
    }
}

/// <summary>Per-second rate from byte counters. NaN on the first read or if a counter goes backwards (interface changed).</summary>
public struct NetRate
{
    private ulong _rx;
    private ulong _tx;
    private long _stamp;
    private bool _has;

    /// <param name="stamp">Stopwatch timestamp.</param>
    public (float Rx, float Tx) Update(ulong received, ulong sent, long stamp)
    {
        var result = (float.NaN, float.NaN);
        double seconds = (stamp - _stamp) / (double)Stopwatch.Frequency;
        if (_has && seconds > 0 && received >= _rx && sent >= _tx)
        {
            result = ((float)((received - _rx) / seconds), (float)((sent - _tx) / seconds));
        }

        (_rx, _tx, _stamp, _has) = (received, sent, stamp, true);
        return result;
    }
}

/// <summary>
/// Physical interfaces (hardware, not filter, not loopback) are selected with GetIfTable2 at open and every 30 s;
/// on each round only those are read with GetIfEntry2. Preallocated native buffer: no managed allocation per round.
/// </summary>
internal sealed unsafe partial class IpHelperCounters : INetCounters, IDisposable
{
    // MIB_IF_ROW2 (x64) field offsets.
    private const int RowSize = 1352;
    private const int OffIndex = 8;
    private const int OffType = 1128;
    private const int OffFlags = 1152; // InterfaceAndOperStatusFlags: bit 0 HardwareInterface, bit 1 FilterInterface
    private const int OffOperStatus = 1156;
    private const int OffInOctets = 1208;
    private const int OffOutOctets = 1280;
    private const int IfTypeSoftwareLoopback = 24;
    private const int IfOperStatusUp = 1;
    private const int MaxInterfaces = 16;
    private const int RefreshEvery = 15; // rounds (every 2 s: 30 s)

    private readonly uint[] _indices = new uint[MaxInterfaces];
    private byte* _row = RuntimeInformation.ProcessArchitecture == Architecture.X64
        ? (byte*)NativeMemory.AllocZeroed(RowSize)
        : null;
    private int _count;
    private int _sinceRefresh = RefreshEvery;

    public bool TryRead(out ulong received, out ulong sent)
    {
        received = sent = 0;
        if (_row is null)
        {
            return false;
        }

        try
        {
            if (++_sinceRefresh >= RefreshEvery)
            {
                _sinceRefresh = 0;
                Refresh();
            }

            bool any = false;
            for (int i = 0; i < _count; i++)
            {
                NativeMemory.Clear(_row, RowSize);
                *(uint*)(_row + OffIndex) = _indices[i];
                if (GetIfEntry2(_row) != 0)
                {
                    continue;
                }

                received += *(ulong*)(_row + OffInOctets);
                sent += *(ulong*)(_row + OffOutOctets);
                any = true;
            }

            return any;
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
            return false;
        }
    }

    private void Refresh()
    {
        _count = 0;
        if (GetIfTable2(out nint table) != 0 || table == 0)
        {
            return;
        }

        try
        {
            uint n = *(uint*)table;
            byte* rows = (byte*)table + 8; // NumEntries + hizalama
            for (uint i = 0; i < n && _count < MaxInterfaces; i++)
            {
                byte* row = rows + (i * RowSize);
                byte flags = row[OffFlags];
                bool hardware = (flags & 1) != 0, filter = (flags & 2) != 0;
                if (hardware && !filter
                    && *(uint*)(row + OffType) != IfTypeSoftwareLoopback
                    && *(int*)(row + OffOperStatus) == IfOperStatusUp)
                {
                    _indices[_count++] = *(uint*)(row + OffIndex);
                }
            }
        }
        finally
        {
            FreeMibTable(table);
        }
    }

    public void Dispose()
    {
        Free();
        GC.SuppressFinalize(this);
    }

    ~IpHelperCounters() => Free();

    private void Free()
    {
        if (_row is not null)
        {
            NativeMemory.Free(_row);
            _row = null;
        }
    }

    [LibraryImport("iphlpapi.dll")]
    private static partial uint GetIfTable2(out nint table);

    [LibraryImport("iphlpapi.dll")]
    private static partial uint GetIfEntry2(byte* row);

    [LibraryImport("iphlpapi.dll")]
    private static partial void FreeMibTable(nint memory);
}
