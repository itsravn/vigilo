namespace Vigilo.Core.Health;

/// <summary>
/// Single decision point for the false-alarm target (at most 1 warning in a normal week):
/// - A warning is raised when a problem goes from off to on, but not while the cooldown for the same key is running.
/// - No repeated warning while it stays on.
/// - A problem only clears after it has been absent for ClearAfter without interruption; if it reappears meanwhile it stays on.
/// </summary>
public static class EventGate
{
    public static (RuleState Next, HealthEvent? Emit) Apply(HealthFinding finding, RuleState? previous, long nowUnix)
    {
        ArgumentNullException.ThrowIfNull(finding);
        var prev = previous ?? new RuleState(finding.RuleKey, Active: false, SinceTs: 0, LastFiredTs: 0, InactiveSince: 0);

        if (finding.Active)
        {
            if (prev.Active)
            {
                // Stays on; cancel any pending clear.
                return (prev with { InactiveSince = 0 }, null);
            }

            bool cooledDown = prev.LastFiredTs == 0 || nowUnix - prev.LastFiredTs >= (long)finding.Cooldown.TotalSeconds;
            var next = prev with { Active = true, SinceTs = nowUnix, InactiveSince = 0, LastFiredTs = cooledDown ? nowUnix : prev.LastFiredTs };
            return (next, cooledDown ? ToEvent(finding, nowUnix) : null);
        }

        if (!prev.Active)
        {
            return (prev, null);
        }

        long inactiveSince = prev.InactiveSince == 0 ? nowUnix : prev.InactiveSince;
        if (nowUnix - inactiveSince >= (long)finding.ClearAfter.TotalSeconds)
        {
            return (prev with { Active = false, InactiveSince = 0 }, null);
        }

        return (prev with { InactiveSince = inactiveSince }, null);
    }

    private static HealthEvent ToEvent(HealthFinding f, long now) =>
        new(f.StartTs ?? now, f.EndTs, f.Kind, f.Severity, f.RuleKey, f.SensorKey, f.Value, f.Reference, f.Message);
}
