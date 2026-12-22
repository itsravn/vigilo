using System.Text.Json;
using System.Text.Json.Serialization;
using Vigilo.Core.Dashboard;
using Vigilo.Core.Health;

namespace Vigilo.Core.Platform;

/// <summary>User settings: %LOCALAPPDATA%\Vigilo\settings.json. A corrupt or missing file falls back to defaults.</summary>
public sealed record AppSettings
{
    public IconMetric IconMetric { get; init; } = IconMetric.GpuTemp;

    /// <summary>Whether the limited-mode notice has been shown once (so it does not repeat on every start).</summary>
    public bool LimitedModeNoticeShown { get; init; }

    /// <summary>Whether the Windows 11 hidden tray-icon (^) tip has been shown once.</summary>
    public bool TrayHintShown { get; init; }

    /// <summary>Check GitHub Releases once a day for a newer version number (no personal data is sent).</summary>
    public bool AutoCheckUpdates { get; init; } = true;

    /// <summary>UTC Unix seconds of the last successful update check.</summary>
    public long LastUpdateCheckUnix { get; init; }

    /// <summary>Release tag ("vX.Y.Z") for which a notification was already shown.</summary>
    public string? LastNotifiedVersion { get; init; }

    /// <summary>Notification settings for health warnings.</summary>
    public NotificationSettings Notifications { get; init; } = new();

    public static string DefaultPath =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Vigilo", "settings.json");

    public static AppSettings Load(string path)
    {
        try
        {
            if (!File.Exists(path))
            {
                return new AppSettings();
            }

            var loaded = JsonSerializer.Deserialize(File.ReadAllText(path), AppSettingsJson.Default.AppSettings) ?? new AppSettings();
            if (!Enum.IsDefined(loaded.IconMetric))
            {
                loaded = loaded with { IconMetric = IconMetric.GpuTemp };
            }

            if (loaded.Notifications is null)
            {
                loaded = loaded with { Notifications = new NotificationSettings() };
            }
            else if (!Enum.IsDefined(loaded.Notifications.MinSeverity))
            {
                loaded = loaded with { Notifications = loaded.Notifications with { MinSeverity = HealthSeverity.Warning } };
            }

            return loaded;
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            return new AppSettings();
        }
    }

    public void Save(string path)
    {
        string? dir = Path.GetDirectoryName(path);
        if (dir is not null)
        {
            Directory.CreateDirectory(dir);
        }

        string temp = path + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(this, AppSettingsJson.Default.AppSettings));
        File.Move(temp, path, overwrite: true);
    }
}

[JsonSourceGenerationOptions(WriteIndented = true, UseStringEnumConverter = true)]
[JsonSerializable(typeof(AppSettings))]
internal sealed partial class AppSettingsJson : JsonSerializerContext;
