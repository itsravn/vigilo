using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Vigilo.Core.Dashboard;
using Vigilo.Core.Health;
using Vigilo.Core.Sessions;
using Vigilo.Storage;

namespace Vigilo.App.Ui;

/// <summary>
/// The panel's "Geçmiş" (History) view: 24 h / 7 d / 30 d charts, recent game sessions and health events of the last 30 days.
/// Data is loaded once, off the UI thread over a read-only connection, only when the view opens or the range changes.
/// </summary>
internal sealed class HistoryView : StackPanel
{
    private static readonly string[] ChartTitles = ["GPU sıcaklığı", "CPU sıcaklığı", "GPU yükü", "CPU yükü"];
    private static readonly string[] ChartUnits = [" °C", " °C", " %", " %"];

    private readonly Theme _theme;
    private readonly string _databasePath;
    private readonly IReadOnlyList<string?> _keys;
    private readonly Func<IReadOnlyList<DiskSnapshot>> _getDisks;
    private readonly Dispatcher _dispatcher;
    private readonly Button[] _rangeButtons = new Button[3];
    private readonly Sparkline[] _charts = new Sparkline[4];
    private readonly TextBlock[] _peaks = new TextBlock[4];
    private readonly StackPanel _disks = new();
    private readonly StackPanel _sessions = new();
    private readonly StackPanel _events = new();
    private readonly TextBlock _status = new() { FontSize = 11, Margin = new Thickness(2, 4, 0, 0) };
    private HistoryRange _range = HistoryRange.Day;
    private int _generation;

    /// <param name="keys">Sensor keys in chart order (GPU temperature, CPU temperature, GPU load, CPU load); null if missing.</param>
    public HistoryView(Theme theme, string databasePath, IReadOnlyList<string?> keys, Func<IReadOnlyList<DiskSnapshot>> getDisks)
    {
        _theme = theme;
        _databasePath = databasePath;
        _keys = keys;
        _getDisks = getDisks;
        _dispatcher = Dispatcher;
        _status.Foreground = theme.Sub;

        var ranges = new UniformGrid3();
        string[] labels = ["24 saat", "7 gün", "30 gün"];
        for (int i = 0; i < 3; i++)
        {
            var range = (HistoryRange)i;
            var button = RangeButton(labels[i]);
            button.Click += (_, _) => Select(range);
            _rangeButtons[i] = button;
            ranges.Add(button, i);
        }

        Children.Add(ranges.Root);
        Children.Add(_status);

        var charts = new Grid { Margin = new Thickness(0, 6, 0, 0) };
        charts.ColumnDefinitions.Add(new ColumnDefinition());
        charts.ColumnDefinitions.Add(new ColumnDefinition());
        charts.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        charts.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        for (int i = 0; i < 4; i++)
        {
            var card = ChartCard(i);
            int col = i % 2, row = i / 2;
            card.Margin = new Thickness(col == 0 ? 0 : 4, row == 0 ? 0 : 4, col == 0 ? 4 : 0, row == 1 ? 0 : 4);
            Grid.SetColumn(card, col);
            Grid.SetRow(card, row);
            charts.Children.Add(card);
        }

        Children.Add(charts);

        var lists = new StackPanel();
        lists.Children.Add(Section("Disk sağlığı (NVMe)"));
        lists.Children.Add(_disks);
        lists.Children.Add(Section("Son oyun oturumları"));
        lists.Children.Add(_sessions);
        lists.Children.Add(Section("Sağlık olayları (30 gün)"));
        lists.Children.Add(_events);
        Children.Add(new ScrollViewer
        {
            Content = lists,
            MaxHeight = 230,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Margin = new Thickness(0, 4, 0, 0),
        });

        HighlightRange();
    }

    /// <summary>The view reloads with fresh data every time it opens.</summary>
    public void Reload() => Select(_range);

