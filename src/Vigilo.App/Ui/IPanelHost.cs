using Vigilo.Core.Dashboard;
using Vigilo.Core.Sampling;

namespace Vigilo.App.Ui;

/// <summary>Panelin uygulamadan istedikleri. TrayApp uygular; panel kapanınca hiçbir referans kalmaz.</summary>
internal interface IPanelHost
{
    DashboardLayout Layout { get; }

    RingBuffer Ring { get; }

    bool Paused { get; }

    /// <summary>"PawnIO etkin" veya "Sınırlı mod".</summary>
    string AccessShort { get; }

    bool FullAccess { get; }

    /// <summary>Geçmiş görünümünün salt okunur bağlantıyla açacağı veritabanı.</summary>
    string DatabasePath { get; }

    /// <summary>Geçmiş grafiklerinin sensör anahtarları: GPU sıcaklık, CPU sıcaklık, GPU yük, CPU yük (yoksa null).</summary>
    IReadOnlyList<string?> HistoryKeys { get; }

    /// <summary>Güncel kullanıcı ayarları.</summary>
    Vigilo.Core.Platform.AppSettings Settings { get; }

    /// <summary>Ayarları kaydeder ve hemen uygular (simge değeri, bildirim kuralları).</summary>
    void UpdateSettings(Vigilo.Core.Platform.AppSettings settings);

    void TogglePause();

    /// <summary>Tanı metnini panoya kopyalar; bitince UI iş parçacığında sonucu bildirir.</summary>
    void CopyDiagnostics(Action<bool> completed);
}
