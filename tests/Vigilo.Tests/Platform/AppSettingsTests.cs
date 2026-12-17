using Vigilo.Core.Dashboard;
using Vigilo.Core.Platform;
using Vigilo.Tests.Fakes;

namespace Vigilo.Tests.Platform;

public sealed class AppSettingsTests
{
    [Fact]
    public void Dosya_yoksa_varsayilanlar()
    {
        using var temp = new TempDatabase();
        var settings = AppSettings.Load(Path.Combine(temp.Directory, "yok.json"));
        Assert.Equal(IconMetric.GpuTemp, settings.IconMetric);
        Assert.False(settings.LimitedModeNoticeShown);
    }

    [Fact]
    public void Kaydedilen_ayar_geri_okunur_ve_enum_metin_olarak_yazilir()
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
    public void Bozuk_veya_gecersiz_dosya_varsayilana_doner(string content)
    {
        using var temp = new TempDatabase();
        Directory.CreateDirectory(temp.Directory);
        string path = Path.Combine(temp.Directory, "settings.json");
        File.WriteAllText(path, content);

        Assert.Equal(IconMetric.GpuTemp, AppSettings.Load(path).IconMetric);
    }

    [Fact]
    public void Bildirim_ayarlari_varsayilanla_gelir_ve_kaydedilir()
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
    public void Gecersiz_bildirim_ayari_varsayilana_doner(string content)
    {
        using var temp = new TempDatabase();
        Directory.CreateDirectory(temp.Directory);
        string path = Path.Combine(temp.Directory, "settings.json");
        File.WriteAllText(path, content);
        Assert.Equal(new Vigilo.Core.Health.NotificationSettings(), AppSettings.Load(path).Notifications);
    }

    [Fact]
    public void Gecersiz_onem_yalnizca_o_alani_sifirlar()
    {
        using var temp = new TempDatabase();
        Directory.CreateDirectory(temp.Directory);
        string path = Path.Combine(temp.Directory, "settings.json");
        File.WriteAllText(path, "{\"Notifications\":{\"MinSeverity\":99,\"QuietStartMinute\":1320}}");
        var n = AppSettings.Load(path).Notifications;
        Assert.Equal(Vigilo.Core.Health.HealthSeverity.Warning, n.MinSeverity);
        Assert.Equal(1320, n.QuietStartMinute);
    }
}
