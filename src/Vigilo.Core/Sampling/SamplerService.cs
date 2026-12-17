using System.Diagnostics;
using Vigilo.Core.Platform;
using Vigilo.Core.Sensors;

namespace Vigilo.Core.Sampling;

/// <summary>How often a source is read. For example 2 s for the fast tier, 3600 s for the slow tier.</summary>
public sealed record SourceRegistration(ISensorSource Source, TimeSpan Interval);

/// <summary>
/// Reads the sources on its own low-priority thread with a timer and hands the values to the sinks.
/// No allocation, LINQ or async inside Tick(); all arrays are allocated in Open().
/// </summary>
public sealed class SamplerService : IDisposable
{
    private readonly SourceRegistration[] _sources;
    private readonly ISampleSink[] _sinks;
    private readonly TimeProvider _time;
    private readonly TimeSpan _tick;
    private readonly ManualResetEventSlim _stop = new(false);

    private int[] _offsets = [];
    private long[] _nextDue = []; // monotonic timestamp (TimeProvider.GetTimestamp)
    private SensorReading[] _readings = [];
    private bool[] _updated = [];
    private SensorInfo[] _catalog = [];
    private Thread? _thread;
    private bool _opened;
    private bool _disposed;
    private string? _lastError;

    public SamplerService(
        IReadOnlyList<SourceRegistration> sources,
        IReadOnlyList<ISampleSink> sinks,
        TimeProvider time,
        TimeSpan tick)
    {
        ArgumentNullException.ThrowIfNull(sources);
        ArgumentNullException.ThrowIfNull(sinks);
        ArgumentOutOfRangeException.ThrowIfLessThan(tick, TimeSpan.FromMilliseconds(100));
        _sources = [.. sources];
        _sinks = [.. sinks];
        _time = time;
        _tick = tick;
    }

    /// <summary>Sensors of all sources, back to back in source order.</summary>
    public IReadOnlyList<SensorInfo> Sensors => _catalog;

    private long _lastTickUnix;

    /// <summary>Time of the last completed tick (Unix seconds). 0 if there has been no tick.</summary>
    public long LastTickUnix => Interlocked.Read(ref _lastTickUnix);

    private volatile bool _paused;

    /// <summary>While paused, the background loop takes no samples and nothing goes to the sinks.</summary>
    public bool Paused
    {
        get => _paused;
        set => _paused = value;
    }

    private long _maxTickTicks;
    private long[] _sourceMaxTicks = [];
    private long[] _sourceMaxCycles = [];
    private long _maxTickCycles;

    /// <summary>Longest Poll time of each source since the last reset (self-test diagnostics). Allocates; called from the UI.</summary>
    public IReadOnlyList<(string Name, TimeSpan Max, long MaxCycles)> SourceTimings()
    {
        var max = _sourceMaxTicks;
        var cycles = _sourceMaxCycles;
        var list = new List<(string Name, TimeSpan Max, long MaxCycles)>(_sources.Length);
        for (int i = 0; i < _sources.Length && i < max.Length && i < cycles.Length; i++)
        {
            list.Add((_sources[i].Source.Name, Stopwatch.GetElapsedTime(0, Volatile.Read(ref max[i])), Volatile.Read(ref cycles[i])));
        }

        return list;
    }

    /// <summary>Longest tick time since the last reset (self-test diagnostics; with Stopwatch, no allocation).</summary>
    public TimeSpan MaxTickDuration => Stopwatch.GetElapsedTime(0, Interlocked.Read(ref _maxTickTicks));

    /// <summary>Most processor cycles a tick has spent since the last reset (waiting not counted).</summary>
    public long MaxTickCycles => Volatile.Read(ref _maxTickCycles);

    public void ResetDiagnostics()
    {
        Interlocked.Exchange(ref _maxTickTicks, 0);
        Array.Clear(_sourceMaxTicks);
        Array.Clear(_sourceMaxCycles);
        Volatile.Write(ref _maxTickCycles, 0);
    }

    /// <summary>The last error thrown by a source or sink. Sampling does not stop.</summary>
    public string? LastError => Volatile.Read(ref _lastError);

    /// <summary>Opens the sources, builds the catalog and prepares the sinks. Does not throw (source contract).</summary>
    public void Open()
    {
        if (_opened)
        {
            return;
        }

        _offsets = new int[_sources.Length];
        _sourceMaxTicks = new long[_sources.Length];
        _sourceMaxCycles = new long[_sources.Length];
        _nextDue = new long[_sources.Length];
        var catalog = new List<SensorInfo>();
        for (int i = 0; i < _sources.Length; i++)
        {
            var source = _sources[i].Source;
            source.Open();
            _offsets[i] = catalog.Count;
            catalog.AddRange(source.Sensors);
        }

        _catalog = [.. catalog];
        _readings = new SensorReading[_catalog.Length];
        _readings.AsSpan().Fill(SensorReading.Unavailable);
        _updated = new bool[_catalog.Length];

        foreach (var sink in _sinks)
        {
            sink.Initialize(_catalog);
        }

        _opened = true;
    }

