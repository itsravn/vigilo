using Vigilo.Core.Dashboard;

namespace Vigilo.Tests.Dashboard;

public sealed class PanelPrewarmTests
{
    [Fact]
    public void Warm_up_runs_normally() =>
        Assert.Equal(PrewarmAction.Run, PanelPrewarm.Decide(disposed: false, panelOpenedBefore: false, fullScreen: false, retries: 0));

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public void Skipped_when_closing_or_panel_already_opened(bool disposed, bool opened) =>
        Assert.Equal(PrewarmAction.Skip, PanelPrewarm.Decide(disposed, opened, fullScreen: false, retries: 0));

    [Fact]
    public void Postponed_in_fullscreen_gives_up_after_limit()
    {
        Assert.Equal(PrewarmAction.Retry, PanelPrewarm.Decide(false, false, fullScreen: true, retries: 0));
        Assert.Equal(PrewarmAction.Retry, PanelPrewarm.Decide(false, false, fullScreen: true, retries: PanelPrewarm.MaxRetries - 1));
        Assert.Equal(PrewarmAction.Skip, PanelPrewarm.Decide(false, false, fullScreen: true, retries: PanelPrewarm.MaxRetries));
    }

    [Fact]
    public void Runs_after_postponement_when_fullscreen_closes() =>
        Assert.Equal(PrewarmAction.Run, PanelPrewarm.Decide(false, false, fullScreen: false, retries: 5));
}
