using Microsoft.Data.Sqlite;
using Vigilo.Core.Sampling;
using Vigilo.Core.Sensors;

namespace Vigilo.Storage;

/// <summary>
/// Örnekleri bellekte biriktirir ve <see cref="Flush"/> çağrıldığında tek transaction ve hazırlanmış komutla yazar.
/// Her tik tek bir ham satırdır (kayıtlı sensörlerin değerleri paketlenmiş BLOB olarak); satırlar dosyanın
/// sonuna eklendiği için yazma çoğaltması düşüktür.
/// OnSample toplayıcı iş parçacığında çalışır ve yalnızca önceden ayrılmış dizilere kopyalar.
/// Flush StorageWorker iş parçacığında çalışır; yazıcı bağlantısına yalnızca o dokunur.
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

    /// <param name="maxTicksPerBatch">Bir flush'a kadar tamponun taşıyabileceği tik sayısı. Taşan tikler sayılır ve atılır.</param>
    public BatchWriter(VigiloDatabase db, int maxTicksPerBatch = 90)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentOutOfRangeException.ThrowIfLessThan(maxTicksPerBatch, 1);
        _db = db;
        _maxTicksPerBatch = maxTicksPerBatch;
    }

    /// <summary>Diske kaydedilen sensör sayısı (RecordingFilter'dan geçenler).</summary>
    public int RecordedSensorCount => Volatile.Read(ref _recorded).Length;

    /// <summary>Tampon dolduğu için atılan tik sayısı. Sıfırdan büyükse flush gecikiyor demektir.</summary>
    public long DroppedTicks => Interlocked.Read(ref _droppedTicks);

    /// <summary>Yazma hatası yüzünden kaybolan tik sayısı.</summary>
    public long FailedTicks => Interlocked.Read(ref _failedTicks);

    /// <summary>Şimdiye kadar yazılan tik (ham satır) sayısı.</summary>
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
                _droppedTicks++;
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

    /// <summary>Biriken tikleri tek transaction ile yazar. Yazılan tik sayısını döndürür. Hata yeniden fırlatılır.</summary>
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
