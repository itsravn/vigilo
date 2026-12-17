using System.Collections.Concurrent;
using System.Diagnostics;
using Vigilo.Core.Platform;

namespace Vigilo.Storage;

/// <summary>
/// Veritabanına dokunan tek iş parçacığı (Lowest öncelik): 60 sn'de bir BatchWriter.Flush, saatte bir bakım.
/// Hatalar uygulamayı çökertmez; son hata <see cref="LastError"/>'da tutulur.
/// </summary>
public sealed class StorageWorker : IDisposable
{
    private readonly BatchWriter _writer;
    private readonly VigiloDatabase _db;
    private readonly TimeProvider _time;
    private readonly TimeSpan _flushInterval;
    private readonly TimeSpan _maintenanceInterval;
    private readonly RetentionPolicy _retention;
    private readonly ManualResetEventSlim _stop = new(false);
    private Thread? _thread;
    private long _nextMaintenanceTimestamp;

    public StorageWorker(
        BatchWriter writer,
        VigiloDatabase db,
        TimeProvider time,
        TimeSpan? flushInterval = null,
        TimeSpan? maintenanceInterval = null,
        RetentionPolicy? retention = null)
    {
        _writer = writer;
        _db = db;
        _time = time;
        _flushInterval = flushInterval ?? TimeSpan.FromSeconds(60);
        _maintenanceInterval = maintenanceInterval ?? TimeSpan.FromHours(1);
        _retention = retention ?? RetentionPolicy.Default;

        // İlk bakım 5 dk sonra: açılışta disk ve CPU'yu meşgul etmemek için. Zamanlama monoton saatle yapılır.
        _nextMaintenanceTimestamp = After(TimeSpan.FromMinutes(5));
    }

    public string? LastError { get; private set; }

    private long _maxFlushTicks;
    private long _maxMaintenanceTicks;
    private long _maxFlushCycles;
    private long _maxMaintenanceCycles;
    private int _maintenanceRuns;
    private long _flushRuns;
    private readonly ConcurrentQueue<Action<VigiloDatabase>> _posted = new();

    /// <summary>Son sıfırlamadan beri en uzun flush süresi (öz test tanısı).</summary>
    public TimeSpan MaxFlushDuration => Stopwatch.GetElapsedTime(0, Interlocked.Read(ref _maxFlushTicks));

    /// <summary>Son sıfırlamadan beri en uzun bakım süresi; bakım hiç çalışmadıysa sıfır.</summary>
    public TimeSpan MaxMaintenanceDuration => Stopwatch.GetElapsedTime(0, Interlocked.Read(ref _maxMaintenanceTicks));

    /// <summary>Son sıfırlamadan beri çalışan bakım sayısı.</summary>
    public int MaintenanceRuns => Volatile.Read(ref _maintenanceRuns);

    /// <summary>Başlangıçtan beri flush sayısı (sıfırlanmaz; öz testte pencere başına fark alınır).</summary>
    public long FlushRuns => Interlocked.Read(ref _flushRuns);

    /// <summary>En çok işlemci döngüsü harcayan flush (bekleme ve disk G/Ç beklemesi sayılmaz).</summary>
    public long MaxFlushCycles => Volatile.Read(ref _maxFlushCycles);

    public long MaxMaintenanceCycles => Volatile.Read(ref _maxMaintenanceCycles);

    public void ResetDiagnostics()
    {
        Interlocked.Exchange(ref _maxFlushTicks, 0);
        Interlocked.Exchange(ref _maxMaintenanceTicks, 0);
        Volatile.Write(ref _maintenanceRuns, 0);
        Volatile.Write(ref _maxFlushCycles, 0);
        Volatile.Write(ref _maxMaintenanceCycles, 0);
    }

    private static void RecordMax(ref long max, long started)
    {
        long took = Stopwatch.GetTimestamp() - started;
        if (took > Interlocked.Read(ref max))
        {
            Interlocked.Exchange(ref max, took);
        }
    }

    private long Now => _time.GetTimestamp();

    private long After(TimeSpan delta) => Now + (long)(delta.TotalSeconds * _time.TimestampFrequency);

    public void Start()
    {
        if (_thread is not null)
        {
            return;
        }

        _stop.Reset();
        _thread = new Thread(Loop)
        {
            Name = "Vigilo.Storage",
            IsBackground = true,
            Priority = ThreadPriority.Lowest,
        };
        _thread.Start();
    }

