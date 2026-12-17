using System.Reflection;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Threading;
using Microsoft.Data.Sqlite;
using Vigilo.Core.Dashboard;
using Vigilo.Core.SelfTest;
using Vigilo.Core.Sensors;
using Vigilo.Storage;

namespace Vigilo.App.SelfTest;

/// <summary>What the self-test needs from the app (implemented by TrayApp).</summary>
internal interface ISelfTestHost
{
    Dispatcher Dispatcher { get; }

    DashboardLayout Layout { get; }

    Core.Sampling.RingBuffer Ring { get; }

    SourceStatus AccessStatus { get; }

    string AccessDescription { get; }

    long DroppedTicks { get; }

    long FailedTicks { get; }

    string? LastError { get; }

    string DatabasePath { get; }

    bool Paused { get; }

    /// <summary>Whether the panel has already been opened in this process (for the cold-open measurement).</summary>
    bool PanelEverOpened { get; }

    /// <summary>Whether the panel was drawn once off-screen at startup (so the first open is warm).</summary>
    bool PanelPrewarmed { get; }

    /// <summary>Number of disk writes (flushes) since startup.</summary>
    long FlushRuns { get; }

    /// <summary>Number of maintenance runs since the last reset.</summary>
    long MaintenanceRuns { get; }

    /// <summary>Opens the panel in test mode (does not close on focus loss). closed: when the panel closes for any reason.</summary>
    void OpenPanelForTest(Action<PanelOpenPhases> rendered, Action closed);

    void ClosePanel();

    void Notify(string title, string message, bool warning);

    /// <summary>Shown in the tray tooltip while the test runs; null = test finished.</summary>
    void SetTestStatus(string? status);

    /// <summary>Resets the maximum component durations (at the start of a measurement phase).</summary>
    void ResetTimings();

    ComponentTimings ReadTimings();

    /// <summary>The test finished (successfully or not). If started with --selftest, the app exits.</summary>
    void SelfTestCompleted();
}

/// <summary>
/// "Kendini test et" (self-test): measures the plan's acceptance criteria without the user measuring anything by hand.
/// 1) Panel closed for N min: CPU, RAM, disk, GDI (you can play a game meanwhile).
/// 2) Panel opened and closed 5 times: open time.
/// 3) Panel open for 2 min: CPU, RAM.
/// 4) Sensors, recording errors and the longest uninterrupted recording in the database.
/// The report is copied to the clipboard and saved under %LOCALAPPDATA%\Vigilo.
/// Panel measurements are not taken while a fullscreen game is open (the panel would steal focus); it waits for the game to close.
/// </summary>
internal sealed class SelfTestRunner(ISelfTestHost host) : IDisposable
{
    public const int DefaultClosedMinutes = 10;

    /// <summary>Short CPU test (--cputest): panel closed only, for this many minutes.</summary>
    public const int DefaultCpuOnlyMinutes = 3;
    private const int PanelOpenings = 5;
    private static readonly TimeSpan OpenPhase = TimeSpan.FromMinutes(2);
    private static readonly TimeSpan BetweenOpenings = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan RenderTimeout = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan FullScreenRecheck = TimeSpan.FromSeconds(30);

    // If the fullscreen app does not close within this time the panel measurements are skipped; the test never waits forever.
    private const int FullScreenMaxChecks = 10; // 10 × 30 sn = 5 dk

    private readonly PhaseRecorder _recorder = new(() => host.Paused, () => host.FlushRuns, () => host.MaintenanceRuns);
    private bool _cpuOnly;
    private readonly List<double> _openMs = [];
    private readonly List<PanelOpenPhases> _openPhases = [];
    private readonly List<DispatcherTimer> _timers = [];
    private PhaseMeasurement? _closed;
    private double _fullScreenMinutes;
    private int _timeouts;
    private bool _firstOpenIsCold;
    private bool _prewarmed;
    private bool _panelSkipped;
    private ComponentTimings? _timings;
    private ComponentTimings? _openTimings;

    public bool Running { get; private set; }

