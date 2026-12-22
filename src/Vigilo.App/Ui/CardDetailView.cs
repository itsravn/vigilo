using System.Diagnostics;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using Vigilo.Core.Dashboard;
using Vigilo.Core.Health.Rules;

namespace Vigilo.App.Ui;

/// <summary>
/// Detail view opened when clicking one of the 6 dashboard cards.
/// Process scanning runs on a background thread ONLY while CPU or RAM detail is open; zero cost otherwise.
/// </summary>
internal sealed class CardDetailView : StackPanel
{
    private const int TopApps = 5;
    private const string SpeedTestUrl = "https://speed.cloudflare.com";
    private static readonly TimeSpan InitialCpuSampleDelay = TimeSpan.FromMilliseconds(500);

    private readonly IPanelHost _host;
    private readonly Theme _theme;
    private readonly Dispatcher _dispatcher;
    private readonly long[] _historyTimes;
    private readonly float[] _historyValues;

    private readonly Button _actionButton;
    private readonly TextBlock _title = new() { FontSize = 14, FontWeight = FontWeights.SemiBold };
    private readonly TextBlock _subtitle = new() { FontSize = 11, TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly Sparkline _chart = new() { Height = 52 };
    private readonly Grid _metrics = new() { Margin = new Thickness(0, 8, 0, 0) };
    private readonly TextBlock _extraTitle = new() { FontSize = 12, FontWeight = FontWeights.SemiBold, Margin = new Thickness(2, 10, 0, 4) };
    private readonly StackPanel _extraList = new();

    private CardKind _kind;
    private int _generation;
    private bool _samplingProcesses;
    private List<ProcessSnapshot>? _prevProcesses;
    private long _prevProcessStamp;

    public CardDetailView(IPanelHost host, Theme theme, Action onBack)
    {
        _host = host;
        _theme = theme;
        _dispatcher = Dispatcher;
        _historyTimes = new long[host.Ring.Capacity];
        _historyValues = new float[host.Ring.Capacity];

        _title.Foreground = theme.Text;
        _subtitle.Foreground = theme.Sub;
        _extraTitle.Foreground = theme.Text;

        var back = SettingsView.CreateThemedButton("← Geri", theme, accent: false);
        back.Padding = new Thickness(8, 3, 8, 3);
        back.Margin = new Thickness(0, 0, 8, 0);
        back.Click += (_, _) => onBack();
        DockPanel.SetDock(back, Dock.Left);

        _actionButton = SettingsView.CreateThemedButton("Görev Yöneticisi", theme, accent: false);
        _actionButton.Padding = new Thickness(8, 3, 8, 3);
        _actionButton.FontSize = 11;
        _actionButton.Margin = new Thickness(8, 0, 0, 0);
        _actionButton.Click += (_, _) =>
        {
            if (_kind == CardKind.Network)
            {
                NativeMethods.OpenHttpsUrl(SpeedTestUrl);
            }
            else
            {
                NativeMethods.OpenTaskManager();
            }
        };
        DockPanel.SetDock(_actionButton, Dock.Right);

        var headText = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        headText.Children.Add(_title);
        headText.Children.Add(_subtitle);

        var header = new DockPanel { Margin = new Thickness(0, 0, 0, 8) };
        header.Children.Add(back);
        header.Children.Add(_actionButton);
        header.Children.Add(headText);
        Children.Add(header);

        var chartCard = new Border
        {
            Background = theme.Card,
            BorderBrush = theme.Stroke,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(10, 8, 10, 8),
            Child = _chart,
        };
        Children.Add(chartCard);

        _metrics.ColumnDefinitions.Add(new ColumnDefinition());
        _metrics.ColumnDefinitions.Add(new ColumnDefinition());
        Children.Add(_metrics);

        Children.Add(_extraTitle);
        Children.Add(_extraList);
    }

    public void Open(CardKind kind)
    {
        _kind = kind;
        _generation++;
        _samplingProcesses = false;
        _prevProcesses = null;
        _prevProcessStamp = 0;

        if (kind == CardKind.Network)
        {
            _actionButton.Content = "Hız testi";
            _actionButton.ToolTip = "Tarayıcıda hız testini aç (speed.cloudflare.com)";
        }
        else
        {
            _actionButton.Content = "Görev Yöneticisi";
            _actionButton.ToolTip = "Windows Görev Yöneticisi'ni aç";
        }

        if (kind is CardKind.Cpu or CardKind.Ram)
        {
            _extraTitle.Text = kind == CardKind.Cpu ? "En çok CPU kullanan uygulamalar" : "En çok RAM kullanan uygulamalar";
            _extraTitle.Visibility = Visibility.Visible;
            _extraList.Children.Clear();
            _extraList.Children.Add(Empty("Ölçülüyor…"));
            _extraList.Visibility = Visibility.Visible;
        }
        else if (kind == CardKind.Disk)
        {
            _extraTitle.Text = "Disk sağlığı (NVMe)";
            _extraTitle.Visibility = Visibility.Visible;
            _extraList.Visibility = Visibility.Visible;
        }
        else
        {
            _extraTitle.Visibility = Visibility.Collapsed;
            _extraList.Children.Clear();
            _extraList.Visibility = Visibility.Collapsed;
        }

        Refresh();
    }

    public void Detach()
    {
        _generation++;
        _samplingProcesses = false;
        _prevProcesses = null;
    }

    public void Refresh()
    {
        var model = CardDetail.Build(_kind, _host.Layout, _host.Ring);
        _title.Text = model.Title;
        _subtitle.Text = model.Subtitle;

        _chart.SetBrush(model.Warm ? _theme.Warm : _theme.Accent);
        int n = model.ChartSeries < 0 ? 0 : _host.Ring.CopyHistory(model.ChartSeries, _historyTimes, _historyValues);
        _chart.SetValues(_historyValues.AsSpan(0, n), model.ChartMin, model.ChartMax);

        RenderMetrics(model.Metrics, model.Warm);

        if (_kind == CardKind.Disk)
        {
            RenderDisks();
        }
        else if (_kind is CardKind.Cpu or CardKind.Ram)
        {
            RefreshProcessesAsync();
        }
    }

    private void RenderMetrics(IReadOnlyList<DetailMetric> metrics, bool warm)
    {
        _metrics.Children.Clear();
        _metrics.RowDefinitions.Clear();
        int rows = (metrics.Count + 1) / 2;
        for (int r = 0; r < rows; r++)
        {
            _metrics.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        }

        for (int i = 0; i < metrics.Count; i++)
        {
            var m = metrics[i];
            int col = i % 2, row = i / 2;
            var stack = new StackPanel();
            stack.Children.Add(new TextBlock { Text = m.Label, FontSize = 11, Foreground = _theme.Sub });
            stack.Children.Add(new TextBlock
            {
                Text = m.Value,
                FontSize = 16,
                FontWeight = FontWeights.SemiBold,
                Foreground = warm && i == 0 ? _theme.Warm : _theme.Text,
                Margin = new Thickness(0, 1, 0, 0),
            });
            if (!string.IsNullOrEmpty(m.Sub))
            {
                stack.Children.Add(new TextBlock
                {
                    Text = m.Sub,
                    FontSize = 10.5,
                    Foreground = _theme.Sub,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    Margin = new Thickness(0, 2, 0, 0),
                });
            }

            var box = new Border
            {
                Background = _theme.Card,
                BorderBrush = _theme.Stroke,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(7),
                Padding = new Thickness(9, 6, 9, 6),
                Margin = new Thickness(col == 0 ? 0 : 4, row == 0 ? 0 : 4, col == 0 ? 4 : 0, row == rows - 1 ? 0 : 4),
                Child = stack,
            };
            Grid.SetColumn(box, col);
            Grid.SetRow(box, row);
            if (metrics.Count % 2 == 1 && i == metrics.Count - 1)
            {
                Grid.SetColumnSpan(box, 2);
                box.Margin = new Thickness(0, row == 0 ? 0 : 4, 0, 0);
            }

            _metrics.Children.Add(box);
        }
    }

    private void RefreshProcessesAsync()
    {
        if (_samplingProcesses)
        {
            return;
        }

        _samplingProcesses = true;
        int gen = _generation;
        var kind = _kind;
        var prev = _prevProcesses;
        long prevStamp = _prevProcessStamp;

        ThreadPool.QueueUserWorkItem(_ =>
        {
            IReadOnlyList<AppProcessUsage>? ranked = null;
            List<ProcessSnapshot>? next = null;
            long nextStamp = 0;
            try
            {
                if (kind == CardKind.Ram)
                {
                    next = DiagnosticCopier.Snapshot();
                    nextStamp = Stopwatch.GetTimestamp();
                    ranked = ProcessRanking.TopByMemoryGrouped(next, TopApps);
                }
                else
                {
                    if (prev is null)
                    {
                        prev = DiagnosticCopier.Snapshot();
                        prevStamp = Stopwatch.GetTimestamp();
                        Thread.Sleep(InitialCpuSampleDelay);
                    }

                    next = DiagnosticCopier.Snapshot();
                    nextStamp = Stopwatch.GetTimestamp();
                    var elapsed = Stopwatch.GetElapsedTime(prevStamp, nextStamp);
                    if (elapsed > TimeSpan.Zero)
                    {
                        ranked = ProcessRanking.TopByCpuGrouped(prev, next, elapsed, Environment.ProcessorCount, TopApps);
                    }
                }
            }
#pragma warning disable CA1031 // Process inspection errors only affect this list, never the app.
            catch (Exception)
#pragma warning restore CA1031
            {
                ranked = null;
            }

            _dispatcher.BeginInvoke(() =>
            {
                if (gen != _generation)
                {
                    return;
                }

                _samplingProcesses = false;
                if (next is not null)
                {
                    _prevProcesses = next;
                    _prevProcessStamp = nextStamp;
                }

                RenderProcesses(ranked, kind == CardKind.Cpu);
            });
        });
    }

    private void RenderProcesses(IReadOnlyList<AppProcessUsage>? list, bool showCpu)
    {
        _extraList.Children.Clear();
        if (list is null || list.Count == 0)
        {
            _extraList.Children.Add(Empty("Uygulama bilgisi okunamadı."));
            return;
        }

        foreach (var app in list)
        {
            string name = app.Instances > 1
                ? app.Name + " (" + app.Instances.ToString(CultureInfo.InvariantCulture) + ")"
                : app.Name;
            string right = showCpu
                ? TrFormat.Percent(app.CpuPercent, app.CpuPercent < 10 ? 1 : 0) + " · " + CardDetail.FormatMemory(app.MemoryMb)
                : CardDetail.FormatMemory(app.MemoryMb);

            var row = new DockPanel();
            var valueText = new TextBlock
            {
                Text = right,
                FontSize = 11.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = showCpu && app.CpuPercent >= 25 ? _theme.Warm : _theme.Text,
                HorizontalAlignment = HorizontalAlignment.Right,
                Margin = new Thickness(8, 0, 0, 0),
            };
            DockPanel.SetDock(valueText, Dock.Right);
            row.Children.Add(valueText);
            row.Children.Add(new TextBlock
            {
                Text = name,
                FontSize = 11.5,
                Foreground = _theme.Text,
                TextTrimming = TextTrimming.CharacterEllipsis,
            });

            _extraList.Children.Add(new Border
            {
                Background = _theme.Card,
                CornerRadius = new CornerRadius(5),
                Padding = new Thickness(9, 5, 9, 5),
                Margin = new Thickness(0, 0, 0, 4),
                Child = row,
            });
        }
    }

    private void RenderDisks()
    {
        _extraList.Children.Clear();
        var disks = _host.LatestDisks;
        if (disks.Count == 0)
        {
            _extraList.Children.Add(Empty("NVMe disk bilgisi yok (yönetici yetkisi gerekir veya ilk okuma bekleniyor)."));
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
                || d.Temperature >= DiskHealthRule.HotTemp(d);

            var stack = new StackPanel();
            stack.Children.Add(new TextBlock { Text = name, FontSize = 11, FontWeight = FontWeights.SemiBold, Foreground = _theme.Text, TextTrimming = TextTrimming.CharacterEllipsis });
            stack.Children.Add(new TextBlock { Text = string.Join(" · ", parts), FontSize = 11, Foreground = _theme.Sub });
            _extraList.Children.Add(new Border
            {
                Background = _theme.Card,
                BorderBrush = warn ? _theme.Warm : _theme.Ok,
                BorderThickness = new Thickness(2, 0, 0, 0),
                CornerRadius = new CornerRadius(4),
                Padding = new Thickness(8, 5, 8, 5),
                Margin = new Thickness(0, 0, 0, 4),
                Child = stack,
            });
        }
    }

    private TextBlock Empty(string text) => new()
    {
        Text = text,
        FontSize = 11,
        Foreground = _theme.Sub,
        TextWrapping = TextWrapping.Wrap,
        Margin = new Thickness(2, 2, 0, 4),
    };
}
