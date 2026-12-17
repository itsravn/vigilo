namespace Vigilo.Core.Sessions;

public enum SessionTransition
{
    None,
    Started,
    Ended,
}

/// <summary>
/// Oyun oturumu algılama (UI zamanlayıcısından, 2–10 sn'de bir çağrılır; bellek ayırmaz):
/// - Başlar: tam ekran uygulama kesintisiz ≥ 60 sn, ya da GPU yükü ≥ %70 kesintisiz ≥ 2 dk.
///   Başlangıç zamanı, koşulun ilk görüldüğü andır.
/// - Biter: ikisi de 3 dk boyunca görülmezse. Bitiş zamanı, oyunun son görüldüğü andır (kısa alt-tab oturumu bölmez).
/// GPU eşiği masaüstündeki render/yapay zekâ işlerini de oturum sayabilir; bilerek kabul edildi.
/// </summary>
public sealed class GameSessionDetector
{
    public static readonly TimeSpan FullScreenStart = TimeSpan.FromSeconds(60);
    public static readonly TimeSpan GpuStart = TimeSpan.FromMinutes(2);
    public static readonly TimeSpan EndAfter = TimeSpan.FromMinutes(3);
    public const float GpuLoadThreshold = 70f;

    private long _fullScreenSince;
    private long _gpuSince;
    private long _lastActive;

    public bool Active { get; private set; }

    /// <summary>Son çağrıda oyun sürüyor muydu (tam ekran veya yoğun GPU). Bitişi bekleyen 3 dk'da false.</summary>
    public bool Playing { get; private set; }

    /// <summary>Oyunun en son görüldüğü an (oturum sürerken kapanışta bitiş zamanı).</summary>
    public long LastActive => _lastActive;

    /// <summary>Etkin oturumun başlangıcı (Unix sn).</summary>
    public long StartedAt { get; private set; }

    /// <summary>Son biten oturumun bitişi: oyunun son görüldüğü an.</summary>
    public long EndedAt { get; private set; }

    public SessionTransition Update(long nowUnix, bool fullScreen, float gpuLoad)
    {
        bool gpuBusy = gpuLoad >= GpuLoadThreshold; // NaN: false
        _fullScreenSince = fullScreen ? (_fullScreenSince == 0 ? nowUnix : _fullScreenSince) : 0;
        _gpuSince = gpuBusy ? (_gpuSince == 0 ? nowUnix : _gpuSince) : 0;
        bool playing = fullScreen || gpuBusy;
        Playing = playing;

        if (!Active)
        {
            long since = 0;
            if (_fullScreenSince != 0 && nowUnix - _fullScreenSince >= (long)FullScreenStart.TotalSeconds)
            {
                since = _fullScreenSince;
            }

            if (_gpuSince != 0 && nowUnix - _gpuSince >= (long)GpuStart.TotalSeconds)
            {
                since = since == 0 ? _gpuSince : Math.Min(since, _gpuSince);
            }

            if (since == 0)
            {
                return SessionTransition.None;
            }

            Active = true;
            StartedAt = since;
            _lastActive = nowUnix;
            return SessionTransition.Started;
        }

        if (playing)
        {
            _lastActive = nowUnix;
            return SessionTransition.None;
        }

        if (nowUnix - _lastActive < (long)EndAfter.TotalSeconds)
        {
            return SessionTransition.None;
        }

        Active = false;
        EndedAt = _lastActive;
        return SessionTransition.Ended;
    }
}