    /// <summary>
    /// Veritabanı işini kayıt iş parçacığına bırakır (yazıcı bağlantısına yalnızca o dokunur). Bir sonraki flush'tan
    /// hemen sonra, en geç bir flush aralığı içinde çalışır. Hata fırlatırsa LastError'a yazılır, iş parçacığı durmaz.
    /// Kapanışta kuyrukta kalan işler son flush'tan önce çalıştırılır (ör. oyun oturumunun kapanışı kaybolmasın).
    /// </summary>
    public void Post(Action<VigiloDatabase> work)
    {
        ArgumentNullException.ThrowIfNull(work);
        _posted.Enqueue(work);
    }

    private void RunPosted()
    {
        while (_posted.TryDequeue(out var work))
        {
            Guard(() => work(_db));
        }
    }

    /// <summary>Bir tur: flush, bırakılan işler ve zamanı geldiyse bakım. Testler doğrudan çağırır.</summary>
    public void RunOnce()
    {
        FlushNow();
        RunPosted();
        if (MaintenanceDue)
        {
            MaintainNow();
        }
    }

    private bool MaintenanceDue => Now >= _nextMaintenanceTimestamp;

    private void FlushNow()
    {
        long started = Stopwatch.GetTimestamp();
        long cycles = ThreadCpu.Cycles();
        Guard(_writer.Flush);
        Interlocked.Increment(ref _flushRuns);
        RecordMax(ref _maxFlushTicks, started);
        ThreadCpu.RecordMax(ref _maxFlushCycles, ThreadCpu.Cycles() - cycles);
    }

    private void MaintainNow()
    {
        long unixNow = _time.GetUtcNow().ToUnixTimeSeconds();
        long started = Stopwatch.GetTimestamp();
        long cycles = ThreadCpu.Cycles();
        Guard(() => Maintenance.Run(_db, unixNow, _retention));
        RecordMax(ref _maxMaintenanceTicks, started);
        ThreadCpu.RecordMax(ref _maxMaintenanceCycles, ThreadCpu.Cycles() - cycles);
        Interlocked.Increment(ref _maintenanceRuns);
        _nextMaintenanceTimestamp = After(_maintenanceInterval);
    }

    /// <summary>
    /// Bakım, flush'tan bu kadar sonra çalışır: ikisi aynı 2 sn'ye denk gelip CPU tepesini üst üste
    /// bindirmesin (örnekleme turu her 2 sn'de zaten çalışıyor).
    /// </summary>
    private static readonly TimeSpan MaintenanceOffset = TimeSpan.FromSeconds(15);

    private static readonly TimeSpan FirstFlushDelay = TimeSpan.FromSeconds(20);

    /// <summary>İlk flush'a kadar beklenecek süre: 20 sn, flush aralığı daha kısaysa o.</summary>
    public static TimeSpan FirstFlushWait(TimeSpan flushInterval) => flushInterval < FirstFlushDelay ? flushInterval : FirstFlushDelay;

    /// <summary>Durdurur ve kalan örnekleri yazar (kapanışta en fazla bir flush aralığı kadar veri kaybı hedefi).</summary>
    public void Stop()
    {
        var thread = _thread;
        if (thread is not null)
        {
            _stop.Set();
            thread.Join();
            _thread = null;
        }

        RunPosted();
        Guard(_writer.Flush);
    }

    public void Dispose()
    {
        Stop();
        _stop.Dispose();
    }

    private void Loop()
    {
        // İlk flush erken: yazma yolunun bir kerelik derlemesi açılışın içinde kalır, sonraki tepelere eklenmez.
        var wait = FirstFlushWait(_flushInterval);
        while (!_stop.Wait(wait))
        {
            wait = _flushInterval;
            FlushNow();
            RunPosted();
            if (MaintenanceDue && !_stop.Wait(MaintenanceOffset))
            {
                MaintainNow();
            }
        }
    }

    private void Guard(Func<int> action) => Guard(() => { _ = action(); });

    private void Guard(Action action)
    {
        try
        {
            action();
        }
#pragma warning disable CA1031 // Disk/SQLite hatası toplayıcıyı ve uygulamayı durdurmamalı.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            LastError = $"{_time.GetUtcNow():O} {ex.GetType().Name}: {ex.Message}";
        }
    }
}
