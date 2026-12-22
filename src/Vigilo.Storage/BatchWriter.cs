using Microsoft.Data.Sqlite;
using Vigilo.Core.Sampling;
using Vigilo.Core.Sensors;

namespace Vigilo.Storage;

/// <summary>
/// Buffers samples in memory and writes them with a single transaction and a prepared command when <see cref="Flush"/> is called.
/// Each tick is a single raw row (values of recorded sensors as a packed BLOB); rows are appended to the end of the file,
/// so write amplification is low.
/// OnSample runs on the collector thread and only copies into preallocated arrays.
/// Flush runs on the StorageWorker thread; only that thread touches the writer connection.
/// </summary>
public sealed class BatchWriter : ISampleSink
{
    private readonly VigiloDatabase _db;
    private readonly int _maxTicksPerBatch;
    private readonly Lock _gate = new();

    private SensorInfo[] _recordedSensors = [];
    private int[] _recorded = [];
    private long _layoutId = -1;
    private Batch _front = Batch.Empty;
    private Batch _back = Batch.Empty;
    private long _droppedTicks;
    private long _failedTicks;
    private long _writtenTicks;

    /// <param name="maxTicksPerBatch">How many ticks the buffer can hold until a flush. Overflowing ticks are counted and dropped.</param>
    public BatchWriter(VigiloDatabase db, int maxTicksPerBatch = 90)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentOutOfRangeException.ThrowIfLessThan(maxTicksPerBatch, 1);
        _db = db;
        _maxTicksPerBatch = maxTicksPerBatch;
    }

    /// <summary>Number of sensors recorded to disk (those that pass RecordingFilter).</summary>
    public int RecordedSensorCount => Volatile.Read(ref _recorded).Length;

    /// <summary>Number of ticks dropped because the buffer was full. Greater than zero means flushes are late.</summary>
    public long DroppedTicks => Interlocked.Read(ref _droppedTicks);

    /// <summary>Number of ticks lost because of write errors.</summary>
    public long FailedTicks => Interlocked.Read(ref _failedTicks);

    /// <summary>Number of ticks (raw rows) written so far.</summary>
    public long WrittenTicks => Interlocked.Read(ref _writtenTicks);

    public void Initialize(IReadOnlyList<SensorInfo> sensors)
    {
        ArgumentNullException.ThrowIfNull(sensors);
        var recorded = new List<int>();
        for (int i = 0; i < sensors.Count; i++)
        {
            if (RecordingFilter.ShouldRecord(sensors[i]))
            {
                recorded.Add(i);
            }
        }

        lock (_gate)
        {
            _recorded = [.. recorded];
            _recordedSensors = new SensorInfo[_recorded.Length];
            for (int k = 0; k < _recorded.Length; k++)
            {
                _recordedSensors[k] = sensors[_recorded[k]];
            }

            _layoutId = -1;
            _front = new Batch(_maxTicksPerBatch, _recorded.Length);
            _back = new Batch(_maxTicksPerBatch, _recorded.Length);
        }
    }

    public void OnSample(long unixSeconds, ReadOnlySpan<SensorReading> readings, ReadOnlySpan<bool> updated)
    {
        lock (_gate)
        {
            var recorded = _recorded;
            if (recorded.Length == 0)
            {
                return;
            }

            var batch = _front;
            if (batch.Count == batch.Capacity)
            {
                Interlocked.Increment(ref _droppedTicks);
                return;
            }

            var row = batch.Row(batch.Count);
            bool any = false;
            for (int k = 0; k < recorded.Length; k++)
            {
                int i = recorded[k];
                if (i < readings.Length && i < updated.Length && updated[i] && readings[i].IsAvailable)
                {
                    row[k] = readings[i].Value;
                    any = true;
                }
                else
                {
                    row[k] = float.NaN;
                }
            }

            if (any)
            {
                batch.Timestamps[batch.Count] = unixSeconds;
                batch.Count++;
            }
        }
    }

    /// <summary>Writes the buffered ticks in a single transaction. Returns the number of ticks written. Errors are rethrown.</summary>
    public int Flush()
    {
        Batch toWrite;
        SensorInfo[] sensors;
        lock (_gate)
        {
            if (_front.Count == 0)
            {
                return 0;
            }

            (_front, _back) = (_back, _front);
            toWrite = _back;
            sensors = _recordedSensors;
        }

        try
        {
            if (_layoutId < 0)
            {
                long[] ids = SensorRegistry.Register(_db, sensors);
                _layoutId = LayoutRegistry.Register(_db, ids);
            }

            using var tx = _db.Connection.BeginTransaction();
            using var cmd = _db.Connection.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = "INSERT OR REPLACE INTO samples_raw(ts, layout_id, data) VALUES($t, $l, $d);";
            var pT = cmd.Parameters.Add("$t", SqliteType.Integer);
            var pL = cmd.Parameters.Add("$l", SqliteType.Integer);
            var pD = cmd.Parameters.Add("$d", SqliteType.Blob);
            cmd.Prepare();
            pL.Value = _layoutId;

            for (int r = 0; r < toWrite.Count; r++)
            {
                pT.Value = toWrite.Timestamps[r];
                pD.Value = SampleCodec.EncodeFloats(toWrite.Row(r));
                cmd.ExecuteNonQuery();
            }

            tx.Commit();
            Interlocked.Add(ref _writtenTicks, toWrite.Count);
            return toWrite.Count;
        }
        catch
        {
            Interlocked.Add(ref _failedTicks, toWrite.Count);
            throw;
        }
        finally
        {
            toWrite.Count = 0;
        }
    }

    private sealed class Batch(int capacity, int width)
    {
        public static Batch Empty { get; } = new(0, 0);

        private readonly float[] _values = new float[capacity * width];

        public long[] Timestamps { get; } = new long[capacity];
        public int Capacity { get; } = capacity;
        public int Count { get; set; }

        public Span<float> Row(int index) => _values.AsSpan(index * width, width);
    }
}
