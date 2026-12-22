using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using H.NotifyIcon;
using H.NotifyIcon.Core;
using Vigilo.App.SelfTest;
using Vigilo.App.Ui;
using Vigilo.Core.Dashboard;
using Vigilo.Core.Health;
using Vigilo.Core.Health.Rules;
using Vigilo.Core.Platform;
using Vigilo.Core.Sampling;
using Vigilo.Core.SelfTest;
using Vigilo.Core.Sessions;
using Vigilo.Core.Sensors;
using Vigilo.Storage;

namespace Vigilo.App;

/// <summary>
/// Default mode: tray icon, right-click menu and flyout panel.
/// While the panel is closed, the only UI work is the icon timer (2 s, 10 s while a fullscreen app runs),
/// and the icon is redrawn only when the displayed value changes.
/// </summary>
internal sealed class TrayApp : IPanelHost, ISelfTestHost, IDisposable
{
    private const int MaxTooltip = 127;
    private const string MutexName = @"Local\Vigilo.SingleInstance";
    private static readonly TimeSpan SampleTick = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan IconTick = SampleTick;
    private static readonly TimeSpan IconTickFullScreen = TimeSpan.FromSeconds(10);

    // Clicking the icon first closes the panel (Deactivated), then the click arrives; a click in that window does not reopen the panel.
    private static readonly TimeSpan ReopenGuard = TimeSpan.FromMilliseconds(300);

    private readonly string _settingsPath = AppSettings.DefaultPath;
    private readonly VigiloDatabase _db;
    private readonly BatchWriter _writer;
    private readonly StorageWorker _storage;
    private readonly LhmSource _lhm;
    private readonly SamplerService _sampler;
    private readonly TrayIconRenderer _renderer = new();

    private AppSettings _settings;
    private TaskbarIcon? _icon;
    private DispatcherTimer? _timer;
    private DiagnosticCopier? _copier;
    private FlyoutWindow? _panel;
    private long _panelClosedAt;
    private (TrayIndicator Indicator, bool Paused)? _shown;
    private MenuItem? _pauseItem;
    private MenuItem? _autostartItem;
    private MenuItem? _updateItem;
    private readonly List<MenuItem> _metricItems = [];
    private bool _disposed;
    private SelfTestRunner? _selfTest;
    private bool _panelEverOpened;
    private FlyoutWindow? _prewarmPanel;
    private DispatcherTimer? _healthTimer;
    private DispatcherTimer? _updateTimer;
    private AppUpdater? _updater;
    private HealthSensors _healthSensors = HealthSensors.None;
    private readonly HealthJob _health = new([new RamPressureRule(), new IdleLoadRule(), new TempDriftRule(), new GpuThrottleRule(), new DiskHealthRule()]);

    // Slow tier: the NVMe health log is read every 10 min from Windows' storage driver (without LHM).
    private readonly DiskHealthReader _disks = new(NvmeHealthReader.Read);
    private IReadOnlyList<DiskSnapshot> _latestDisks = [];
    private bool _panelPrewarmed;

    // Game sessions: detection and accumulation on the UI timer (icon tick), recording on the StorageWorker.
    private readonly GameSessionDetector _session = new();
    private readonly SessionAccumulator _sessionAcc = new();
    private string? _sessionProcess;
    private long _sessionId = -1; // read/written only by the storage thread
    private bool _exitAfterSelfTest;
    private long _maxUiTickTicks;
    private long _maxUiTickCycles;
    private double _cyclesPerMs;
    private string? _testStatus;
    private Dispatcher? _dispatcher;

    /// <summary>Diagnostic experiment (--no-nvml): see LhmOptions.DisableNvml.</summary>
    private static bool s_noNvml;

    private TrayApp()
    {
        _settings = AppSettings.Load(_settingsPath);
        _db = VigiloDatabase.Open(VigiloDatabase.DefaultPath);
        Ring = RingBuffer.ForWindow(TimeSpan.FromMinutes(10), SampleTick);
        _writer = new BatchWriter(_db);
        _storage = new StorageWorker(_writer, _db, TimeProvider.System);
        // NVIDIA cards are read directly through NVML (LHM's NVIDIA path breaks the CPU peak budget); without NVML, LHM reads them.
        // NvmlSource must be opened before LHM: LHM checks its state while opening.
        var nvml = new NvmlSource();
        _lhm = new LhmSource(LhmOptions.FastTier with
        {
            DisableNvml = s_noNvml,
            SkipNvidiaGpu = () => !s_noNvml && nvml.Status == SourceStatus.Full,
        }, Autostart.IsElevated);
        SourceRegistration[] sources = s_noNvml // diagnostic experiment: the old LHM path
            ? [new(_lhm, SampleTick), new(new PdhSource(), SampleTick), new(new NetSource(), SampleTick)]
            : [new(nvml, SampleTick), new(_lhm, SampleTick), new(new PdhSource(), SampleTick), new(new NetSource(), SampleTick)];
        _sampler = new SamplerService(
            sources,
            [Ring, _writer],
            TimeProvider.System,
            SampleTick);
        Layout = new DashboardLayout();
    }