    /// <param name="cpuOnly">Short CPU test: the report is prepared right after the panel-closed measurement, without panel steps.</param>
    public void Start(int closedMinutes, bool cpuOnly = false)
    {
        if (Running)
        {
            host.Notify("Öz test zaten sürüyor", "Bitince rapor panoya kopyalanacak.", warning: false);
            return;
        }

        if (host.Paused)
        {
            host.Notify("Öz test başlamadı", "Vigilo duraklatılmış. Önce devam ettir, sonra testi başlat.", warning: true);
            return;
        }

        Running = true;
        _cpuOnly = cpuOnly;
        _openMs.Clear();
        _openPhases.Clear();
        _closed = null;
        _fullScreenMinutes = 0;
        _timeouts = 0;
        _panelSkipped = false;
        _timings = null;
        _openTimings = null;
        host.ClosePanel();
        int total = cpuOnly ? closedMinutes : closedMinutes + 3;
        host.Notify(
            (cpuOnly ? "Kısa CPU testi başladı (~" : "Öz test başladı (~") + total + " dk)",
            cpuOnly
                ? "Bilgisayarı normal kullanabilirsin. Panel açılmayacak. Bitince rapor panoya kopyalanır."
                : "Bilgisayarı normal kullanabilir, oyun da oynayabilirsin. Sonra panel kendiliğinden açılıp kapanacak; oyun açıksa oyundan çıkmanı bekler. Bitince rapor panoya kopyalanır.",
            warning: false);
        host.SetTestStatus("öz test: panel kapalı ölçülüyor");
        Status(cpuOnly
            ? "Kısa CPU testi başladı. " + closedMinutes + " dk panel kapalı ölçülecek."
            : "Öz test başladı. " + closedMinutes + " dk panel kapalı ölçülecek, sonra panel açılıp kapanacak.");
        host.ResetTimings();
        _recorder.Start();
        After(TimeSpan.FromMinutes(closedMinutes), () =>
        {
            _closed = _recorder.Stop(out _fullScreenMinutes, SelfTestReport.ClosedPeakCoreBudget);
            _timings = host.ReadTimings();
            Status("Panel kapalı ölçüm bitti.");
            if (_cpuOnly)
            {
                host.SetTestStatus("öz test: rapor hazırlanıyor");
                Finish(null);
                return;
            }

            WhenNoFullScreen(
                () =>
                {
                    host.SetTestStatus("öz test: panel açılışı");
                    Status("Panel 5 kez açılıp kapanacak (açılış süresi ölçülüyor).");
                    _firstOpenIsCold = !host.PanelEverOpened;
                    _prewarmed = host.PanelPrewarmed;
                    OpenNext(PanelOpenings);
                },
                checksLeft: FullScreenMaxChecks);
        });
    }

    private static void Status(string message) => SelfTestWatchdog.Step(message);

    /// <summary>
    /// If a fullscreen app is open, waits for it to close (so the panel does not steal focus from a game). At most 5 min;
    /// after that the panel measurements are skipped and the report says "could not be measured".
    /// </summary>
    private void WhenNoFullScreen(Action action, int checksLeft)
    {
        if (!NativeMethods.IsFullScreenAppRunning())
        {
            action();
            return;
        }

        if (checksLeft == 0)
        {
            Status("Tam ekran uygulama 5 dk içinde kapanmadı; panel ölçümleri atlanıyor.");
            _panelSkipped = true;
            host.SetTestStatus("öz test: rapor hazırlanıyor");
            Finish(null);
            return;
        }

        if (checksLeft == FullScreenMaxChecks)
        {
            Status("Tam ekran bir uygulama açık (oyun, F11 tarayıcı, video). Kapatınca panel ölçümü başlar; en fazla 5 dk beklenir.");
        }

        host.SetTestStatus("öz test: tam ekran kapanınca devam");
        After(FullScreenRecheck, () => WhenNoFullScreen(action, checksLeft - 1));
    }

    private void OpenNext(int remaining)
    {
        if (remaining == 0)
        {
            StartOpenPhase();
            return;
        }

        bool done = false, rendered = false;
        void Next()
        {
            if (done)
            {
                return;
            }

            done = true;
            if (!rendered)
            {
                _timeouts++;
            }

            host.ClosePanel();
            After(BetweenOpenings, () => OpenNext(remaining - 1));
        }

        host.OpenPanelForTest(
            phases =>
            {
                if (done)
                {
                    return;
                }

                rendered = true;
                _openMs.Add(phases.RenderedMs);
                _openPhases.Add(phases);
                After(TimeSpan.FromMilliseconds(500), Next);
            },
            closed: () => { });
        After(RenderTimeout, Next);
    }

