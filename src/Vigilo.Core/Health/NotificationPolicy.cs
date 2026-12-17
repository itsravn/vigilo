namespace Vigilo.Core.Health;

/// <summary>
/// Notification settings. Quiet hours are in minutes (from midnight); if start is greater than end the range spans
/// midnight (default 23:00–08:00). Start = end means no quiet hours.
/// </summary>
public sealed record NotificationSettings
{
    public bool Enabled { get; init; } = true;
    public int QuietStartMinute { get; init; } = 23 * 60;
    public int QuietEndMinute { get; init; } = 8 * 60;
    public HealthSeverity MinSeverity { get; init; } = HealthSeverity.Warning;

    /// <summary>Notifications are postponed while a fullscreen app (game) is open.</summary>
    public bool DeferInFullScreen { get; init; } = true;
}

public enum NotifyDecision
{
    /// <summary>Show now.</summary>
    Show,

    /// <summary>Do not show now; show when quiet hours or fullscreen end.</summary>
    Defer,

    /// <summary>Never show; only kept in the log.</summary>
    Drop,
}

public static class NotificationPolicy
{
    public static NotifyDecision Decide(HealthEvent healthEvent, NotificationSettings settings, TimeOnly localNow, bool fullScreen)
    {
        ArgumentNullException.ThrowIfNull(healthEvent);
        ArgumentNullException.ThrowIfNull(settings);
        if (!settings.Enabled || healthEvent.Severity < settings.MinSeverity)
        {
            return NotifyDecision.Drop;
        }

        if (InQuietHours(settings, localNow) || (fullScreen && settings.DeferInFullScreen))
        {
            return NotifyDecision.Defer;
        }

        return NotifyDecision.Show;
    }

    public static bool InQuietHours(NotificationSettings settings, TimeOnly localNow)
    {
        ArgumentNullException.ThrowIfNull(settings);
        int start = Normalize(settings.QuietStartMinute), end = Normalize(settings.QuietEndMinute);
        int now = (localNow.Hour * 60) + localNow.Minute;
        if (start == end)
        {
            return false;
        }

        return start < end ? now >= start && now < end : now >= start || now < end;
    }

    private static int Normalize(int minute) => ((minute % 1440) + 1440) % 1440;
}
