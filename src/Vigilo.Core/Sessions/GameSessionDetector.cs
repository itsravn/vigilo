namespace Vigilo.Core.Sessions;

public enum SessionTransition
{
    None,
    Started,
    Ended,
}

/// <summary>
/// Game session detection (called from the UI timer every 2–10 s; does not allocate):
/// - Starts: a fullscreen app for ≥ 60 s without interruption, or GPU load ≥ 70 % for ≥ 2 min without interruption.
///   The start time is when the condition was first seen.
/// - Ends: when neither is seen for 3 min. The end time is when the game was last seen (a short alt-tab does not split a session).
/// The GPU threshold may also count render/AI jobs on the desktop as sessions; accepted on purpose.
/// </summary>
public sealed class GameSessionDetector
{
    public static readonly TimeSpan FullScreenStart = TimeSpan.FromSeconds(60);
    public static readonly TimeSpan GpuStart = TimeSpan.FromMinutes(2);
    public static readonly TimeSpan EndAfter = TimeSpan.FromMinutes(3);
    public const float GpuLoadThreshold = 70f;

    private long _fullScreenSince;
    private long _gpuSince;
    private long _lastActive;

    public bool Active { get; private set; }

    /// <summary>Whether a game was running at the last call (fullscreen or heavy GPU). False during the 3 min waiting for the end.</summary>
    public bool Playing { get; private set; }

    /// <summary>When the game was last seen (the end time when shutting down during a session).</summary>
    public long LastActive => _lastActive;

    /// <summary>Start of the active session (Unix s).</summary>
    public long StartedAt { get; private set; }

    /// <summary>End of the last finished session: when the game was last seen.</summary>
    public long EndedAt { get; private set; }

    public SessionTransition Update(long nowUnix, bool fullScreen, float gpuLoad)
    {
        bool gpuBusy = gpuLoad >= GpuLoadThreshold; // NaN: false
        _fullScreenSince = fullScreen ? (_fullScreenSince == 0 ? nowUnix : _fullScreenSince) : 0;
        _gpuSince = gpuBusy ? (_gpuSince == 0 ? nowUnix : _gpuSince) : 0;
        bool playing = fullScreen || gpuBusy;
        Playing = playing;

        if (!Active)
        {
            long since = 0;
            if (_fullScreenSince != 0 && nowUnix - _fullScreenSince >= (long)FullScreenStart.TotalSeconds)
            {
                since = _fullScreenSince;
            }

            if (_gpuSince != 0 && nowUnix - _gpuSince >= (long)GpuStart.TotalSeconds)
            {
                since = since == 0 ? _gpuSince : Math.Min(since, _gpuSince);
            }

            if (since == 0)
            {
                return SessionTransition.None;
            }

            Active = true;
            StartedAt = since;
            _lastActive = nowUnix;
            return SessionTransition.Started;
        }

        if (playing)
        {
            _lastActive = nowUnix;
            return SessionTransition.None;
        }

        if (nowUnix - _lastActive < (long)EndAfter.TotalSeconds)
        {
            return SessionTransition.None;
        }

        Active = false;
        EndedAt = _lastActive;
        return SessionTransition.Ended;
    }
}
