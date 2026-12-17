namespace Vigilo.Core.Health;

/// <summary>
/// Merges findings with previous states: returns which events to record and the new states.
/// Keys without a finding keep their state (e.g. a rule whose sensor could not be read this round).
/// Pure computation; the database and the clock come from outside.
/// </summary>
public static class HealthEngine
{
    public static HealthRunResult Process(
        IReadOnlyList<HealthFinding> findings,
        IReadOnlyDictionary<string, RuleState> states,
        long nowUnix)
    {
        ArgumentNullException.ThrowIfNull(findings);
        ArgumentNullException.ThrowIfNull(states);
        var events = new List<HealthEvent>();
        var changed = new List<RuleState>();
        foreach (var finding in findings)
        {
            states.TryGetValue(finding.RuleKey, out var previous);
            var (next, emit) = EventGate.Apply(finding, previous, nowUnix);
            if (emit is not null)
            {
                events.Add(emit);
            }

            // No state row is written for a key that never turned on.
            bool changedState = previous is null ? next.Active : next != previous;
            if (changedState)
            {
                changed.Add(next);
            }
        }

        return new HealthRunResult(events, changed);
    }
}
