namespace Vigilo.Core.Health;

/// <summary>
/// Yavaş kademe: disk sağlık değerlerini 10 dk'da bir, kayıt iş parçacığında okur; örnekleme döngüsüne dokunmaz.
/// Okuma işlevi platforma özeldir (App: NVMe sağlık sayfası, Windows IOCTL). Okuma hata verirse disk izleme bu
/// oturumda kapanır; çökme yok. Değerler veritabanına yazılmaz; yalnızca kuralların ürettiği olaylar kalır.
/// </summary>
public sealed class DiskHealthReader(Func<IReadOnlyList<DiskSnapshot>> read)
{
    private bool _failed;

    /// <summary>Disk izleme bu oturumda kapandı mı.</summary>
    public bool Failed => _failed;

    /// <summary>Diskleri okur; izleme kapandıysa null.</summary>
    public IReadOnlyList<DiskSnapshot>? Read()
    {
        if (_failed)
        {
            return null;
        }

        try
        {
            return read();
        }
#pragma warning disable CA1031 // Sürücü/IOCTL hatası yalnızca bu özelliği kapatır; uygulama çökmemeli.
        catch (Exception)
#pragma warning restore CA1031
        {
            _failed = true;
            return null;
        }
    }
}