    private void StartOpenPhase()
    {
        host.SetTestStatus("öz test: panel açık");
        Status("Panel 2 dk açık kalacak (panel açıkken yük ölçülüyor).");
        bool finished = false, closedEarly = false, recording = false;

        // The cost of opening is measured separately ("Panel açılışı"); this phase measures the steady load of an open panel.
        // So recording starts after the panel has been drawn and has settled for 3 s.
        host.OpenPanelForTest(
            _ => After(TimeSpan.FromSeconds(3), () =>
            {
                if (closedEarly)
                {
                    return;
                }

                recording = true;
                host.ResetTimings();
                _recorder.Start();
                After(OpenPhase, () =>
                {
                    finished = true;
                    var open = _recorder.Stop(out double fullScreen, SelfTestReport.OpenPeakCoreBudget);
                    _openTimings = host.ReadTimings();
                    _fullScreenMinutes += fullScreen;
                    host.ClosePanel();
                    host.SetTestStatus("öz test: rapor hazırlanıyor");
                    Status("Rapor hazırlanıyor.");
                    Finish(open);
                });
            }),
            closed: () =>
            {
                // If closed early with Esc / Alt+F4, the "panel open" measurement is invalid.
                if (finished || closedEarly)
                {
                    return;
                }

                closedEarly = true;
                if (recording)
                {
                    _recorder.MarkInterrupted(); // reported as invalid at the end of the phase
                }
                else
                {
                    finished = true;
                    host.SetTestStatus("öz test: rapor hazırlanıyor");
                    Status("Panel ölçüm başlamadan kapandı; rapor hazırlanıyor.");
                    Finish(null);
                }
            });
    }

    private void Finish(PhaseMeasurement? open)
    {
        // Sensor readings are taken on the UI thread; the database scan runs in the background.
        var probes = SelfTestProbes.From(host.Layout, host.Ring);
        var closed = _closed!;
        var openMs = _openMs.ToArray();
        var openPhases = _openPhases.ToArray();
        var access = host.AccessStatus;
        string accessText = host.AccessDescription;
        long dropped = host.DroppedTicks, failed = host.FailedTicks;
        string? lastError = host.LastError;
        string dbPath = host.DatabasePath;
        double fullScreen = _fullScreenMinutes;

        int timeouts = _timeouts;
        bool cold = _firstOpenIsCold;
        bool prewarmed = _prewarmed;
        bool skipped = _panelSkipped;
        bool cpuOnly = _cpuOnly;
        var timings = _timings;
        var openTimings = _openTimings;
        ThreadPool.QueueUserWorkItem(_ =>
        {
            try
            {
                var (stats, dbMb) = ReadHistory(dbPath);
                IReadOnlyList<Core.Health.DiskSnapshot>? disks;
                var diskNotes = new List<string>();
                try
                {
                    disks = NvmeHealthReader.Read(diskNotes);
                }
#pragma warning disable CA1031 // If the disk cannot be read it shows up as a warning in the report.
                catch (Exception ex)
#pragma warning restore CA1031
                {
                    disks = [];
                    diskNotes.Add(ex.GetType().Name + ": " + ex.Message);
                }

                var input = new SelfTestInput
                {
                    Disks = disks,
                    DiskNotes = diskNotes,
                    LocalTime = DateTime.Now,
                    OsDescription = DiagnosticReport.OsName(Environment.OSVersion.Version),
                    AppVersion = DiagnosticReport.ShortVersion(typeof(SelfTestRunner).Assembly
                        .GetCustomAttribute<System.Reflection.AssemblyInformationalVersionAttribute>()?.InformationalVersion),
                    AccessStatus = access,
                    AccessDescription = accessText,
                    Sensors = probes,
                    PanelClosed = closed,
                    PanelOpen = open,
                    PanelOpenMs = openMs,
                    PanelOpenPhases = openPhases,
                    PanelOpenTimeouts = timeouts,
                    FirstOpenIsCold = cold,
                    PanelPrewarmed = prewarmed,
                    PanelSkippedForFullScreen = skipped,
                    CpuOnly = cpuOnly,
                    Timings = timings,
                    OpenTimings = openTimings,
                    FullScreenMinutes = fullScreen,
                    DroppedTicks = dropped,
                    FailedTicks = failed,
                    LastError = lastError,
                    LongestRunHours = stats?.LongestRunHours,
                    RawSpanHours = stats?.RawSpanHours ?? 0,
                    DatabaseMb = dbMb,
                };
                var checks = SelfTestReport.Evaluate(input);
                string text = SelfTestReport.Build(input, checks);
                string? path = Save(text);
                host.Dispatcher.BeginInvoke(() => Deliver(text, path, SelfTestReport.Summary(checks), checks.Any(c => c.Result == CheckResult.Failed)));
            }
#pragma warning disable CA1031 // Even if the report cannot be built, the app must not crash and the test must not stay "running".
            catch (Exception ex)
#pragma warning restore CA1031
            {
                host.Dispatcher.BeginInvoke(() =>
                {
                    Running = false;
                    host.SetTestStatus(null);
                    host.Notify("Öz test raporu hazırlanamadı", ex.GetType().Name + ": " + ex.Message, warning: true);
                    Status("Rapor hazırlanamadı: " + ex.GetType().Name + ": " + ex.Message);
                    host.SelfTestCompleted();
                });
            }
        });
    }

