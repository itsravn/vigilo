using Vigilo.Core.Dashboard;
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

    /// <summary>Current user settings.</summary>
    Vigilo.Core.Platform.AppSettings Settings { get; }

    /// <summary>Saves the settings and applies them right away (icon value, notification rules).</summary>
    void UpdateSettings(Vigilo.Core.Platform.AppSettings settings);

    void TogglePause();

    /// <summary>Copies the diagnostic text to the clipboard; reports the result on the UI thread when done.</summary>
    void CopyDiagnostics(Action<bool> completed);
}
