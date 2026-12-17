namespace Vigilo.Core.Dashboard;

public enum PrewarmAction
{
    /// <summary>Paneli şimdi ekran dışında bir kez çiz.</summary>
    Run,

    /// <summary>Tam ekran uygulama açık; oyunu etkilememek için sonra tekrar dene.</summary>
    Retry,

    /// <summary>Gerek yok veya artık denenmeyecek.</summary>
    Skip,
}

/// <summary>
/// Panel ısıtmasının (başlangıçta ekran dışında bir kez çizme) ne zaman yapılacağına karar verir.
/// Tam ekran uygulama açıkken ısıtma ertelenir; çizim altyapısını oyun sırasında başlatmamak için.
/// </summary>
public static class PanelPrewarm
{
    /// <summary>Tam ekran nedeniyle en fazla bu kadar erteleme (30 sn arayla ~10 dk); sonra vazgeçilir.</summary>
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