    private void Select(HistoryRange range)
    {
        _range = range;
        HighlightRange();
        int generation = ++_generation;
        _status.Text = "Yükleniyor…";
        _status.Visibility = Visibility.Visible;
        string path = _databasePath;
        var keys = _keys;
        long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        ThreadPool.QueueUserWorkItem(_ =>
        {
            PanelHistoryData? data = null;
            string? error = null;
            try
            {
                using var connection = VigiloDatabase.OpenReader(path);
                data = PanelHistory.Load(connection, keys, range, now, RetentionPolicy.Default);
            }
#pragma warning disable CA1031 // A corrupt row or a locked file should only affect this view, not the panel.
            catch (Exception ex)
#pragma warning restore CA1031
            {
                error = ex.Message;
            }

            _dispatcher.BeginInvoke(() =>
            {
                if (generation == _generation)
                {
                    Show(data, error);
                }
            });
        });
    }

    private void Show(PanelHistoryData? data, string? error)
    {
        if (data is null)
        {
            _status.Text = "Geçmiş okunamadı: " + error;
            _status.Visibility = Visibility.Visible;
            return;
        }

        bool any = false;
        for (int i = 0; i < _charts.Length && i < data.Series.Count; i++)
        {
            var s = data.Series[i];
            any |= s.HasData;
            bool load = i >= 2;
            _charts[i].SetValues(s.Values, load ? 0 : float.NaN, load ? 100 : float.NaN);
            _peaks[i].Text = s.HasData ? "en çok " + TrFormat.Number(s.Peak, 0) + ChartUnits[i] : TrFormat.Missing;
        }

        _status.Text = any ? "" : "Bu aralık için henüz veri yok.";
        _status.Visibility = any ? Visibility.Collapsed : Visibility.Visible;

        var zone = TimeZoneInfo.Local;
        RenderDisks();
        _sessions.Children.Clear();
        foreach (var session in data.Sessions)
        {
            _sessions.Children.Add(Row(
                TrFormat.DateTime(session.Start, zone) + (session.Process is null ? "" : " · " + session.Process),
                SessionFormat.Line(session),
                session.Throttles > 0 ? _theme.Warm : _theme.Sub));
        }

        if (data.Sessions.Count == 0)
        {
            _sessions.Children.Add(Empty("Henüz oyun oturumu yok. Tam ekran veya yoğun GPU kullanımı 1–2 dk sürünce otomatik başlar."));
        }

        _events.Children.Clear();
        foreach (var e in data.Events)
        {
            _events.Children.Add(Row(
                TrFormat.DateTime(e.Ts, zone) + " · " + KindLabel(e.Kind),
                e.Message,
                e.Severity >= HealthSeverity.Warning ? _theme.Warm : _theme.Sub));
        }

        if (data.Events.Count == 0)
        {
            _events.Children.Add(Empty("Son 30 günde sağlık olayı yok."));
        }
    }

    private void RenderDisks()
    {
        _disks.Children.Clear();
        var disks = _getDisks();
        if (disks.Count == 0)
        {
            _disks.Children.Add(Empty("NVMe disk bilgisi yok (yönetici yetkisi gerekir veya ilk okuma bekleniyor)."));
            return;
        }

        foreach (var d in disks)
        {
            string name = string.IsNullOrEmpty(d.Name) ? "NVMe Disk" : d.Name;
            var parts = new List<string>(3);
            if (!float.IsNaN(d.PercentageUsed))
            {
                parts.Add("Ömür %" + TrFormat.Number(d.PercentageUsed, 0));
            }

            if (!float.IsNaN(d.AvailableSpare))
            {
                parts.Add("Yedek %" + TrFormat.Number(d.AvailableSpare, 0));
            }

            if (!float.IsNaN(d.Temperature))
            {
                parts.Add(TrFormat.Number(d.Temperature, 0) + " °C");
            }

            bool warn = d.PercentageUsed >= 70f
                || (!float.IsNaN(d.AvailableSpare) && d.SpareThreshold > 0 && d.AvailableSpare < d.SpareThreshold)
                || d.Temperature >= Vigilo.Core.Health.Rules.DiskHealthRule.HotTemp(d);
            _disks.Children.Add(Row(name, string.Join(" · ", parts), warn ? _theme.Warm : _theme.Ok));
        }
    }

