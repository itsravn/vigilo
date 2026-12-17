using Vigilo.Core.Health;
using Vigilo.Core.Platform;

namespace Vigilo.Tests.Platform;

public sealed class SettingsEditsTests
{
    [Fact]
    public void Sessiz_saatler_tam_saat_ve_sinirli_kaydedilir()
    {
        var n = new NotificationSettings().WithQuietHours(22, 30);
        Assert.Equal(22 * 60, n.QuietStartMinute);
        Assert.Equal(23 * 60, n.QuietEndMinute);
        Assert.Equal(0, new NotificationSettings().WithQuietHours(-3, 7).QuietStartMinute);
    }

    [Theory]
    [InlineData(23 * 60 + 30, 23)]
    [InlineData(8 * 60, 8)]
    [InlineData(-10, 0)]
    [InlineData(5000, 23)]
    public void Kayitli_dakika_saate_cevrilir(int minute, int hour) => Assert.Equal(hour, SettingsEdits.HourOf(minute));

    [Fact]
    public void Bilgi_duzeyi_secimi_en_dusuk_onemi_degistirir()
    {
        var on = new NotificationSettings().WithInfo(true);
        Assert.Equal(HealthSeverity.Info, on.MinSeverity);
        Assert.True(on.IncludesInfo());
        var off = on.WithInfo(false);
        Assert.Equal(HealthSeverity.Warning, off.MinSeverity);
        Assert.False(off.IncludesInfo());
    }

    [Fact]
    public void Ayarlar_kaydedilip_geri_okunur()
    {
        string path = Path.Combine(Path.GetTempPath(), "vigilo-settings-" + Guid.NewGuid().ToString("N") + ".json");
        try
        {
            var s = new AppSettings { IconMetric = Vigilo.Core.Dashboard.IconMetric.CpuLoad }
                with { Notifications = new NotificationSettings { Enabled = false, DeferInFullScreen = false }.WithQuietHours(1, 9).WithInfo(true) };
            s.Save(path);
            var back = AppSettings.Load(path);
            Assert.Equal(s.IconMetric, back.IconMetric);
            Assert.Equal(s.Notifications, back.Notifications);
        }
        finally
        {
            File.Delete(path);
        }
    }
}
