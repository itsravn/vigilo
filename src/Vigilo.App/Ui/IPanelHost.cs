using Vigilo.Core.Dashboard;
using Vigilo.Core.Health;
using Vigilo.Core.Platform;
using Vigilo.Core.Sampling;

namespace Vigilo.App.Ui;

/// <summary>What the panel needs from the app. Implemented by TrayApp; no reference remains after the panel closes.</summary>
internal interface IPanelHost
{
    DashboardLayout Layout { get; }

    RingBuffer Ring { get; }

    bool Paused { get; }

    /// <summary>"PawnIO etkin" (PawnIO active) or "Sınırlı mod" (limited mode).</summary>
    string AccessShort { get; }

    bool FullAccess { get; }

    /// <summary>The database the history view opens with a read-only connection.</summary>
    string DatabasePath { get; }

    /// <summary>Sensor keys for the history charts: GPU temperature, CPU temperature, GPU load, CPU load (null if missing).</summary>
    IReadOnlyList<string?> HistoryKeys { get; }

    /// <summary>Most recent NVMe health snapshots read on the slow tier (empty if unavailable or not read yet).</summary>
    IReadOnlyList<DiskSnapshot> LatestDisks { get; }

    /// <summary>Current user settings.</summary>
    AppSettings Settings { get; }

    /// <summary>Saves the settings and applies them right away (icon value, notification rules).</summary>
    void UpdateSettings(AppSettings settings);

    void TogglePause();

    /// <summary>Copies the diagnostic text to the clipboard; reports the result on the UI thread when done.</summary>
    void CopyDiagnostics(Action<bool> completed);

    UpdateInfo? AvailableUpdate { get; }

    bool UpdateBusy { get; }

    string? UpdateStatus { get; }

    event Action? UpdateStateChanged;

    void CheckForUpdates();

    void InstallUpdate();
}
