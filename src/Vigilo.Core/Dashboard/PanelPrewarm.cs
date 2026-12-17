namespace Vigilo.Core.Dashboard;

public enum PrewarmAction
{
    /// <summary>Draw the panel once off-screen now.</summary>
    Run,

    /// <summary>A fullscreen app is open; try again later so the game is not affected.</summary>
    Retry,

    /// <summary>Not needed or will not be tried again.</summary>
    Skip,
}

/// <summary>
/// Decides when the panel warm-up (drawing once off-screen at startup) happens.
/// Warm-up is postponed while a fullscreen app is open, so the rendering stack is not started during a game.
/// </summary>
public static class PanelPrewarm
{
    /// <summary>Maximum number of postponements because of fullscreen (~10 min at 30 s intervals); then it gives up.</summary>
    public const int MaxRetries = 20;

    public static PrewarmAction Decide(bool disposed, bool panelOpenedBefore, bool fullScreen, int retries)
    {
        if (disposed || panelOpenedBefore)
        {
            return PrewarmAction.Skip;
        }

        if (fullScreen)
        {
            return retries < MaxRetries ? PrewarmAction.Retry : PrewarmAction.Skip;
        }

        return PrewarmAction.Run;
    }
}
