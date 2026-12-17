using Vigilo.Core.Sensors;

namespace Vigilo.Core.Sampling;

/// <summary>
/// Son N örneği (varsayılan 10 dk / 2 sn = 300) bellekte tutar. Panel açıldığında grafikler buradan anında çizilir.
/// Yazan: toplayıcı iş parçacığı. Okuyan: UI. Kilit kısa tutulur ve bellek ayırmaz.
/// </summary>
public sealed class RingBuffer : ISampleSink, ISeriesReader
{
    private readonly Lock _gate = new();
    private readonly int _capacity;
    private long[] _timestamps = [];
    private float[] _values = []; // [örnek * sensörSayısı + sensör]
    private int _sensorCount;
    private int _head; // bir sonraki yazılacak satır
    private int _count;

    public RingBuffer(int capacity)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(capacity, 1);
        _capacity = capacity;
    }

    public static RingBuffer ForWindow(TimeSpan window, TimeSpan tick)
    {
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(window, TimeSpan.Zero);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(tick, TimeSpan.Zero);
        return new((int)Math.Ceiling(window.TotalSeconds / tick.TotalSeconds));
    }

    public int Capacity => _capacity;

    public int Count
    {
        get
        {
            lock (_gate)
            {
                return _count;
            }
        }
    }

    public void Initialize(IReadOnlyList<SensorInfo> sensors)
    {
        ArgumentNullException.ThrowIfNull(sensors);
        lock (_gate)
        {
            _sensorCount = sensors.Count;
            _timestamps = new long[_capacity];
            _values = new float[_capacity * _sensorCount];
            _head = 0;
            _count = 0;
        }
    }

    public void OnSample(long unixSeconds, ReadOnlySpan<SensorReading> readings, ReadOnlySpan<bool> updated)
    {
        lock (_gate)
        {
            int n = Math.Min(_sensorCount, readings.Length);
            var row = _values.AsSpan(_head * _sensorCount, _sensorCount);
            for (int i = 0; i < n; i++)
            {
                row[i] = readings[i].Value;
            }

            _timestamps[_head] = unixSeconds;
            _head = (_head + 1) % _capacity;
            if (_count < _capacity)
            {
                _count++;
            }
        }
    }

    /// <summary>
    /// Birden çok sensörün geçmişini tek kilitte, aynı örnek satırlarıyla hizalı kopyalar (aralarda yeni örnek
    /// eklenip seriler kaymasın diye). <paramref name="values"/>[j], <paramref name="sensorIndexes"/>[j] için hedeftir;
    /// indeks negatifse o hedefe dokunulmaz. Kopyalanan örnek sayısını döndürür.
    /// </summary>
    public int CopyHistory(ReadOnlySpan<int> sensorIndexes, Span<long> timestamps, float[][] values)
    {
        ArgumentNullException.ThrowIfNull(values);
        ArgumentOutOfRangeException.ThrowIfNotEqual(values.Length, sensorIndexes.Length);
        lock (_gate)
        {
            int n = Math.Min(_count, timestamps.Length);
            for (int j = 0; j < values.Length; j++)
            {
                if (sensorIndexes[j] >= 0)
                {
                    ArgumentNullException.ThrowIfNull(values[j]);
                    ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(sensorIndexes[j], _sensorCount);
                    n = Math.Min(n, values[j].Length);
                }
            }

            int start = (_head - n + _capacity) % _capacity;
            for (int k = 0; k < n; k++)
            {
                int slot = (start + k) % _capacity;
                timestamps[k] = _timestamps[slot];
                for (int j = 0; j < values.Length; j++)
                {
                    if (sensorIndexes[j] >= 0)
                    {
                        values[j][k] = _values[(slot * _sensorCount) + sensorIndexes[j]];
                    }
                }
            }

            return n;
        }
    }

    /// <summary>Bir sensörün geçmişini eskiden yeniye kopyalar. Kopyalanan örnek sayısını döndürür.</summary>
    public int CopyHistory(int sensorIndex, Span<long> timestamps, Span<float> values)
    {
        lock (_gate)
        {
            ArgumentOutOfRangeException.ThrowIfNegative(sensorIndex);
            ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(sensorIndex, _sensorCount);
            int n = Math.Min(_count, Math.Min(timestamps.Length, values.Length));
            int start = (_head - n + _capacity) % _capacity;
            for (int k = 0; k < n; k++)
            {
                int slot = (start + k) % _capacity;
                timestamps[k] = _timestamps[slot];
                values[k] = _values[(slot * _sensorCount) + sensorIndex];
            }

            return n;
        }
    }

    float ISeriesReader.Latest(int sensorIndex) => Latest(sensorIndex).Value;

    /// <summary>Penceredeki son/min/ort/maks. UI iş parçacığından çağrılır.</summary>
    public SeriesStats Stats(int sensorIndex)
    {
        lock (_gate)
        {
            if (_count == 0 || (uint)sensorIndex >= (uint)_sensorCount)
            {
                return SeriesStats.Empty;
            }

            float min = float.NaN, max = float.NaN, last = float.NaN;
            double sum = 0;
            int n = 0;
            int start = (_head - _count + _capacity) % _capacity;
            for (int k = 0; k < _count; k++)
            {
                float v = _values[(((start + k) % _capacity) * _sensorCount) + sensorIndex];
                if (float.IsNaN(v))
                {
                    continue;
                }

                min = n == 0 ? v : Math.Min(min, v);
                max = n == 0 ? v : Math.Max(max, v);
                sum += v;
                last = v;
                n++;
            }

            return n == 0 ? SeriesStats.Empty : new SeriesStats(last, min, (float)(sum / n), max, n);
        }
    }

    /// <summary>Sensörün son değeri; hiç örnek yoksa okunamaz.</summary>
    public SensorReading Latest(int sensorIndex)
    {
        lock (_gate)
        {
            if (_count == 0 || (uint)sensorIndex >= (uint)_sensorCount)
            {
                return SensorReading.Unavailable;
            }

            int last = (_head - 1 + _capacity) % _capacity;
            return new SensorReading(_values[(last * _sensorCount) + sensorIndex]);
        }
    }
}
