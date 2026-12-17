using Vigilo.Core.Dashboard;

namespace Vigilo.Tests.Dashboard;

public sealed class PanelPrewarmTests
{
    [Fact]
    public void Normalde_isitma_calisir() =>
        Assert.Equal(PrewarmAction.Run, PanelPrewarm.Decide(disposed: false, panelOpenedBefore: false, fullScreen: false, retries: 0));

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public void Kapanirken_veya_panel_zaten_acilmissa_atlanir(bool disposed, bool opened) =>
        Assert.Equal(PrewarmAction.Skip, PanelPrewarm.Decide(disposed, opened, fullScreen: false, retries: 0));

    [Fact]
    public void Tam_ekranda_ertelenir_sinirdan_sonra_vazgecilir()
    {
        Assert.Equal(PrewarmAction.Retry, PanelPrewarm.Decide(false, false, fullScreen: true, retries: 0));
        Assert.Equal(PrewarmAction.Retry, PanelPrewarm.Decide(false, false, fullScreen: true, retries: PanelPrewarm.MaxRetries - 1));
        Assert.Equal(PrewarmAction.Skip, PanelPrewarm.Decide(false, false, fullScreen: true, retries: PanelPrewarm.MaxRetries));
    }

    [Fact]
    public void Tam_ekran_kapaninca_erteleme_sonrasi_calisir() =>
        Assert.Equal(PrewarmAction.Run, PanelPrewarm.Decide(false, false, fullScreen: false, retries: 5));
}
