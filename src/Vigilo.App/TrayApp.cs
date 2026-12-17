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
/// Varsayılan çalışma kipi: tepsi simgesi, sağ tık menüsü ve açılır panel.
/// Panel kapalıyken UI tarafında yalnızca simge zamanlayıcısı çalışır (2 sn, tam ekran uygulamada 10 sn)
/// ve simge yalnızca gösterilen değer değişince yeniden çizilir.
/// </summary>
internal sealed class TrayApp : IPanelHost, ISelfTestHost, IDisposable
{
    private const int MaxTooltip = 127;
    private const string MutexName = @"Local\Vigilo.SingleInstance";
    private static readonly TimeSpan SampleTick = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan IconTick = SampleTick;
    private static readonly TimeSpan IconTickFullScreen = TimeSpan.FromSeconds(10);

    // Simgeye tıklamak önce paneli kapatır (Deactivated), sonra tık gelir; bu sürede gelen tık paneli yeniden açmaz.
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
    private readonly List<MenuItem> _metricItems = [];
    private bool _disposed;
    private SelfTestRunner? _selfTest;
    private bool _panelEverOpened;
    private FlyoutWindow? _prewarmPanel;
    private DispatcherTimer? _healthTimer;
    private HealthSensors _healthSensors = HealthSensors.None;
    private readonly HealthJob _health = new([new RamPressureRule(), new IdleLoadRule(), new TempDriftRule(), new GpuThrottleRule(), new DiskHealthRule()]);

    // Yavaş kademe: NVMe sağlık sayfası 10 dk'da bir, Windows'un depolama sürücüsünden (LHM'siz) okunur.
    private readonly DiskHealthReader _disks = new(NvmeHealthReader.Read);
    private bool _panelPrewarmed;

    // Oyun oturumu: algılama ve biriktirme UI zamanlayıcısında (simge turu), kayıt StorageWorker'da.
    private readonly GameSessionDetector _session = new();
    private readonly SessionAccumulator _sessionAcc = new();
    private string? _sessionProcess;
    private long _sessionId = -1; // yalnızca kayıt iş parçacığı okur/yazar
    private bool _exitAfterSelfTest;
    private long _maxUiTickTicks;
    private long _maxUiTickCycles;
    private double _cyclesPerMs;
    private string? _testStatus;
    private Dispatcher? _dispatcher;

    /// <summary>Tanı deneyi (--no-nvml): bkz. LhmOptions.DisableNvml.</summary>
    private static bool s_noNvml;