    public DashboardLayout Layout { get; private set; }

    public RingBuffer Ring { get; }

    public bool Paused => _sampler.Paused;

    public string DatabasePath => _db.Path;

    public AppSettings Settings => _settings;

    public void UpdateSettings(AppSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        bool metricChanged = settings.IconMetric != _settings.IconMetric;
        SaveSettings(settings);
        if (metricChanged)
        {
            UpdateIcon();
        }
    }

    public IReadOnlyList<string?> HistoryKeys { get; private set; } = [null, null, null, null];

    public IReadOnlyList<DiskSnapshot> LatestDisks => Volatile.Read(ref _latestDisks);

    public UpdateInfo? AvailableUpdate => _updater?.Available;

    public bool UpdateBusy => _updater?.Busy == true;

    public string? UpdateStatus => _updater?.StatusText;

    public event Action? UpdateStateChanged;

    public void CheckForUpdates() =>
        _updater?.StartCheck(manual: true, fullScreen: NativeMethods.IsFullScreenAppRunning(), inQuietHours: false);

    public void InstallUpdate() => _updater?.StartInstall();

    public bool FullAccess => _lhm.Status == SourceStatus.Full;

    public string AccessShort => FullAccess ? "PawnIO etkin" : "Sınırlı mod";

    /// <summary>The "Sensör erişimi" (sensor access) line of the diagnostic text.</summary>
    private string AccessLong => DiagnosticReport.AccessText(_lhm.Status, _lhm.StatusDetail)
        + (s_noNvml ? " (tanı deneyi: NVIDIA NVML kapalı, GPU gücü okunmuyor)" : "");

