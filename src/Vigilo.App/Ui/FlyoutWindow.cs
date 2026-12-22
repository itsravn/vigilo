using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using Vigilo.Core.Dashboard;
using Vigilo.Core.Sampling;
using Vigilo.Core.SelfTest;

namespace Vigilo.App.Ui;

/// <summary>
/// The panel that opens above the tray icon (approved design: 360 px, 2×3 cards, last 10 min charts).
/// Built in code instead of XAML; recreated on every open and fully released on close,
/// so no UI tree stays in memory while the panel is closed. The refresh timer runs only while it is open.
/// </summary>
internal sealed class FlyoutWindow : Window
{
    private const double PanelWidth = 360;
    private const double ScreenMargin = 12;
    private static readonly TimeSpan Refresh = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan CopiedFor = TimeSpan.FromSeconds(2);

    private readonly IPanelHost _host;
    private readonly Theme _theme;
    private readonly Stopwatch _openClock;
    private readonly DispatcherTimer _timer;
    private readonly DispatcherTimer _copiedTimer;
    private readonly CardView[] _cards = new CardView[6];
    private readonly long[] _historyTimes;
    private readonly float[] _historyValues;

    private readonly Ellipse _statusDot = new() { Width = 7, Height = 7, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _statusText = new();
    private readonly ContentControl _windowLabel = new() { VerticalAlignment = VerticalAlignment.Center };
    private readonly Button _copyButton;
    private readonly Button _pauseButton;
    private readonly Button _historyButton;
    private readonly Button _settingsButton;
    private readonly Border _updateBanner;
    private readonly TextBlock _updateBannerText = new() { FontSize = 11, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly Button _updateBannerButton;
    private HistoryView? _history;
    private SettingsView? _settings;
    private ScrollViewer? _settingsHost;
    private CardDetailView? _detail;
    private UIElement? _live;
    private StackPanel? _root;
    private readonly TextBlock _selfUsage = new();
    private readonly TextBlock _accessText = new();

    private TimeSpan _lastCpu;
    private long _lastCpuStamp;
    private readonly FrameworkElement _pauseIcon;
    private readonly FrameworkElement _playIcon;
    private bool? _shownPaused;
    private bool _copying;
    private bool _closing;
    private readonly bool _prewarm;

    /// <param name="closeOnDeactivate">False in the self-test: the panel does not close on focus loss, the test closes it.</param>
    /// <param name="rendered">Called with the open time (ms) when the first frame is drawn.</param>
    /// <param name="prewarm">
    /// Warm-up: the window is drawn once off-screen without being activated. Code is compiled and fonts and the
    /// rendering stack are loaded, so the user's first click is not a cold open.
    /// </param>
    public FlyoutWindow(IPanelHost host, Theme theme, Stopwatch openClock, bool closeOnDeactivate = true, Action<PanelOpenPhases>? rendered = null, bool prewarm = false)
    {
        _prewarm = prewarm;
        _host = host;
        _theme = theme;
        _openClock = openClock;
        _historyTimes = new long[host.Ring.Capacity];
        _historyValues = new float[host.Ring.Capacity];

        Title = "Vigilo";
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        Topmost = !prewarm;
        ShowActivated = !prewarm;
        Width = PanelWidth;
        SizeToContent = SizeToContent.Height;
        WindowStartupLocation = WindowStartupLocation.Manual;
        Background = theme.Panel;
        BorderBrush = theme.Stroke;
        BorderThickness = new Thickness(1);
        FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI");
        Foreground = theme.Text;
        UseLayoutRounding = true;
        SnapsToDevicePixels = true;

        _copyButton = IconButton(Icons.Copy, "Tanı verisini kopyala");
        _copyButton.Click += (_, _) => Copy();
        _pauseIcon = Icons.Create(Icons.Pause, theme.Text, 16);
        _playIcon = Icons.Create(Icons.Play, theme.Text, 16);
        _pauseButton = IconButton(Icons.Pause, "Duraklat");
        _pauseButton.Click += (_, _) =>
        {
            _host.TogglePause();
            UpdateHeader();
        };

        _historyButton = IconButton(Icons.History, "Geçmiş");
        _historyButton.Click += (_, _) => ShowView(_view == PanelView.History ? PanelView.Live : PanelView.History);
        _settingsButton = IconButton(Icons.Gear, "Ayarlar");
        _settingsButton.Click += (_, _) => ShowView(_view == PanelView.Settings ? PanelView.Live : PanelView.Settings);

        (_updateBanner, _updateBannerButton) = BuildUpdateBanner();
        _host.UpdateStateChanged += OnUpdateStateChanged;

        Content = BuildContent();
        RefreshUpdateBanner();
        SizeChanged += (_, e) =>
        {
            // The height changes when switching to the history view; keep the panel above the tray.
            if (!_prewarm && e.HeightChanged && IsLoaded)
            {
                PlaceAboveTray(e.NewSize.Height);
            }
        };

        _timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = Refresh };
        _timer.Tick += (_, _) => UpdateAll();
        _copiedTimer = new DispatcherTimer(DispatcherPriority.Background) { Interval = CopiedFor };
        _copiedTimer.Tick += (_, _) =>
        {
            _copiedTimer.Stop();
            ResetCopyLabel();
        };

        _lastCpu = Environment.CpuUsage.TotalTime;
        _lastCpuStamp = Stopwatch.GetTimestamp();
        UpdateAll();

        SourceInitialized += (_, _) => RoundCorners();
        double builtMs = openClock.Elapsed.TotalMilliseconds;
        double loadedMs = double.NaN;
        Loaded += (_, _) =>
        {
            loadedMs = _openClock.Elapsed.TotalMilliseconds;
            if (_prewarm)
            {
                return;
            }

            // The height measured before Show can shift a few pixels as fonts load; correct it with the real size.
            PlaceAboveTray(ActualHeight);
            Activate();
        };
        ContentRendered += (_, _) =>
        {
            double ms = _openClock.Elapsed.TotalMilliseconds;
            _accessText.ToolTip = "Panel açılış süresi: " + Math.Round(ms).ToString(System.Globalization.CultureInfo.InvariantCulture) + " ms";
            rendered?.Invoke(new PanelOpenPhases(builtMs, loadedMs, ms));
        };
        if (closeOnDeactivate)
        {
            Deactivated += (_, _) => CloseOnce();
        }

        KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape)
            {
                CloseOnce();
            }
            else if (e.Key == Key.Back && _view == PanelView.Detail)
            {
                ShowView(PanelView.Live);
            }
        };
    }

    /// <summary>Esc and focus loss can arrive back to back; a second Close on a closing window throws.</summary>
    public void CloseOnce()
    {
        if (!_closing)
        {
            _closing = true;
            Close();
        }
    }

    /// <summary>Set on every close, Alt+F4 included; a Deactivated arriving while closing does not call Close again.</summary>
    protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
    {
        _closing = true;
        base.OnClosing(e);
    }

    protected override void OnContentRendered(EventArgs e)
    {
        // The timer is started before the event: if the ContentRendered handler closes the window (warm-up),
        // OnClosed stops it. The warm-up window is never refreshed anyway.
        if (!_prewarm && !_closing)
        {
            _timer.Start();
        }

        base.OnContentRendered(e);
    }

    protected override void OnClosed(EventArgs e)
    {
        _timer.Stop();
        _copiedTimer.Stop();
        _host.UpdateStateChanged -= OnUpdateStateChanged;
        _settings?.Detach();
        _detail?.Detach();
        base.OnClosed(e);
    }

    /// <summary>Shows the copy result in the header for 2 s ("Kopyalandı" or "Kopyalanamadı").</summary>
    public void ShowCopyResult(bool ok)
    {
        if (_closing)
        {
            return;
        }

        _windowLabel.Content = ok ? CopiedLabel() : Label("Kopyalanamadı", _theme.Warm, 11);
        _copyButton.Background = ok ? _theme.CopyActive : Brushes.Transparent;
        _copiedTimer.Stop();
        _copiedTimer.Start();
    }

    private void ResetCopyLabel()
    {
        _windowLabel.Content = Label("Son 10 dk", _theme.Sub, 11);
        _copyButton.Background = Brushes.Transparent;
    }

    /// <summary>Measures the content before showing the window and places it bottom right (no jump on the first frame).</summary>
    public void PlaceBeforeShow()
    {
        var content = (FrameworkElement)Content;
        content.Measure(new Size(PanelWidth - 2, double.PositiveInfinity));
        if (_prewarm)
        {
            // Not visible on any screen (the position Windows uses for minimized windows).
            Left = OffscreenPosition;
            Top = OffscreenPosition;
            return;
        }

        PlaceAboveTray(content.DesiredSize.Height + 2);
    }

    private const double OffscreenPosition = -32000;

    private StackPanel BuildContent()
    {
        var root = new StackPanel { Margin = new Thickness(12) };

        // Header
        var header = new DockPanel { LastChildFill = false, Margin = new Thickness(0, 0, 0, 10) };
        var brand = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        brand.Children.Add(Icons.Create(Icons.Logo, _theme.Accent, 16));
        brand.Children.Add(new TextBlock { Text = "Vigilo", FontSize = 14, FontWeight = FontWeights.SemiBold, Margin = new Thickness(6, 0, 10, 0), VerticalAlignment = VerticalAlignment.Center });
        _statusText.FontSize = 11;
        _statusText.Foreground = _theme.Sub;
        _statusText.Margin = new Thickness(5, 0, 0, 0);
        _statusText.VerticalAlignment = VerticalAlignment.Center;
        brand.Children.Add(_statusDot);
        brand.Children.Add(_statusText);
        DockPanel.SetDock(brand, Dock.Left);
        header.Children.Add(brand);

        var actions = new StackPanel { Orientation = Orientation.Horizontal };
        _windowLabel.Margin = new Thickness(0, 0, 6, 0);
        actions.Children.Add(_windowLabel);
        actions.Children.Add(_historyButton);
        actions.Children.Add(_settingsButton);
        actions.Children.Add(_copyButton);
        actions.Children.Add(_pauseButton);
        DockPanel.SetDock(actions, Dock.Right);
        header.Children.Add(actions);
        root.Children.Add(header);
        root.Children.Add(_updateBanner);
        ResetCopyLabel();

        // Cards: 2 columns × 3 rows
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        for (int r = 0; r < 3; r++)
        {
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        }

        for (int i = 0; i < _cards.Length; i++)
        {
            var kind = (CardKind)i;
            var card = new CardView(_theme, () => OpenDetail(kind));
            _cards[i] = card;
            int col = i % 2, row = i / 2;
            card.Root.Margin = new Thickness(col == 0 ? 0 : 4, row == 0 ? 0 : 4, col == 0 ? 4 : 0, row == 2 ? 0 : 4);
            Grid.SetColumn(card.Root, col);
            Grid.SetRow(card.Root, row);
            grid.Children.Add(card.Root);
        }

        var live = new StackPanel();
        live.Children.Add(grid);

        // Alt bilgi
        var footer = new DockPanel { Margin = new Thickness(2, 10, 2, 0) };
        _selfUsage.FontSize = 11;
        _selfUsage.Foreground = _theme.Sub;
        DockPanel.SetDock(_selfUsage, Dock.Left);
        var access = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        access.Children.Add(Icons.Create(Icons.Shield, _host.FullAccess ? _theme.Ok : _theme.Warm, 13));
        _accessText.Text = _host.AccessShort;
        _accessText.FontSize = 11;
        _accessText.Foreground = _theme.Sub;
        _accessText.Margin = new Thickness(4, 0, 0, 0);
        access.Children.Add(_accessText);
        footer.Children.Add(_selfUsage);
        footer.Children.Add(access);
        live.Children.Add(footer);
        _live = live;
        root.Children.Add(live);
        _root = root;
        return root;
    }

    private enum PanelView
    {
        Live,
        History,
        Settings,
        Detail,
    }

    private PanelView _view = PanelView.Live;

    private void OpenDetail(CardKind kind)
    {
        if (_root is null)
        {
            return;
        }

        if (_detail is null)
        {
            _detail = new CardDetailView(_host, _theme, () => ShowView(PanelView.Live));
            _root.Children.Add(_detail);
        }

        ShowView(PanelView.Detail);
        _detail.Open(kind);
    }

    /// <summary>Switches between live cards, Detail, History and Settings. Live refresh runs in Live and Detail views.</summary>
    private void ShowView(PanelView view)
    {
        if (_root is null || _live is null)
        {
            return;
        }

        if (_view == PanelView.Detail && view != PanelView.Detail)
        {
            _detail?.Detach();
        }

        _view = view;
        if (view == PanelView.History && _history is null)
        {
            _history = new HistoryView(_theme, _host.DatabasePath, _host.HistoryKeys, () => _host.LatestDisks);
            _root.Children.Add(_history);
        }

        if (view == PanelView.Settings && _settings is null)
        {
            _settings = new SettingsView(_host, _theme);
            _settingsHost = new ScrollViewer
            {
                Content = _settings,
                MaxHeight = 460,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            };
            _root.Children.Add(_settingsHost);
        }

        _live.Visibility = view == PanelView.Live ? Visibility.Visible : Visibility.Collapsed;
        if (_history is not null)
        {
            _history.Visibility = view == PanelView.History ? Visibility.Visible : Visibility.Collapsed;
        }

        if (_settingsHost is not null)
        {
            _settingsHost.Visibility = view == PanelView.Settings ? Visibility.Visible : Visibility.Collapsed;
        }

        if (_detail is not null)
        {
            _detail.Visibility = view == PanelView.Detail ? Visibility.Visible : Visibility.Collapsed;
        }

        _historyButton.Background = view == PanelView.History ? _theme.CopyActive : Brushes.Transparent;
        _historyButton.ToolTip = view == PanelView.History ? "Canlı görünüme dön" : "Geçmiş";
        _settingsButton.Background = view == PanelView.Settings ? _theme.CopyActive : Brushes.Transparent;
        _settingsButton.ToolTip = view == PanelView.Settings ? "Canlı görünüme dön" : "Ayarlar";

        switch (view)
        {
            case PanelView.Live:
                UpdateAll();
                _timer.Start();
                break;
            case PanelView.Detail:
                _timer.Start();
                break;
            case PanelView.History:
                _timer.Stop();
                _history!.Reload();
                break;
            default:
                _timer.Stop();
                _settings!.Load();
                break;
        }
    }

    /// <summary>Longest panel refresh time (Stopwatch ticks; self-test diagnostics). UI thread only.</summary>
    public static long MaxRefreshTicks { get; set; }

    private void UpdateAll()
    {
        long started = Stopwatch.GetTimestamp();
        if (_view == PanelView.Detail && _detail is not null)
        {
            UpdateHeader();
            _detail.Refresh();
        }
        else
        {
            UpdateAllCore();
        }

        MaxRefreshTicks = Math.Max(MaxRefreshTicks, Stopwatch.GetTimestamp() - started);
    }

    private void UpdateAllCore()
    {
        UpdateHeader();
        var cards = DashboardCards.Build(_host.Layout, _host.Ring);
        for (int i = 0; i < _cards.Length && i < cards.Count; i++)
        {
            var card = cards[i];
            int n = card.Series < 0 ? 0 : _host.Ring.CopyHistory(card.Series, _historyTimes, _historyValues);
            _cards[i].Update(card, _historyValues.AsSpan(0, n));
        }

        UpdateSelfUsage();
    }

    private void UpdateHeader()
    {
        bool paused = _host.Paused;
        if (_shownPaused == paused)
        {
            return;
        }

        _shownPaused = paused;
        _statusDot.Fill = paused ? _theme.Sub : _theme.Live;
        _statusText.Text = paused ? "Duraklatıldı" : "Canlı";
        _pauseButton.Content = paused ? _playIcon : _pauseIcon;
        _pauseButton.ToolTip = paused ? "Devam et" : "Duraklat";
    }

    private void UpdateSelfUsage()
    {
        // Vigilo's own load: process CPU time delta / elapsed time / core count.
        var cpu = Environment.CpuUsage.TotalTime;
        long stamp = Stopwatch.GetTimestamp();
        double elapsedMs = Stopwatch.GetElapsedTime(_lastCpuStamp, stamp).TotalMilliseconds;
        double percent = elapsedMs <= 0 ? 0 : (cpu - _lastCpu).TotalMilliseconds / elapsedMs / Environment.ProcessorCount * 100.0;
        _lastCpu = cpu;
        _lastCpuStamp = stamp;
        double ramMb = NativeMethods.PrivateWorkingSetMb();
        if (double.IsNaN(ramMb))
        {
            ramMb = Environment.WorkingSet / 1024.0 / 1024.0;
        }

        _selfUsage.Text = "Vigilo: CPU " + TrFormat.Percent(percent, 1) + " · RAM " + TrFormat.Number(ramMb, 0) + " MB";
    }

    private void OnUpdateStateChanged()
    {
        if (!_closing)
        {
            RefreshUpdateBanner();
        }
    }

    private void RefreshUpdateBanner()
    {
        if (_host.AvailableUpdate is not { } info)
        {
            _updateBanner.Visibility = Visibility.Collapsed;
            return;
        }

        _updateBanner.Visibility = Visibility.Visible;
        _updateBannerText.Text = _host.UpdateBusy
            ? (_host.UpdateStatus ?? "Güncelleniyor…")
            : "Güncelleme mevcut: " + info.Tag;
        _updateBannerButton.IsEnabled = !_host.UpdateBusy;
        _updateBannerButton.Content = _host.UpdateBusy ? "Bekle…" : "Güncelle";
    }

    private (Border Banner, Button Action) BuildUpdateBanner()
    {
        _updateBannerText.Foreground = _theme.Text;
        var button = SettingsView.CreateThemedButton("Güncelle", _theme, accent: true);
        button.Padding = new Thickness(10, 3, 10, 3);
        button.FontSize = 11;
        button.Click += (_, _) => _host.InstallUpdate();
        DockPanel.SetDock(button, Dock.Right);

        var dock = new DockPanel { LastChildFill = true };
        dock.Children.Add(button);
        dock.Children.Add(_updateBannerText);

        var banner = new Border
        {
            Background = _theme.CopyActive,
            BorderBrush = _theme.Accent,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(8, 5, 6, 5),
            Margin = new Thickness(0, 0, 0, 8),
            Visibility = Visibility.Collapsed,
            Child = dock,
        };
        return (banner, button);
    }

    private void Copy()
    {
        if (_copying)
        {
            return;
        }

        _copying = true;
        _host.CopyDiagnostics(ok =>
        {
            _copying = false;
            ShowCopyResult(ok);
        });
    }

    private StackPanel CopiedLabel()
    {
        var panel = new StackPanel { Orientation = Orientation.Horizontal };
        panel.Children.Add(Icons.Create(Icons.Check, _theme.Ok, 13));
        var text = Label("Kopyalandı", _theme.Ok, 11);
        text.Margin = new Thickness(4, 0, 0, 0);
        panel.Children.Add(text);
        return panel;
    }

    private static TextBlock Label(string text, Brush brush, double size) =>
        new() { Text = text, Foreground = brush, FontSize = size, VerticalAlignment = VerticalAlignment.Center };

    private Button IconButton(string icon, string tooltip)
    {
        var template = new ControlTemplate(typeof(Button));
        var border = new FrameworkElementFactory(typeof(Border));
        border.SetValue(Border.CornerRadiusProperty, new CornerRadius(6));
        border.SetBinding(Border.BackgroundProperty, new System.Windows.Data.Binding(nameof(Background)) { RelativeSource = System.Windows.Data.RelativeSource.TemplatedParent });
        var presenter = new FrameworkElementFactory(typeof(ContentPresenter));
        presenter.SetValue(HorizontalAlignmentProperty, HorizontalAlignment.Center);
        presenter.SetValue(VerticalAlignmentProperty, VerticalAlignment.Center);
        border.AppendChild(presenter);
        template.VisualTree = border;

        var button = new Button
        {
            Width = 32,
            Height = 32,
            Margin = new Thickness(2, 0, 0, 0),
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            Cursor = Cursors.Hand,
            ToolTip = tooltip,
            Template = template,
            Content = Icons.Create(icon, _theme.Text, 16),
            Focusable = false,
        };
        button.MouseEnter += (_, _) =>
        {
            if (!ReferenceEquals(button.Background, _theme.CopyActive))
            {
                button.Background = _theme.Card;
            }
        };
        button.MouseLeave += (_, _) =>
        {
            if (!ReferenceEquals(button.Background, _theme.CopyActive))
            {
                button.Background = Brushes.Transparent;
            }
        };
        return button;
    }

    /// <summary>
    /// Placed at the bottom right of the primary monitor's work area, above the tray. MVP assumption: the taskbar is on
    /// the primary monitor, at the bottom. Top/side taskbars and multiple monitors come later.
    /// </summary>
    private void PlaceAboveTray(double height)
    {
        var area = SystemParameters.WorkArea;
        Left = area.Right - PanelWidth - ScreenMargin;
        Top = area.Bottom - height - ScreenMargin;
    }

    /// <summary>Rounded corners on Windows 11; silently ignored on Windows 10.</summary>
    private void RoundCorners()
    {
        nint hwnd = new WindowInteropHelper(this).Handle;
        int preference = NativeMethods.DwmwcpRound;
        _ = NativeMethods.DwmSetWindowAttribute(hwnd, NativeMethods.DwmwaWindowCornerPreference, ref preference, sizeof(int));
    }

    /// <summary>The visual elements of one card. Text is assigned only when it changes.</summary>
    private sealed class CardView
    {
        private readonly Theme _theme;
        private readonly TextBlock _title = new() { FontSize = 12, FontWeight = FontWeights.SemiBold };
        private readonly TextBlock _corner = new() { FontSize = 11, HorizontalAlignment = HorizontalAlignment.Right };
        private readonly TextBlock _value = new() { FontSize = 26, FontWeight = FontWeights.SemiBold };
        private readonly TextBlock _unit = new() { FontSize = 13, Margin = new Thickness(4, 0, 0, 4), VerticalAlignment = VerticalAlignment.Bottom };
        private readonly TextBlock _sub = new() { FontSize = 11, TextTrimming = TextTrimming.CharacterEllipsis };
        private readonly Sparkline _spark = new() { Height = 32, Margin = new Thickness(0, 6, 0, 0) };

        public CardView(Theme theme, Action onClick)
        {
            _theme = theme;
            _title.Foreground = theme.Sub;
            _corner.Foreground = theme.Sub;
            _unit.Foreground = theme.Sub;
            _sub.Foreground = theme.Sub;

            var top = new DockPanel();
            DockPanel.SetDock(_title, Dock.Left);
            top.Children.Add(_title);
            top.Children.Add(_corner);

            var value = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 2, 0, 0) };
            value.Children.Add(_value);
            value.Children.Add(_unit);

            var stack = new StackPanel();
            stack.Children.Add(top);
            stack.Children.Add(value);
            stack.Children.Add(_sub);
            stack.Children.Add(_spark);

            Root = new Border
            {
                Background = theme.Card,
                BorderBrush = theme.Stroke,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(10, 8, 10, 8),
                Cursor = Cursors.Hand,
                ToolTip = "Detaylar için tıkla",
                Child = stack,
            };
            Root.MouseEnter += (_, _) => Root.BorderBrush = theme.Accent;
            Root.MouseLeave += (_, _) => Root.BorderBrush = theme.Stroke;
            Root.MouseLeftButtonUp += (_, _) => onClick();
        }

        public Border Root { get; }

        public void Update(DashboardCard card, ReadOnlySpan<float> history)
        {
            Set(_title, card.Title);
            Set(_corner, card.Corner);
            Set(_value, card.Value);
            Set(_unit, card.Unit);
            Set(_sub, card.Sub);
            _value.Foreground = card.Warm ? _theme.Warm : _theme.Text;
            _spark.SetBrush(card.Warm ? _theme.Warm : _theme.Accent);
            _spark.SetValues(history, card.SeriesMin, card.SeriesMax);
        }

        private static void Set(TextBlock block, string text)
        {
            if (!string.Equals(block.Text, text, StringComparison.Ordinal))
            {
                block.Text = text;
            }
        }
    }
}
