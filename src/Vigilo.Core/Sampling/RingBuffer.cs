using Vigilo.Core.Sensors;

namespace Vigilo.Core.Sampling;

/// <summary>
/// Keeps the last N samples in memory (default 10 min / 2 s = 300). When the panel opens, charts are drawn from here instantly.
/// Writer: the collector thread. Reader: the UI. The lock is held briefly and nothing is allocated.
/// </summary>
public sealed class RingBuffer : ISampleSink, ISeriesReader
{
    private readonly Lock _gate = new();
    private readonly int _capacity;
    private long[] _timestamps = [];
    private float[] _values = []; // [sample * sensorCount + sensor]
    private int _sensorCount;
    private int _head; // next row to write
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
    /// Copies the history of several sensors under one lock, aligned on the same sample rows (so a new sample arriving
    /// in between cannot shift the series). <paramref name="values"/>[j] is the target for <paramref name="sensorIndexes"/>[j];
    /// a negative index leaves that target untouched. Returns the number of samples copied.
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

    /// <summary>Copies a sensor's history from oldest to newest. Returns the number of samples copied.</summary>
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

    /// <summary>Last/min/avg/max in the window. Called from the UI thread.</summary>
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

    /// <summary>The sensor's latest value; unreadable if there are no samples.</summary>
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