    /// <param name="selfTestMinutes">If given, the self-test starts 30 s after the app starts (--selftest).</param>
    public static int Run(int? selfTestMinutes = null, bool cpuOnly = false, bool noNvml = false)
    {
        s_noNvml = noNvml;
        using var mutex = new Mutex(initiallyOwned: false, MutexName);
        if (!TryAcquire(mutex, selfTestMinutes is not null))
        {
            // Already running: the second instance exits silently.
            return 0;
        }

        // Unexpected errors on non-UI threads should also end up in the log (the process still exits).
        AppDomain.CurrentDomain.UnhandledException += (_, e) => WriteCrashLog(e.ExceptionObject as Exception);

        ProcessTuning.ApplyBackgroundMode();

        // The panel is a simple 360 px surface: it is rendered in software instead of on the GPU (Direct3D). That way the
        // graphics driver's DLLs and a D3D device are never loaded (for RAM, first-open time and the "0 % GPU" goal).
        System.Windows.Media.RenderOptions.ProcessRenderMode = System.Windows.Interop.RenderMode.SoftwareOnly;
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        TrayApp tray;
        try
        {
            Log("Veritabanı açılıyor.");
            tray = new TrayApp { _exitAfterSelfTest = selfTestMinutes is not null };
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or Microsoft.Data.Sqlite.SqliteException or InvalidOperationException)
        {
            WriteCrashLog(ex);
            Log("HATA: Vigilo başlatılamadı: " + ex.Message);
            if (selfTestMinutes is null)
            {
                MessageBox.Show("Vigilo başlatılamadı: " + ex.Message, "Vigilo", MessageBoxButton.OK, MessageBoxImage.Error);
            }

            return 1;
        }

        using var owned = tray;
        app.SessionEnding += (_, _) => tray.Shutdown(app);
        app.DispatcherUnhandledException += (_, e) =>
        {
            WriteCrashLog(e.Exception);
            Log("HATA: " + e.Exception.GetType().Name + ": " + e.Exception.Message);
            e.Handled = true;
            tray.Shutdown(app);
        };
        app.Startup += (_, _) =>
        {
            tray.Start(app);
            if (selfTestMinutes is { } minutes)
            {
                // Tell the watchdog that the UI is alive (if the UI freezes, the watchdog logs it).
                var ping = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(5) };
                ping.Tick += (_, _) => SelfTestWatchdog.PingFromUi();
                ping.Start();

                // Keep the startup cost out of the measurement.
                SelfTestWatchdog.Step("Vigilo tepside çalışıyor. Isınma: 30 sn sonra ölçüm başlayacak.");
                var warmup = new DispatcherTimer { Interval = TimeSpan.FromSeconds(30) };
                warmup.Tick += (_, _) =>
                {
                    warmup.Stop();
                    tray.StartSelfTest(minutes, cpuOnly);
                };
                warmup.Start();
            }
        };
        int code = app.Run();
        mutex.ReleaseMutex();
        return code;
    }

    private static void Log(string message) => SelfTestWatchdog.Step(message);

    /// <summary>
    /// Single-instance lock. In the self-test, if an earlier Vigilo (e.g. a copy hidden in the tray, left over from an
    /// old test) holds the lock, it is closed; otherwise the new instance exits silently.
    /// </summary>
    private static bool TryAcquire(Mutex mutex, bool selfTest)
    {
        try
        {
            if (mutex.WaitOne(0))
            {
                return true;
            }

            if (!selfTest)
            {
                return false;
            }

            Log("Çalışan başka bir Vigilo bulundu, öz test için kapatılıyor.");
            using var self = Process.GetCurrentProcess();
            foreach (var other in Process.GetProcessesByName(self.ProcessName))
            {
                using (other)
                {
                    if (other.Id != self.Id)
                    {
                        try
                        {
                            other.Kill();
                            other.WaitForExit(5000);
                        }
                        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
                        {
                            Log("Önceki Vigilo kapatılamadı: " + ex.Message);
                        }
                    }
                }
            }

            if (mutex.WaitOne(TimeSpan.FromSeconds(10)))
            {
                return true;
            }

            Log("HATA: Önceki Vigilo kapanmadı. Görev Yöneticisi'nden Vigilo.App'i kapatıp tekrar dene.");
            return false;
        }
        catch (AbandonedMutexException)
        {
            // The previous instance exited without releasing the lock; the lock is ours now.
            return true;
        }
    }

    private void Start(Application app)
    {
        // Order matters: storage first, sampler second; the reverse on shutdown.
        Log("Sensörler açılıyor (LibreHardwareMonitor, PawnIO). Bu birkaç saniye sürebilir.");
        _sampler.Open();
        Layout = DashboardLayout.Resolve(_sampler.Sensors);
        _healthSensors = HealthSensors.Resolve(_sampler.Sensors, Layout);
        HistoryKeys = [Key(Layout.GpuTemp), Key(Layout.CpuTemp), Key(Layout.GpuLoad), Key(Layout.CpuLoad)];
        Log("Sensörler açıldı: " + _sampler.Sensors.Count + " sensör. Erişim: " + AccessLong);
        _storage.Start();
        _storage.Post(db => SessionStore.CloseOrphans(db, DateTimeOffset.UtcNow.ToUnixTimeSeconds()));
        _sampler.Start();
        Log("Tepsi simgesi oluşturuluyor.");

        _dispatcher = app.Dispatcher;
        _copier = new DiagnosticCopier(app.Dispatcher, Ring, () => Layout, () => AccessLong);
        _updater = new AppUpdater(app.Dispatcher, () => _settings, SaveSettings, Notify, () => Shutdown(app));
        _updater.StateChanged += () => UpdateStateChanged?.Invoke();
        ThreadPool.QueueUserWorkItem(_ => AppUpdater.CleanupStaging());
        NativeMethods.AllowTaskbarCreatedMessage();
        _icon = new TaskbarIcon
        {
            NoLeftClickDelay = true,
            ContextMenu = BuildMenu(app),
            ToolTipText = "Vigilo",
        };
        _icon.TrayLeftMouseUp += (_, _) => TogglePanel();
        _icon.ForceCreate(enablesEfficiencyMode: false);

        _timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = IconTick };
        _timer.Tick += (_, _) =>
        {
            long started = Stopwatch.GetTimestamp();
            long cycles = ThreadCpu.Cycles();
            UpdateIcon();
            _maxUiTickTicks = Math.Max(_maxUiTickTicks, Stopwatch.GetTimestamp() - started);
            _maxUiTickCycles = Math.Max(_maxUiTickCycles, ThreadCpu.Cycles() - cycles);
        };
        _timer.Start();
        UpdateIcon();
        SchedulePrewarm();
        // First evaluation 15 s after startup: the one-off compile cost of the health code (measured in a short test:
        // ~480 ms CPU, almost all JIT) lands in the startup warm-up instead of during a game. After that every 10 min
        // (later runs use compiled code).
        _healthTimer = new DispatcherTimer(DispatcherPriority.Background) { Interval = FirstHealthDelay };
        _healthTimer.Tick += (_, _) =>
        {
            _healthTimer.Interval = HealthInterval;
            EvaluateHealth();
        };
        _healthTimer.Start();

        if (!FullAccess && !_settings.LimitedModeNoticeShown)
        {
            _icon.ShowNotification("Vigilo sınırlı modda", _lhm.StatusDetail ?? "Bazı sensörler okunamıyor.", NotificationIcon.Info);
            SaveSettings(_settings with { LimitedModeNoticeShown = true });
        }

        if (!_exitAfterSelfTest)
        {
            ScheduleTrayHint();
            ScheduleUpdateCheck();
        }

        // The Task Scheduler query can take ~100 ms; it is looked up in the background before the menu opens.
        ThreadPool.QueueUserWorkItem(_ =>
        {
            bool enabled = SafeIsAutostartEnabled();
            app.Dispatcher.BeginInvoke(() =>
            {
                if (_autostartItem is not null)
                {
                    _autostartItem.IsChecked = enabled;
                }
            });
        });
    }

    /// <summary>
    /// The first cold open took ~470 ms (JIT, fonts, rendering stack). Shortly after startup the panel is drawn once
    /// off-screen and closed, so the user's first click is a warm open too.
    /// The self-test goes through the same path (before its 30 s warm-up ends), so the measurement reflects real use.
    /// </summary>
    private void SchedulePrewarm()
    {
        int retries = 0;
        var delay = new DispatcherTimer(DispatcherPriority.Background) { Interval = PrewarmDelay };
        delay.Tick += (_, _) =>
        {
            switch (PanelPrewarm.Decide(_disposed, _panel is not null || _panelEverOpened, NativeMethods.IsFullScreenAppRunning(), retries))
            {
                case PrewarmAction.Retry:
                    retries++;
                    delay.Interval = PrewarmRetry;
                    return;
                case PrewarmAction.Run:
                    Prewarm();
                    break;
            }

            delay.Stop();
        };
        delay.Start();
    }

    private static readonly TimeSpan PrewarmDelay = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan PrewarmRetry = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan TrayHintDelay = TimeSpan.FromSeconds(3);
    private static readonly TimeSpan FirstUpdateCheckDelay = TimeSpan.FromSeconds(45);
    private static readonly TimeSpan UpdateCheckPollInterval = TimeSpan.FromHours(1);

    private void ScheduleTrayHint()
    {
        if (_settings.TrayHintShown)
        {
            return;
        }

        var timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TrayHintDelay };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            if (_disposed || _settings.TrayHintShown)
            {
                return;
            }

            if (!NativeMethods.IsFullScreenAppRunning())
            {
                Notify(
                    "Vigilo sistem tepsisinde çalışıyor",
                    "Sağ alttaki ^ menüsünden Vigilo simgesini görev çubuğuna sürükleyip sabitleyebilirsin.",
                    warning: false);
                SaveSettings(_settings with { TrayHintShown = true });
            }
        };
        timer.Start();
    }

    private void ScheduleUpdateCheck()
    {
        _updateTimer = new DispatcherTimer(DispatcherPriority.Background) { Interval = FirstUpdateCheckDelay };
        _updateTimer.Tick += (_, _) =>
        {
            _updateTimer.Interval = UpdateCheckPollInterval;
            if (_disposed || _exitAfterSelfTest || SelfTestRunning)
            {
                return;
            }

            bool fullScreen = NativeMethods.IsFullScreenAppRunning();
            long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            if (!UpdateCheck.ShouldAutoCheck(_settings.AutoCheckUpdates, _settings.LastUpdateCheckUnix, now, fullScreen))
            {
                return;
            }

            bool quiet = NotificationPolicy.InQuietHours(_settings.Notifications, TimeOnly.FromDateTime(DateTime.Now));
            _updater?.StartCheck(manual: false, fullScreen: fullScreen, inQuietHours: quiet);
        };
        _updateTimer.Start();
    }

    /// <summary>If the off-screen window is not drawn for any reason, it is closed after at most this long.</summary>
    private static readonly TimeSpan PrewarmTimeout = TimeSpan.FromSeconds(5);

    private void Prewarm()
    {
        try
        {
            var panel = new FlyoutWindow(this, Theme.Current(), Stopwatch.StartNew(), closeOnDeactivate: false, rendered: null, prewarm: true);
            var timeout = new DispatcherTimer(DispatcherPriority.Background) { Interval = PrewarmTimeout };
            timeout.Tick += (_, _) => panel.CloseOnce();
            panel.ContentRendered += (_, _) =>
            {
                _panelPrewarmed = true;
                panel.CloseOnce();
            };
            panel.Closed += (_, _) =>
            {
                timeout.Stop();
                _prewarmPanel = null;
            };
            _prewarmPanel = panel;
            panel.PlaceBeforeShow();
            timeout.Start();
            panel.Show();
            SelfTestWatchdog.Write("Panel arka planda hazırlanıyor (ilk açılış hızlı olsun diye).");
        }
#pragma warning disable CA1031 // If warm-up fails, the first open is just a little slower.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            _prewarmPanel?.CloseOnce();
            _prewarmPanel = null;
            SelfTestWatchdog.Write("Panel hazırlanamadı: " + ex.Message);
        }
    }

    public void TogglePause()
    {
        _sampler.Paused = !_sampler.Paused;
        UpdateIcon();
    }

    public void CopyDiagnostics(Action<bool> completed) => _copier?.Start(completed);

    private void StartSelfTest(int minutes, bool cpuOnly = false)
    {
        _selfTest ??= new SelfTestRunner(this);
        _selfTest.Start(minutes, cpuOnly);
    }

    private bool SelfTestRunning => _selfTest?.Running == true;

    private void TogglePanel()
    {
        if (SelfTestRunning)
        {
            Notify("Öz test sürüyor", "Ölçüm bozulmasın diye panel test bitene kadar açılmıyor.", warning: false);
            return;
        }

        if (_panel is not null)
        {
            _panel.CloseOnce();
            return;
        }

        if (Stopwatch.GetElapsedTime(_panelClosedAt) < ReopenGuard)
        {
            return;
        }

        OpenPanel();
    }

    private void OpenPanel()
    {
        if (SelfTestRunning)
        {
            Notify("Öz test sürüyor", "Ölçüm bozulmasın diye panel test bitene kadar açılmıyor.", warning: false);
            return;
        }

        OpenPanelCore(closeOnDeactivate: true, rendered: null);
    }

    private FlyoutWindow OpenPanelCore(bool closeOnDeactivate, Action<PanelOpenPhases>? rendered)
    {
        if (_panel is not null)
        {
            _panel.Activate();
            return _panel;
        }

        var clock = Stopwatch.StartNew();
        ProcessTuning.SetBackgroundMode(false);
        _prewarmPanel?.CloseOnce();
        FlyoutWindow? panel = null;
        try
        {
            panel = new FlyoutWindow(this, Theme.Current(), clock, closeOnDeactivate, rendered);
            panel.Closed += (_, _) =>
            {
                ProcessTuning.SetBackgroundMode(true);
                // Panel objects are collected at the next GC. The working set is deliberately not trimmed: that would lower the
                // measurement artificially. Memory after the panel closes is measured with PerfProbe on a real PC.
                _panel = null;
                _panelClosedAt = Stopwatch.GetTimestamp();
            };
            _panel = panel;
            _panelEverOpened = true;
            panel.PlaceBeforeShow();
            panel.Show();
            panel.Activate();
            return panel;
        }
        catch
        {
            // If the panel fails to open, the process must not stay in foreground mode (panel-closed CPU budget).
            _panel = null;
            ProcessTuning.SetBackgroundMode(true);
            try
            {
                panel?.CloseOnce();
            }
#pragma warning disable CA1031 // The original error is rethrown below.
            catch (Exception)
#pragma warning restore CA1031
            {
            }

            throw;
        }
    }

    // ISelfTestHost
    Dispatcher ISelfTestHost.Dispatcher => _dispatcher ?? throw new InvalidOperationException("Uygulama henüz başlamadı.");

    bool ISelfTestHost.PanelEverOpened => _panelEverOpened;

    bool ISelfTestHost.PanelPrewarmed => _panelPrewarmed;

    long ISelfTestHost.FlushRuns => _storage.FlushRuns;

    long ISelfTestHost.MaintenanceRuns => _storage.MaintenanceRuns;

    SourceStatus ISelfTestHost.AccessStatus => _lhm.Status;

    string ISelfTestHost.AccessDescription => AccessLong;

    long ISelfTestHost.DroppedTicks => _writer.DroppedTicks;

    long ISelfTestHost.FailedTicks => _writer.FailedTicks;

    string? ISelfTestHost.LastError => _storage.LastError ?? _sampler.LastError;

    string ISelfTestHost.DatabasePath => _db.Path;

    void ISelfTestHost.OpenPanelForTest(Action<PanelOpenPhases> rendered, Action closed) =>
        OpenPanelCore(closeOnDeactivate: false, rendered).Closed += (_, _) => closed();

    void ISelfTestHost.ClosePanel() => _panel?.CloseOnce();

    void ISelfTestHost.Notify(string title, string message, bool warning) => Notify(title, message, warning);

    void ISelfTestHost.ResetTimings()
    {
        _sampler.ResetDiagnostics();
        _lhm.ResetUpdateTimings();
        _storage.ResetDiagnostics();
        _maxUiTickTicks = 0;
        _maxUiTickCycles = 0;
        FlyoutWindow.MaxRefreshTicks = 0;
        if (_cyclesPerMs <= 0)
        {
            // For converting cycles to milliseconds; once before measuring starts (~50 ms).
            _cyclesPerMs = ThreadCpu.CalibrateCyclesPerMs();
        }
    }

    ComponentTimings ISelfTestHost.ReadTimings() => new(
        _sampler.MaxTickDuration.TotalMilliseconds,
        _storage.MaxFlushDuration.TotalMilliseconds,
        _storage.MaxMaintenanceDuration.TotalMilliseconds,
        _storage.MaintenanceRuns,
        Stopwatch.GetElapsedTime(0, _maxUiTickTicks).TotalMilliseconds,
        FlyoutWindow.MaxRefreshTicks == 0 ? double.NaN : Stopwatch.GetElapsedTime(0, FlyoutWindow.MaxRefreshTicks).TotalMilliseconds)
    {
        SampleCpuMs = Cpu(_sampler.MaxTickCycles),
        FlushCpuMs = Cpu(_storage.MaxFlushCycles),
        MaintenanceCpuMs = Cpu(_storage.MaxMaintenanceCycles),
        UiTickCpuMs = Cpu(_maxUiTickCycles),
        Parts = ReadParts(),
    };

    private double Cpu(long cycles) => ThreadCpu.ToMs(cycles, _cyclesPerMs);

    /// <summary>Poll time per source and Update time per LHM hardware item.</summary>
    private List<PartTiming> ReadParts()
    {
        var parts = new List<PartTiming>();
        foreach (var (name, max, cycles) in _sampler.SourceTimings())
        {
            parts.Add(new PartTiming(name + " (toplam)", max.TotalMilliseconds, Cpu(cycles)));
        }

        foreach (var (name, max, cycles) in _lhm.UpdateTimings())
        {
            parts.Add(new PartTiming(name, max.TotalMilliseconds, Cpu(cycles)));
        }

        return parts;
    }

    void ISelfTestHost.SelfTestCompleted()
    {
        SelfTestWatchdog.Done();
        if (_exitAfterSelfTest && _dispatcher is not null)
        {
            SelfTestWatchdog.Write("Vigilo kapatılıyor. Normal kullanım için komutu --selftest olmadan çalıştırabilirsin.");
            Shutdown(Application.Current);
        }
    }

    void ISelfTestHost.SetTestStatus(string? status)
    {
        _testStatus = status;
        _shown = null; // ipucunu yeniden kur
        UpdateIcon();
    }

    /// <summary>
    /// Every 10 minutes: whether the user is idle and the fullscreen state are read here (UI); series, rules and the
    /// database run on the storage thread. Warnings to show come back to the UI.
    /// </summary>
    private void EvaluateHealth()
    {
        if (_disposed || _sampler.Paused || _dispatcher is null)
        {
            return;
        }

        // Gamepad input is not reflected in GetLastInputInfo: if a gamepad was used since the last evaluation, the user is not idle.
        double idle = NativeMethods.GamepadUsedSinceLastCheck() ? 0 : NativeMethods.UserIdleSeconds();
        bool fullScreen = NativeMethods.IsFullScreenAppRunning();
        bool onBattery = NativeMethods.IsOnBattery();
        var settings = _settings.Notifications;
        var sensors = _healthSensors;
        var dispatcher = _dispatcher;
        _storage.Post(db =>
        {
            var disks = _disks.Read();
            if (disks is not null)
            {
                Volatile.Write(ref _latestDisks, disks);
            }

            var input = HealthInput.From(Ring, sensors, DateTimeOffset.UtcNow.ToUnixTimeSeconds(), idle, fullScreen)
                with { Disks = disks, OnBattery = onBattery };
            var show = _health.Run(db, input, settings, TimeOnly.FromDateTime(DateTime.Now));
            if (show.Count > 0)
            {
                dispatcher.BeginInvoke(() =>
                {
                    if (_disposed)
                    {
                        return;
                    }

                    foreach (var e in show)
                    {
                        Notify(HealthTitle(e.Kind), e.Message, warning: e.Severity >= HealthSeverity.Warning);
                    }
                });
            }
        });
    }

    private static string HealthTitle(HealthKind kind) => kind switch
    {
        HealthKind.RamPressure => "Vigilo: bellek dolu",
        HealthKind.IdleLoad => "Vigilo: boşta yük",
        HealthKind.TempDrift => "Vigilo: sıcaklık artışı",
        HealthKind.Throttling => "Vigilo: performans düşüşü",
        HealthKind.DiskHealth => "Vigilo: disk sağlığı",
        _ => "Vigilo",
    };

    private static readonly TimeSpan HealthInterval = TimeSpan.FromMinutes(10);
    private static readonly TimeSpan FirstHealthDelay = TimeSpan.FromSeconds(15);

    private void Notify(string title, string message, bool warning) =>
        _icon?.ShowNotification(title, message, warning ? NotificationIcon.Warning : NotificationIcon.Info);

    private void UpdateIcon()
    {
        if (_icon is null || _timer is null)
        {
            return;
        }

        bool fullScreen = NativeMethods.IsFullScreenAppRunning();
        TrackSession(fullScreen);
        var wanted = fullScreen ? IconTickFullScreen : IconTick;
        if (_timer.Interval != wanted)
        {
            _timer.Interval = wanted;
        }

        long age = DateTimeOffset.UtcNow.ToUnixTimeSeconds() - _sampler.LastTickUnix;
        var indicator = TrayIndicator.Current(Layout, Ring, _settings.IconMetric, Paused, age);
        if (_shown is { } shown && shown.Indicator == indicator && shown.Paused == Paused)
        {
            return; // No change: neither the icon nor the tooltip is regenerated.
        }

        try
        {
            var rendered = _renderer.Render(indicator.Text, indicator.Level);
            if (rendered is not null)
            {
                try
                {
                    _icon.UpdateIcon(rendered);
                }
                finally
                {
                    _renderer.ReleasePrevious();
                }
            }

            string tip = TrayIndicator.Tooltip(indicator, Paused) + (_testStatus is null ? "" : " · " + _testStatus);
            _icon.ToolTipText = tip.Length <= MaxTooltip ? tip : tip[..MaxTooltip]; // shell limit is 127 characters
            _shown = (indicator, Paused);
        }
        catch (Exception ex) when (ex is System.Runtime.InteropServices.ExternalException or ArgumentException)
        {
            // Transient GDI+/shell error: this tick is skipped and retried on the next one.
        }
    }

    /// <summary>
    /// Called on the icon tick (2 s, 10 s in fullscreen). Start and end are written to the database on the storage thread;
    /// performance drops in a session are counted from the events written by the 10-minute health runs.
    /// </summary>
    private void TrackSession(bool fullScreen)
    {
        if (_sampler.Paused)
        {
            return;
        }

        long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        switch (_session.Update(now, fullScreen, Latest(Layout.GpuLoad)))
        {
            case SessionTransition.Started:
                _sessionAcc.Reset();
                _sessionProcess = NativeMethods.ForegroundProcessName();
                long start = _session.StartedAt;
                string? process = _sessionProcess;
                _storage.Post(db => _sessionId = SessionStore.Begin(db, start, process));
                break;
            case SessionTransition.Ended:
                EndSession(_session.StartedAt, _session.EndedAt);
                return;
        }

        // Keep the idle values of the 3 minutes waiting for the end out of the summary.
        if (_session.Active && _session.Playing)
        {
            _sessionAcc.Add(Latest(Layout.CpuTemp), Latest(Layout.CpuLoad), Latest(Layout.GpuTemp), Latest(Layout.GpuLoad));
        }
    }

    private void EndSession(long start, long end)
    {
        var summary = _sessionAcc.Build(start, end, _sessionProcess, 0);
        _storage.Post(db =>
        {
            if (_sessionId < 0)
            {
                return;
            }

            int throttles = EventQuery.Count(db.Connection, HealthKind.Throttling, start, end);
            SessionStore.End(db, _sessionId, summary with { Throttles = throttles });
            _sessionId = -1;
        });
    }

    private string? Key(int index) => (uint)index < (uint)_sampler.Sensors.Count ? _sampler.Sensors[index].Id : null;

    private float Latest(int index) => index < 0 ? float.NaN : Ring.Latest(index).Value;

    private ContextMenu BuildMenu(Application app)
    {
        var menu = new ContextMenu();

        var open = new MenuItem { Header = "Paneli aç", FontWeight = FontWeights.SemiBold };
        open.Click += (_, _) => OpenPanel();
        menu.Items.Add(open);

        var taskMgr = new MenuItem { Header = "Görev Yöneticisi" };
        taskMgr.Click += (_, _) => NativeMethods.OpenTaskManager();
        menu.Items.Add(taskMgr);

        _updateItem = new MenuItem { Header = "Güncelle", FontWeight = FontWeights.SemiBold, Visibility = Visibility.Collapsed };
        _updateItem.Click += (_, _) => InstallUpdate();
        menu.Items.Add(_updateItem);

        _pauseItem = new MenuItem { Header = "Duraklat" };
        _pauseItem.Click += (_, _) => TogglePause();
        menu.Items.Add(_pauseItem);

        var copy = new MenuItem { Header = "Tanı verisini kopyala", Icon = Icons.Create(Icons.Copy, System.Windows.Media.Brushes.Gray, 14) };
        copy.Click += (_, _) => CopyDiagnostics(ok =>
        {
            if (_panel is not null)
            {
                _panel.ShowCopyResult(ok);
            }
            else
            {
                _icon?.ShowNotification(
                    ok ? "Tanı verisi kopyalandı" : "Kopyalanamadı",
                    ok ? "Son 10 dakikanın özeti panoda. İstediğin yere yapıştırabilirsin." : "Pano şu an başka bir uygulamada kilitli olabilir; tekrar dene.",
                    ok ? NotificationIcon.None : NotificationIcon.Warning);
            }
        });
        menu.Items.Add(copy);

        var selfTest = new MenuItem { Header = "Kendini test et (~" + (SelfTestRunner.DefaultClosedMinutes + 3) + " dk)" };
        selfTest.Click += (_, _) => StartSelfTest(SelfTestRunner.DefaultClosedMinutes);
        menu.Items.Add(selfTest);
        menu.Items.Add(new Separator());

        var metrics = new MenuItem { Header = "Simgede göster" };
        foreach (var metric in (IconMetric[])[IconMetric.GpuTemp, IconMetric.CpuTemp, IconMetric.GpuLoad, IconMetric.CpuLoad])
        {
            var item = new MenuItem { Header = TrayIndicator.MetricLabel(metric), IsCheckable = true, Tag = metric };
            item.Click += (_, _) => SelectMetric(metric);
            _metricItems.Add(item);
            metrics.Items.Add(item);
        }

        menu.Items.Add(metrics);

        _autostartItem = new MenuItem { Header = "Windows ile başlat", IsCheckable = true };
        _autostartItem.Click += (_, _) => ToggleAutostart(app);
        menu.Items.Add(_autostartItem);
        menu.Items.Add(new Separator());

        var exit = new MenuItem { Header = "Çıkış" };
        exit.Click += (_, _) => Shutdown(app);
        menu.Items.Add(exit);

        menu.Opened += (_, _) =>
        {
            _pauseItem.Header = Paused ? "Devam et" : "Duraklat";
            if (_updateItem is not null)
            {
                if (AvailableUpdate is { } upd)
                {
                    _updateItem.Header = UpdateBusy ? (UpdateStatus ?? "Güncelleniyor…") : "Güncelle (" + upd.Tag + ")";
                    _updateItem.IsEnabled = !UpdateBusy;
                    _updateItem.Visibility = Visibility.Visible;
                }
                else
                {
                    _updateItem.Visibility = Visibility.Collapsed;
                }
            }

            foreach (var item in _metricItems)
            {
                item.IsChecked = item.Tag is IconMetric m && m == _settings.IconMetric;
            }
        };
        return menu;
    }

    private void SelectMetric(IconMetric metric)
    {
        SaveSettings(_settings with { IconMetric = metric });
        UpdateIcon();
    }

    private void ToggleAutostart(Application app)
    {
        if (_autostartItem is null)
        {
            return;
        }

        // IsCheckable: the click already flipped the check mark; that is the requested state. We find out the result in the background and fix it.
        bool want = _autostartItem.IsChecked;
        _autostartItem.IsEnabled = false;
        ThreadPool.QueueUserWorkItem(_ =>
        {
            AutostartResult result;
            try
            {
                result = Autostart.SetEnabled(want);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or System.ComponentModel.Win32Exception)
            {
                result = AutostartResult.Failed;
            }

            bool enabled = SafeIsAutostartEnabled();
            app.Dispatcher.BeginInvoke(() =>
            {
                _autostartItem.IsChecked = enabled;
                _autostartItem.IsEnabled = true;
                string? message = result switch
                {
                    AutostartResult.NotInstalled => "Güvenlik için yalnızca Program Files altına kurulmuş Vigilo Windows ile başlatılabilir. Kurulum paketiyle (Vigilo-…-kurulum.exe) kurup oradan açın.",
                    AutostartResult.Failed => "Ayar değiştirilemedi.",
                    _ => null,
                };
                if (message is not null)
                {
                    _icon?.ShowNotification("Windows ile başlat", message, NotificationIcon.Warning);
                }
            });
        });
    }

    private static bool SafeIsAutostartEnabled()
    {
        try
        {
            return Autostart.IsEnabled();
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            return false;
        }
    }

    private void SaveSettings(AppSettings settings)
    {
        _settings = settings;
        try
        {
            settings.Save(_settingsPath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Even if the setting cannot be saved, it stays in effect for this session.
        }
    }

    private void Shutdown(Application app)
    {
        _timer?.Stop();
        _healthTimer?.Stop();
        _updateTimer?.Stop();
        _prewarmPanel?.CloseOnce();
        _panel?.CloseOnce();
        if (_session.Active)
        {
            // Clean shutdown during a session: it is closed with the summary up to the moment the game was last seen (Stop runs pending work).
            EndSession(_session.StartedAt, _session.LastActive);
        }

        _sampler.Stop();
        _storage.Stop();
        _icon?.Dispose();
        _icon = null;
        app.Shutdown();
    }

    private static void WriteCrashLog(Exception? ex)
    {
        try
        {
            string dir = Path.GetDirectoryName(AppSettings.DefaultPath)!;
            Directory.CreateDirectory(dir);
            File.AppendAllText(Path.Combine(dir, "error.log"), DateTime.Now.ToString("O", System.Globalization.CultureInfo.InvariantCulture) + " " + ex + Environment.NewLine);
        }
        catch (Exception logEx) when (logEx is IOException or UnauthorizedAccessException)
        {
            // Nothing to do if the log cannot be written.
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _sampler.Dispose();
        _storage.Dispose();
        _icon?.Dispose();
        _renderer.Dispose();
        _selfTest?.Dispose();
        _db.Dispose();
    }
}
