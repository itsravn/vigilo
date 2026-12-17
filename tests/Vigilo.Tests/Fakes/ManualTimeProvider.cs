namespace Vigilo.Tests.Fakes;

/// <summary>Advances time in tests without real waiting. Wall clock and monotonic clock can be set separately.</summary>
internal sealed class ManualTimeProvider(DateTimeOffset start) : TimeProvider
{
    private DateTimeOffset _now = start;
    private long _timestamp;

    public static ManualTimeProvider AtUnix(long seconds) => new(DateTimeOffset.FromUnixTimeSeconds(seconds));

    public long UnixNow => _now.ToUnixTimeSeconds();

    public override long TimestampFrequency => TimeSpan.TicksPerSecond;

    public override DateTimeOffset GetUtcNow() => _now;

    public override long GetTimestamp() => _timestamp;

    /// <summary>Hem duvar saatini hem monoton saati ilerletir.</summary>
    public void Advance(TimeSpan delta)
    {
        _now += delta;
        _timestamp += delta.Ticks;
    }

    /// <summary>Changes only the wall clock (NTP correction, user sets the clock back).</summary>
    public void JumpWallClock(TimeSpan delta) => _now += delta;
}