    /// <summary>A single sampling round. Tests call it directly; the thread loop calls it too.</summary>
    public void Tick()
    {
        if (!_opened)
        {
            throw new InvalidOperationException("Önce Open() çağrılmalı.");
        }

        // Wall-clock time is only used for the sample timestamp; due times are computed with the monotonic clock,
        // so sources keep being read when the clock is set back.
        long unixNow = _time.GetUtcNow().ToUnixTimeSeconds();
        long now = _time.GetTimestamp();
        Array.Clear(_updated);

        for (int i = 0; i < _sources.Length; i++)
        {
            if (now < _nextDue[i])
            {
                continue;
            }

            var registration = _sources[i];
            int offset = _offsets[i];
            int count = registration.Source.Sensors.Count;
            var slice = _readings.AsSpan(offset, count);
            int written;
            long pollStarted = Stopwatch.GetTimestamp();
            long pollCycles = ThreadCpu.Cycles();
            try
            {
                written = registration.Source.Poll(slice);
            }
#pragma warning disable CA1031 // A source that breaks the contract only loses its own values.
            catch (Exception ex)
#pragma warning restore CA1031
            {
                written = 0;
                RecordError(registration.Source.Name, ex);
            }

            if (written < count)
            {
                slice[written..].Fill(SensorReading.Unavailable);
            }

            ThreadCpu.RecordMax(ref _sourceMaxTicks[i], Stopwatch.GetTimestamp() - pollStarted);
            ThreadCpu.RecordMax(ref _sourceMaxCycles[i], ThreadCpu.Cycles() - pollCycles);

            _updated.AsSpan(offset, count).Fill(true);
            _nextDue[i] = now + (long)(registration.Interval.TotalSeconds * _time.TimestampFrequency);
        }

        for (int i = 0; i < _sinks.Length; i++)
        {
            try
            {
                _sinks[i].OnSample(unixNow, _readings, _updated);
            }
#pragma warning disable CA1031 // An error in one sink must not stop the other sinks or sampling.
            catch (Exception ex)
#pragma warning restore CA1031
            {
                RecordError(_sinks[i].GetType().Name, ex);
            }
        }

        Interlocked.Exchange(ref _lastTickUnix, unixNow);
    }

    /// <summary>Starts sampling on a background thread with Lowest priority.</summary>
    public void Start()
    {
        Open();
        if (_thread is not null)
        {
            return;
        }

        _stop.Reset();
        _thread = new Thread(Loop)
        {
            Name = "Vigilo.Sampler",
            IsBackground = true,
            Priority = ThreadPriority.Lowest,
        };
        _thread.Start();
    }

    public void Stop()
    {
        var thread = _thread;
        if (thread is null)
        {
            return;
        }

        _stop.Set();
        thread.Join();
        _thread = null;
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        Stop();
        foreach (var registration in _sources)
        {
            registration.Source.Dispose();
        }

        _stop.Dispose();
    }

    private void RecordError(string where, Exception ex) =>
        Volatile.Write(ref _lastError, where + ": " + ex.GetType().Name + ": " + ex.Message);

    private void Loop()
    {
        long tickTicks = (long)(_tick.TotalSeconds * Stopwatch.Frequency);
        long next = Stopwatch.GetTimestamp();
        while (!_stop.IsSet)
        {
            if (!_paused)
            {
                long started = Stopwatch.GetTimestamp();
                long cycles = ThreadCpu.Cycles();
                Tick();
                ThreadCpu.RecordMax(ref _maxTickCycles, ThreadCpu.Cycles() - cycles);
                long took = Stopwatch.GetTimestamp() - started;
                if (took > Interlocked.Read(ref _maxTickTicks))
                {
                    Interlocked.Exchange(ref _maxTickTicks, took);
                }
            }

            next += tickTicks;
            long now = Stopwatch.GetTimestamp();
            if (next <= now)
            {
                // Back from sleep/suspend: do not try to catch up on missed ticks, continue from the next one.
                next = now + tickTicks;
            }

            int waitMs = (int)((next - now) * 1000 / Stopwatch.Frequency);
            _stop.Wait(waitMs);
        }
    }
}
