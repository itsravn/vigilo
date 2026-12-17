using Vigilo.Core.Health;

namespace Vigilo.Core.Platform;

/// <summary>Ayarlar ekranındaki denetimlerin ayar kaydına çevrilmesi (saat seçimi, bilgi düzeyi).</summary>
public static class SettingsEdits
{
    /// <summary>Sessiz saatler tam saat olarak seçilir (0–23); aralık dışı değer sınıra çekilir.</summary>
    public static NotificationSettings WithQuietHours(this NotificationSettings settings, int startHour, int endHour)
    {
        ArgumentNullException.ThrowIfNull(settings);
        return settings with
        {
            QuietStartMinute = Math.Clamp(startHour, 0, 23) * 60,
            QuietEndMinute = Math.Clamp(endHour, 0, 23) * 60,
        };
    }

    /// <summary>Kaydedilmiş dakikayı ekrandaki saate çevirir (elle girilmiş 23:30 → 23).</summary>
    public static int HourOf(int minute) => Math.Clamp(minute, 0, (24 * 60) - 1) / 60;

    /// <summary>Bilgi düzeyindeki olaylar (ör. kısa GPU yavaşlaması) da bildirilsin mi.</summary>
    public static NotificationSettings WithInfo(this NotificationSettings settings, bool include)
    {
        ArgumentNullException.ThrowIfNull(settings);
        return settings with { MinSeverity = include ? HealthSeverity.Info : HealthSeverity.Warning };
    }

    public static bool IncludesInfo(this NotificationSettings settings) =>
        settings is not null && settings.MinSeverity <= HealthSeverity.Info;
}
