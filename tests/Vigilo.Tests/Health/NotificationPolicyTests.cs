using Vigilo.Core.Health;

namespace Vigilo.Tests.Health;

public sealed class NotificationPolicyTests
{
    private static HealthEvent Event(HealthSeverity severity = HealthSeverity.Warning) =>
        new(0, null, HealthKind.RamPressure, severity, "ram-pressure", null, 92, 90, "RAM dolu");

    [Theory]
    [InlineData(22, 59, false)]
    [InlineData(23, 0, true)]
    [InlineData(3, 0, true)]
    [InlineData(7, 59, true)]
    [InlineData(8, 0, false)]
    [InlineData(14, 0, false)]
    public void Varsayilan_sessiz_saatler_gece_yarisini_asar(int hour, int minute, bool quiet) =>
        Assert.Equal(quiet, NotificationPolicy.InQuietHours(new NotificationSettings(), new TimeOnly(hour, minute)));

    [Fact]
    public void Range_within_the_same_day_and_empty_range()
    {
        var day = new NotificationSettings { QuietStartMinute = 9 * 60, QuietEndMinute = 17 * 60 };
        Assert.True(NotificationPolicy.InQuietHours(day, new TimeOnly(12, 0)));
        Assert.False(NotificationPolicy.InQuietHours(day, new TimeOnly(18, 0)));

        var none = new NotificationSettings { QuietStartMinute = 0, QuietEndMinute = 0 };
        Assert.False(NotificationPolicy.InQuietHours(none, new TimeOnly(3, 0)));
    }

    [Fact]
    public void Shown_during_day_without_fullscreen() =>
        Assert.Equal(NotifyDecision.Show, NotificationPolicy.Decide(Event(), new NotificationSettings(), new TimeOnly(14, 0), fullScreen: false));

    [Fact]
    public void Postponed_in_quiet_hours_or_fullscreen()
    {
        var s = new NotificationSettings();
        Assert.Equal(NotifyDecision.Defer, NotificationPolicy.Decide(Event(), s, new TimeOnly(2, 0), fullScreen: false));
        Assert.Equal(NotifyDecision.Defer, NotificationPolicy.Decide(Event(), s, new TimeOnly(14, 0), fullScreen: true));
        Assert.Equal(NotifyDecision.Show, NotificationPolicy.Decide(Event(), s with { DeferInFullScreen = false }, new TimeOnly(14, 0), fullScreen: true));
    }

    [Fact]
    public void Not_shown_when_off_or_severity_is_low()
    {
        Assert.Equal(NotifyDecision.Drop, NotificationPolicy.Decide(Event(), new NotificationSettings { Enabled = false }, new TimeOnly(14, 0), false));
        Assert.Equal(NotifyDecision.Drop, NotificationPolicy.Decide(Event(HealthSeverity.Info), new NotificationSettings(), new TimeOnly(14, 0), false));
        Assert.Equal(NotifyDecision.Show, NotificationPolicy.Decide(Event(HealthSeverity.Critical), new NotificationSettings(), new TimeOnly(14, 0), false));
    }
}
