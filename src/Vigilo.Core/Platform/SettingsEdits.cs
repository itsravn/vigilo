using Vigilo.Core.Health;

namespace Vigilo.Core.Platform;

/// <summary>Translates the Settings screen controls into settings values (hour picker, info level).</summary>
public static class SettingsEdits
{
    /// <summary>Quiet hours are picked as whole hours (0–23); out-of-range values are clamped.</summary>
    public static NotificationSettings WithQuietHours(this NotificationSettings settings, int startHour, int endHour)
    {
        ArgumentNullException.ThrowIfNull(settings);
        return settings with
        {
            QuietStartMinute = Math.Clamp(startHour, 0, 23) * 60,
            QuietEndMinute = Math.Clamp(endHour, 0, 23) * 60,
        };
    }

    /// <summary>Converts a saved minute value into the hour shown on screen (a hand-edited 23:30 → 23).</summary>
    public static int HourOf(int minute) => Math.Clamp(minute, 0, (24 * 60) - 1) / 60;

    /// <summary>Whether info-level events (e.g. a short GPU slowdown) are notified too.</summary>
    public static NotificationSettings WithInfo(this NotificationSettings settings, bool include)
    {
        ArgumentNullException.ThrowIfNull(settings);
        return settings with { MinSeverity = include ? HealthSeverity.Info : HealthSeverity.Warning };
    }

    public static bool IncludesInfo(this NotificationSettings settings) =>
        settings is not null && settings.MinSeverity <= HealthSeverity.Info;
}
