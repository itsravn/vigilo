using Vigilo.Core.Dashboard;

namespace Vigilo.Tests.Dashboard;

public sealed class TrFormatTests
{
    [Theory]
    [InlineData(1920.5, 1, "1.920,5")]
    [InlineData(4.84, 1, "4,8")]
    [InlineData(54, 0, "54")]
    [InlineData(-3.25, 2, "-3,25")]
    [InlineData(1234567, 0, "1.234.567")]
    public void Turkce_ondalik_virgul_ve_binlik_nokta(double value, int decimals, string expected) =>
        Assert.Equal(expected, TrFormat.Number(value, decimals));

    [Fact]
    public void NaN_and_infinity_become_dash()
    {
        Assert.Equal("–", TrFormat.Number(double.NaN, 1));
        Assert.Equal("–", TrFormat.Number(double.PositiveInfinity, 0));
        Assert.Equal("–", TrFormat.Percent(double.NaN));
        Assert.Equal("–", TrFormat.Compact(double.NaN));
    }

    [Theory]
    [InlineData(6.14, "6,1")]
    [InlineData(14.2, "14")]
    [InlineData(164.4, "164")]
    [InlineData(9.96, "10")]
    public void Compact_kucuk_degerde_tek_ondalik_gosterir(double value, string expected) =>
        Assert.Equal(expected, TrFormat.Compact(value));

    [Fact]
    public void Percent_sign_comes_first()
    {
        Assert.Equal("%18", TrFormat.Percent(18.2));
        Assert.Equal("%0,2", TrFormat.Percent(0.2, 1));
    }

    [Theory]
    [InlineData(-0.3, 0)]
    [InlineData(-0.04, 1)]
    public void Negative_zero_is_written_unsigned(double value, int decimals) =>
        Assert.DoesNotContain("-", TrFormat.Number(value, decimals), StringComparison.Ordinal);
}
