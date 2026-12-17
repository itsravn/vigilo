namespace Vigilo.Core.Health;

public enum HealthKind
{
    TempDrift,
    Throttling,
    DiskHealth,
    RamPressure,
    IdleLoad,
}

/// <summary>Severity. The numeric values are written to the database; do not change them.</summary>
public enum HealthSeverity
{
    Info = 0,
    Warning = 1,
    Critical = 2,
}

/// <summary>
/// The result of a rule in one evaluation. A rule produces a finding for every key it watches on every round
/// (Active=false if there is no problem); <see cref="EventGate"/> decides about events, repeats and clearing.
/// </summary>
/// <param name="RuleKey">Identifies the rule and the watched thing together (e.g. "ram-pressure", "temp-drift/gpu/90").</param>
/// <param name="Cooldown">Minimum time between two warnings for the same key.</param>
/// <param name="ClearAfter">The problem counts as cleared after being absent this long (prevents flapping).</param>
public sealed record HealthFinding(
    string RuleKey,
    HealthKind Kind,
    bool Active,
    HealthSeverity Severity,
    string? SensorKey,
    float Value,
    float Reference,
    string Message,
    TimeSpan Cooldown,
    TimeSpan ClearAfter)
{
    /// <summary>For timed events, the moment the problem actually started (Unix s); null = evaluation time.</summary>
    public long? StartTs { get; init; }

    /// <summary>For timed events, the end (Unix s); null = a point-in-time warning.</summary>
    public long? EndTs { get; init; }
}

/// <summary>A recorded event. EndTs: end for timed events (e.g. throttling); null = a single point-in-time warning.</summary>
public sealed record HealthEvent(
    long Ts,
    long? EndTs,
    HealthKind Kind,
    HealthSeverity Severity,
    string RuleKey,
    string? SensorKey,
    float Value,
    float Reference,
    string Message);

/// <summary>
/// Persistent state of a rule key (kept in the database so the same warning does not come back after a restart).
/// InactiveSince: when the active problem stopped being seen; 0 = no clear pending.
/// </summary>
public sealed record RuleState(string RuleKey, bool Active, long SinceTs, long LastFiredTs, long InactiveSince);

public sealed record HealthRunResult(IReadOnlyList<HealthEvent> Events, IReadOnlyList<RuleState> States);