    internal static string KindLabel(HealthKind kind) => kind switch
    {
        HealthKind.RamPressure => "Bellek dolu",
        HealthKind.IdleLoad => "Boşta yük",
        HealthKind.TempDrift => "Sıcaklık artışı",
        HealthKind.Throttling => "Performans düşüşü",
        HealthKind.DiskHealth => "Disk sağlığı",
        _ => "Olay",
    };

    private Border ChartCard(int i)
    {
        var title = new TextBlock { Text = ChartTitles[i], FontSize = 11, FontWeight = FontWeights.SemiBold };
        var peak = new TextBlock { FontSize = 11, Foreground = _theme.Sub, HorizontalAlignment = HorizontalAlignment.Right };
        _peaks[i] = peak;
        var head = new DockPanel();
        DockPanel.SetDock(title, Dock.Left);
        head.Children.Add(title);
        head.Children.Add(peak);
        var chart = new Sparkline { Height = 36, Margin = new Thickness(0, 6, 0, 0) };
        chart.SetBrush(i == 0 || i == 1 ? _theme.Warm : _theme.Accent);
        _charts[i] = chart;
        var body = new StackPanel();
        body.Children.Add(head);
        body.Children.Add(chart);
        return new Border { Background = _theme.Card, CornerRadius = new CornerRadius(8), Padding = new Thickness(10, 8, 10, 8), Child = body };
    }

    private static TextBlock Section(string text) => new()
    {
        Text = text,
        FontSize = 12,
        FontWeight = FontWeights.SemiBold,
        Margin = new Thickness(2, 10, 0, 4),
    };

    private TextBlock Empty(string text) => new()
    {
        Text = text,
        FontSize = 11,
        Foreground = _theme.Sub,
        TextWrapping = TextWrapping.Wrap,
        Margin = new Thickness(2, 0, 0, 4),
    };

    private Border Row(string title, string detail, Brush accent)
    {
        var body = new StackPanel();
        body.Children.Add(new TextBlock { Text = title, FontSize = 11, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis });
        body.Children.Add(new TextBlock { Text = detail, FontSize = 11, Foreground = _theme.Sub, TextWrapping = TextWrapping.Wrap });
        return new Border
        {
            Background = _theme.Card,
            BorderBrush = accent,
            BorderThickness = new Thickness(2, 0, 0, 0),
            CornerRadius = new CornerRadius(4),
            Padding = new Thickness(8, 5, 8, 5),
            Margin = new Thickness(0, 0, 0, 4),
            Child = body,
        };
    }

    private Button RangeButton(string text) => new()
    {
        Content = new TextBlock { Text = text, FontSize = 11 },
        Height = 26,
        Margin = new Thickness(0, 0, 4, 0),
        BorderThickness = new Thickness(0),
        Cursor = Cursors.Hand,
        Focusable = false,
        Foreground = _theme.Text,
        Template = FlatTemplate(),
    };

    private void HighlightRange()
    {
        for (int i = 0; i < _rangeButtons.Length; i++)
        {
            _rangeButtons[i].Background = i == (int)_range ? _theme.CopyActive : _theme.Card;
        }
    }

    private static ControlTemplate FlatTemplate()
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
        return template;
    }

    /// <summary>A row with three equal columns (a plain Grid instead of System.Windows.Controls.Primitives.UniformGrid).</summary>
    private sealed class UniformGrid3
    {
        public UniformGrid3()
        {
            for (int i = 0; i < 3; i++)
            {
                Root.ColumnDefinitions.Add(new ColumnDefinition());
            }
        }

        public Grid Root { get; } = new();

        public void Add(UIElement child, int column)
        {
            Grid.SetColumn(child, column);
            Root.Children.Add(child);
        }
    }
}
