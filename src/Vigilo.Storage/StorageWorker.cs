using System.Collections.Concurrent;
using System.Diagnostics;
using Vigilo.Core.Platform;

namespace Vigilo.Storage;

/// <summary>
/// The only thread that touches the database (Lowest priority): BatchWriter.Flush every 60 s, maintenance every hour.
/// Errors do not crash the app; the last error is kept in <see cref="LastError"/>.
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

        // First maintenance after 5 min, to keep disk and CPU free at startup. Scheduling uses the monotonic clock.
        _nextMaintenanceTimestamp = After(TimeSpan.FromMinutes(5));
    }

    private string? _lastError;

    public string? LastError => Volatile.Read(ref _lastError);

    private long _maxFlushTicks;
    private long _maxMaintenanceTicks;
    private long _maxFlushCycles;
    private long _maxMaintenanceCycles;
    private int _maintenanceRuns;
    private long _flushRuns;
    private readonly ConcurrentQueue<Action<VigiloDatabase>> _posted = new();

    /// <summary>Longest flush time since the last reset (self-test diagnostics).</summary>
    public TimeSpan MaxFlushDuration => Stopwatch.GetElapsedTime(0, Interlocked.Read(ref _maxFlushTicks));

    /// <summary>Longest maintenance time since the last reset; zero if maintenance never ran.</summary>
    public TimeSpan MaxMaintenanceDuration => Stopwatch.GetElapsedTime(0, Interlocked.Read(ref _maxMaintenanceTicks));

    /// <summary>Number of maintenance runs since the last reset.</summary>
    public int MaintenanceRuns => Volatile.Read(ref _maintenanceRuns);

    /// <summary>Number of flushes since startup (never reset; the self-test takes the difference per window).</summary>
    public long FlushRuns => Interlocked.Read(ref _flushRuns);

    /// <summary>The flush that spent the most processor cycles (waiting and disk I/O waits not counted).</summary>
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
    /// Hands database work to the storage thread (only it touches the writer connection). Runs right after the next flush,
    /// within one flush interval at most. If it throws, the error goes to LastError and the thread keeps running.
    /// On shutdown, queued work runs before the final flush (e.g. so a game session's close is not lost).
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

    /// <summary>One round: flush, posted work and maintenance if due. Tests call it directly.</summary>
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
    /// Maintenance runs this long after a flush, so the two do not land in the same 2 s and stack their CPU peaks
    /// (the sampling round already runs every 2 s).
    /// </summary>
    private static readonly TimeSpan MaintenanceOffset = TimeSpan.FromSeconds(15);

    private static readonly TimeSpan FirstFlushDelay = TimeSpan.FromSeconds(20);

    /// <summary>Delay before the first flush: 20 s, or the flush interval if that is shorter.</summary>
    public static TimeSpan FirstFlushWait(TimeSpan flushInterval) => flushInterval < FirstFlushDelay ? flushInterval : FirstFlushDelay;

    /// <summary>Stops and writes the remaining samples (target: lose at most one flush interval of data on shutdown).</summary>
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
        // Early first flush: the one-off compilation of the write path stays inside startup instead of adding to later peaks.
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
#pragma warning disable CA1031 // A disk/SQLite error must not stop the collector or the app.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            Volatile.Write(ref _lastError, $"{_time.GetUtcNow():O} {ex.GetType().Name}: {ex.Message}");
        }
    }
}
