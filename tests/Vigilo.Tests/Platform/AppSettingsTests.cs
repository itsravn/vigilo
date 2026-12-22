using Vigilo.Core.Dashboard;
using Vigilo.Core.Platform;
using Vigilo.Tests.Fakes;

namespace Vigilo.Tests.Platform;

public sealed class AppSettingsTests
{
    [Fact]
    public void Defaults_when_file_is_missing()
    {
        using var temp = new TempDatabase();
        var settings = AppSettings.Load(Path.Combine(temp.Directory, "yok.json"));
        Assert.Equal(IconMetric.GpuTemp, settings.IconMetric);
        Assert.False(settings.LimitedModeNoticeShown);
    }

    [Fact]
    public void Saved_setting_is_read_back_and_enum_written_as_text()
    {
        using var temp = new TempDatabase();
        string path = Path.Combine(temp.Directory, "alt", "settings.json");

        new AppSettings { IconMetric = IconMetric.CpuLoad, LimitedModeNoticeShown = true }.Save(path);

        Assert.Equal(new AppSettings { IconMetric = IconMetric.CpuLoad, LimitedModeNoticeShown = true }, AppSettings.Load(path));
        Assert.Contains("\"CpuLoad\"", File.ReadAllText(path), StringComparison.Ordinal);
        Assert.False(File.Exists(path + ".tmp"));
    }

    [Theory]
    [InlineData("{ bozuk")]
    [InlineData("")]
    [InlineData("{\"IconMetric\":\"Yok\"}")]
    [InlineData("{\"IconMetric\":42}")]
    public void Corrupt_or_invalid_file_falls_back_to_defaults(string content)
    {
        using var temp = new TempDatabase();
        Directory.CreateDirectory(temp.Directory);
        string path = Path.Combine(temp.Directory, "settings.json");
        File.WriteAllText(path, content);

        Assert.Equal(IconMetric.GpuTemp, AppSettings.Load(path).IconMetric);
    }

    [Fact]
    public void Notification_settings_default_and_are_saved()
    {
        using var temp = new TempDatabase();
        string path = Path.Combine(temp.Directory, "settings.json");
        Assert.Equal(new Vigilo.Core.Health.NotificationSettings(), AppSettings.Load(path).Notifications);

        var custom = new AppSettings { Notifications = new() { QuietStartMinute = 22 * 60, DeferInFullScreen = false } };
        custom.Save(path);
        Assert.Equal(custom, AppSettings.Load(path));
    }

    [Theory]
    [InlineData("{\"Notifications\":null}")]
    public void Invalid_notification_setting_falls_back_to_default(string content)
    {
        using var temp = new TempDatabase();
        Directory.CreateDirectory(temp.Directory);
        string path = Path.Combine(temp.Directory, "settings.json");
        File.WriteAllText(path, content);
        Assert.Equal(new Vigilo.Core.Health.NotificationSettings(), AppSettings.Load(path).Notifications);
    }

    [Fact]
    public void Invalid_severity_resets_only_that_field()
    {
        using var temp = new TempDatabase();
        Directory.CreateDirectory(temp.Directory);
        string path = Path.Combine(temp.Directory, "settings.json");
        File.WriteAllText(path, "{\"Notifications\":{\"MinSeverity\":99,\"QuietStartMinute\":1320}}");
        var n = AppSettings.Load(path).Notifications;
        Assert.Equal(Vigilo.Core.Health.HealthSeverity.Warning, n.MinSeverity);
        Assert.Equal(1320, n.QuietStartMinute);
    }

    [Fact]
    public void Update_and_tray_hint_settings_round_trip()
    {
        using var temp = new TempDatabase();
        string path = Path.Combine(temp.Directory, "settings.json");
        var saved = new AppSettings
        {
            TrayHintShown = true,
            AutoCheckUpdates = false,
            LastUpdateCheckUnix = 1_800_000_000,
            LastNotifiedVersion = "v1.1.0",
        };
        saved.Save(path);
        var loaded = AppSettings.Load(path);
        Assert.Equal(saved, loaded);
    }
}