    private void Deliver(string text, string? path, string summary, bool anyFailed)
    {
        bool copied;
        try
        {
            Clipboard.SetDataObject(text, copy: true);
            copied = true;
        }
        catch (ExternalException)
        {
            copied = false;
        }

        Running = false;
        host.SetTestStatus(null);
        Status("Öz test bitti: " + summary + (copied ? ". Rapor panoya kopyalandı." : ".") + (path is null ? "" : " Dosya: " + path));
        SelfTestWatchdog.WriteBlock(text);
        host.SelfTestCompleted();

        host.Notify(
            "Öz test bitti: " + summary,
            (copied ? "Rapor panoya kopyalandı, bana yapıştırabilirsin." : "Rapor panoya kopyalanamadı.") + (path is null ? "" : " Dosya: " + path),
            warning: anyFailed);
    }

    private static (RecordingStats? Stats, double DatabaseMb) ReadHistory(string dbPath)
    {
        double sizeMb = 0;
        foreach (string suffix in (string[])["", "-wal", "-shm"])
        {
            try
            {
                var file = new FileInfo(dbPath + suffix);
                if (file.Exists)
                {
                    sizeMb += file.Length / 1024.0 / 1024.0;
                }
            }
            catch (IOException)
            {
                // -wal/-shm may have been deleted during the measurement.
            }
        }

        try
        {
            using var connection = VigiloDatabase.OpenReader(dbPath);
            return (RecordingStatsQuery.Load(connection, maxGapSeconds: 10), sizeMb);
        }
        catch (SqliteException)
        {
            return (null, sizeMb);
        }
    }

    private static string? Save(string text)
    {
        try
        {
            string dir = Path.GetDirectoryName(Core.Platform.AppSettings.DefaultPath)!;
            Directory.CreateDirectory(dir);
            string path = Path.Combine(dir, "oz-test-" + DateTime.Now.ToString("yyyyMMdd-HHmm", System.Globalization.CultureInfo.InvariantCulture) + ".md");
            File.WriteAllText(path, text, new System.Text.UTF8Encoding(encoderShouldEmitUTF8Identifier: true)); // BOM: so Windows PowerShell 5.1 Get-Content reads it correctly
            return path;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private void After(TimeSpan delay, Action action)
    {
        var timer = new DispatcherTimer(DispatcherPriority.Background, host.Dispatcher) { Interval = delay };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            _timers.Remove(timer);
            action();
        };
        _timers.Add(timer);
        timer.Start();
    }

    public void Dispose()
    {
        foreach (var timer in _timers)
        {
            timer.Stop();
        }

        _timers.Clear();
        _recorder.Dispose();
    }
}