    private TrayApp()
    {
        _settings = AppSettings.Load(_settingsPath);
        _db = VigiloDatabase.Open(VigiloDatabase.DefaultPath);
        Ring = RingBuffer.ForWindow(TimeSpan.FromMinutes(10), SampleTick);
        _writer = new BatchWriter(_db);
        _storage = new StorageWorker(_writer, _db, TimeProvider.System);
        // NVIDIA kartları doğrudan NVML ile (LHM'nin NVIDIA okuması tepe CPU bütçesini aşıyor); NVML yoksa LHM okur.
        // NvmlSource LHM'den önce açılmalı: LHM açılırken onun durumuna bakar.
        var nvml = new NvmlSource();
        _lhm = new LhmSource(LhmOptions.FastTier with
        {
            DisableNvml = s_noNvml,
            SkipNvidiaGpu = () => !s_noNvml && nvml.Status == SourceStatus.Full,
        }, Autostart.IsElevated);
        SourceRegistration[] sources = s_noNvml // tanı deneyi: eski LHM yolu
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

    public bool FullAccess => _lhm.Status == SourceStatus.Full;

    public string AccessShort => FullAccess ? "PawnIO etkin" : "Sınırlı mod";

    /// <summary>Tanı metnindeki "Sensör erişimi" satırı.</summary>
    private string AccessLong => DiagnosticReport.AccessText(_lhm.Status, _lhm.StatusDetail)
        + (s_noNvml ? " (tanı deneyi: NVIDIA NVML kapalı, GPU gücü okunmuyor)" : "");

    /// <param name="selfTestMinutes">Verilirse uygulama açıldıktan 30 sn sonra öz test başlar (--selftest).</param>
    public static int Run(int? selfTestMinutes = null, bool cpuOnly = false, bool noNvml = false)
    {
        s_noNvml = noNvml;
        using var mutex = new Mutex(initiallyOwned: false, MutexName);
        if (!TryAcquire(mutex, selfTestMinutes is not null))
        {
            // Zaten çalışıyor: ikinci kopya sessizce çıkar.
            return 0;
        }

        // UI dışı iş parçacıklarındaki beklenmeyen hatalar da günlüğe düşsün (süreç yine kapanır).
        AppDomain.CurrentDomain.UnhandledException += (_, e) => WriteCrashLog(e.ExceptionObject as Exception);

        ProcessTuning.ApplyBackgroundMode();

        // Panel 360 px'lik basit bir yüzey: GPU (Direct3D) yerine yazılımla çizilir. Böylece grafik sürücüsünün
        // DLL'leri ve D3D cihazı hiç yüklenmez (RAM, ilk açılış süresi ve "GPU %0" hedefi için).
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
                // Bekçiye UI'nin canlı olduğunu bildir (UI donarsa bekçi bunu yazar).
                var ping = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(5) };
                ping.Tick += (_, _) => SelfTestWatchdog.PingFromUi();
                ping.Start();

                // Açılış maliyeti ölçüme karışmasın.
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
    /// Tek kopya kilidi. Öz testte önceki bir Vigilo (ör. eski bir testten kalan, tepsiye gizlenmiş kopya)
    /// kilidi tutuyorsa onu kapatır; aksi halde yeni kopya sessizce çıkar.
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
            // Önceki kopya kilidi bırakmadan kapandı; kilit artık bizde.
            return true;
        }
    }

    private void Start(Application app)
    {
        // Sıra önemli: storage önce, sampler sonra; kapanışta tersi.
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
        // İlk değerlendirme açılıştan 15 sn sonra: sağlık kodunun tek seferlik derleme maliyeti (kısa testte ölçüldü:
        // ~480 ms CPU, neredeyse tamamı JIT) oyun sırasına değil açılış ısınmasına düşsün. Sonrası 10 dk'da bir
        // (sonraki turlar derlenmiş kodla çalışır).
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

        // Görev Zamanlayıcı sorgusu ~100 ms sürebilir; menü açılmadan arka planda öğrenilir.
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
    /// İlk açılış soğukken ~470 ms sürüyordu (JIT, yazı tipi, çizim altyapısı). Başlangıçtan biraz sonra panel
    /// ekran dışında bir kez çizilip kapatılır; kullanıcının ilk tıklaması da ısınmış açılış olur.
    /// Öz testte de aynı yol çalışır (30 sn ısınma bitmeden), böylece ölçüm gerçek kullanımı yansıtır.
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

    /// <summary>Ekran dışındaki pencere herhangi bir nedenle çizilmezse en geç bu sürede kapatılır.</summary>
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
#pragma warning disable CA1031 // Isıtma başarısız olursa ilk açılış yalnızca biraz yavaş olur.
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
                // Panel nesneleri bir sonraki GC'de toplanır. Çalışma kümesi bilerek kırpılmıyor: ölçümü
                // yapay olarak düşürür. Panel kapandıktan sonraki bellek PC'de PerfProbe ile ölçülecek.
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
            // Panel açılamazsa süreç ön plan kipinde kalmasın (panel kapalı CPU bütçesi).
            _panel = null;
            ProcessTuning.SetBackgroundMode(true);
            try
            {
                panel?.CloseOnce();
            }
#pragma warning disable CA1031 // Asıl hata aşağıda yeniden fırlatılıyor.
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
            // Döngüleri milisaniyeye çevirmek için; ölçüm başlamadan önce bir kez (~50 ms).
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

    /// <summary>Kaynak başına Poll süreleri ve LHM'de donanım başına Update süreleri.</summary>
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
    /// 10 dakikada bir: kullanıcının boşta olup olmadığı ve tam ekran durumu burada (UI) alınır; seriler, kurallar ve
    /// veritabanı kayıt iş parçacığında çalışır. Gösterilecek uyarılar UI'a geri gelir.
    /// </summary>
    private void EvaluateHealth()
    {
        if (_disposed || _sampler.Paused || _dispatcher is null)
        {
            return;
        }

        // Gamepad girdisi GetLastInputInfo'ya yansımaz: son değerlendirmeden beri kumanda kullanıldıysa boşta sayılmaz.
        double idle = NativeMethods.GamepadUsedSinceLastCheck() ? 0 : NativeMethods.UserIdleSeconds();
        bool fullScreen = NativeMethods.IsFullScreenAppRunning();
        var settings = _settings.Notifications;
        var sensors = _healthSensors;
        var dispatcher = _dispatcher;
        _storage.Post(db =>
        {
            var input = HealthInput.From(Ring, sensors, DateTimeOffset.UtcNow.ToUnixTimeSeconds(), idle, fullScreen)
                with { Disks = _disks.Read() };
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
            return; // Değişiklik yok: ne simge ne ipucu yeniden üretilir.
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
            _icon.ToolTipText = tip.Length <= MaxTooltip ? tip : tip[..MaxTooltip]; // kabuk sınırı 127 karakter
            _shown = (indicator, Paused);
        }
        catch (Exception ex) when (ex is System.Runtime.InteropServices.ExternalException or ArgumentException)
        {
            // Geçici GDI+/kabuk hatası: bu tik atlanır, sonraki tikte yeniden denenir.
        }
    }

    /// <summary>
    /// Simge turunda (2 sn, tam ekranda 10 sn) çağrılır. Başlangıç ve bitiş veritabanına kayıt iş parçacığında yazılır;
    /// oturumdaki performans düşüşleri, 10 dk'lık sağlık turlarının yazdığı olaylardan sayılır.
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

        // Bitişi bekleyen 3 dk'nın boşta değerleri özete girmesin.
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

        // IsCheckable: tıklama işareti zaten çevirdi; istenen durum budur. Sonucu arka planda öğrenip düzeltiriz.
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
            // Ayar kaydedilemese de bu oturumda geçerli kalır.
        }
    }

    private void Shutdown(Application app)
    {
        _timer?.Stop();
        _healthTimer?.Stop();
        _prewarmPanel?.CloseOnce();
        _panel?.CloseOnce();
        if (_session.Active)
        {
            // Oturum sürerken düzgün kapanış: oyunun son görüldüğü ana kadarki özetle kapatılır (Stop bekleyen işleri çalıştırır).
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
            // Günlük yazılamıyorsa yapılacak bir şey yok.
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
