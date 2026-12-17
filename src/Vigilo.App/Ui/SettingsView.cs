using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using Vigilo.Core.Dashboard;
using Vigilo.Core.Platform;

namespace Vigilo.App.Ui;

/// <summary>
/// The panel's Settings view. Every change is saved immediately (no Save button). Exists only while the panel is open.
/// </summary>
internal sealed class SettingsView : StackPanel
{
    private static readonly IconMetric[] Metrics = [IconMetric.GpuTemp, IconMetric.CpuTemp, IconMetric.GpuLoad, IconMetric.CpuLoad];

    private readonly IPanelHost _host;
    private readonly Theme _theme;
    private readonly CheckBox _enabled;
    private readonly ComboBox _quietStart;
    private readonly ComboBox _quietEnd;
    private readonly CheckBox _defer;
    private readonly CheckBox _info;
    private readonly ComboBox _metric;
    private bool _loading;

    public SettingsView(IPanelHost host, Theme theme)
    {
        _host = host;
        _theme = theme;

        Children.Add(Section("Bildirimler"));
        _enabled = Check("Sağlık uyarılarını bildir");
        _defer = Check("Oyun (tam ekran) sırasında gösterme, bitince göster");
        _info = Check("Bilgi düzeyindeki olayları da bildir (ör. kısa GPU yavaşlaması)");
        _quietStart = Hours();
        _quietEnd = Hours();
        var quiet = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 2, 0, 6) };
        quiet.Children.Add(Text("Sessiz saatler:", 12));
        quiet.Children.Add(_quietStart);
        quiet.Children.Add(Text("–", 12));
        quiet.Children.Add(_quietEnd);
        var card = Card(_enabled, quiet, _defer, _info);
        Children.Add(card);
        Children.Add(Hint("Sessiz saatlerde ve oyun sırasında gelen uyarılar sonraya kalır; tüm olaylar Geçmiş'te listelenir."));

        Children.Add(Section("Tepsi simgesi"));
        _metric = new ComboBox { Width = 170, Margin = new Thickness(0, 2, 0, 2), HorizontalAlignment = HorizontalAlignment.Left };
        foreach (var m in Metrics)
        {
            _metric.Items.Add(TrayIndicator.MetricLabel(m));
        }

        Children.Add(Card(Row(Text("Simgede göster:", 12), _metric)));

        Children.Add(Section("Hakkında"));
        var version = Assembly.GetExecutingAssembly().GetName().Version;
        var about = new StackPanel();
        about.Children.Add(Text("Vigilo " + (version is null ? "" : version.Major + "." + version.Minor + "." + version.Build), 12));
        about.Children.Add(Hint("Ağa çıkmaz, telemetri göndermez. Tüm veriler bu bilgisayarda kalır."));
        var open = new Button
        {
            Content = "Veri klasörünü aç",
            HorizontalAlignment = HorizontalAlignment.Left,
            Padding = new Thickness(10, 3, 10, 3),
            Margin = new Thickness(0, 6, 0, 0),
            Focusable = false,
        };
        open.Click += (_, _) => OpenDataFolder();
        about.Children.Add(open);
        Children.Add(Card(about));

        Load();
        _enabled.Click += (_, _) => Save();
        _defer.Click += (_, _) => Save();
        _info.Click += (_, _) => Save();
        _quietStart.SelectionChanged += (_, _) => Save();
        _quietEnd.SelectionChanged += (_, _) => Save();
        _metric.SelectionChanged += (_, _) => Save();
    }

    /// <summary>The view shows the current settings every time it opens (the icon value may have changed from the menu).</summary>
    public void Load()
    {
        _loading = true;
        var s = _host.Settings;
        _enabled.IsChecked = s.Notifications.Enabled;
        _defer.IsChecked = s.Notifications.DeferInFullScreen;
        _info.IsChecked = s.Notifications.IncludesInfo();
        _quietStart.SelectedIndex = SettingsEdits.HourOf(s.Notifications.QuietStartMinute);
        _quietEnd.SelectedIndex = SettingsEdits.HourOf(s.Notifications.QuietEndMinute);
        _metric.SelectedIndex = Math.Max(0, Array.IndexOf(Metrics, s.IconMetric));
        UpdateEnabledState();
        _loading = false;
    }

    private void Save()
    {
        if (_loading)
        {
            return;
        }

        var s = _host.Settings;
        var n = (s.Notifications with
        {
            Enabled = _enabled.IsChecked == true,
            DeferInFullScreen = _defer.IsChecked == true,
        })
            .WithInfo(_info.IsChecked == true)
            .WithQuietHours(Math.Max(0, _quietStart.SelectedIndex), Math.Max(0, _quietEnd.SelectedIndex));
        var metric = Metrics[Math.Clamp(_metric.SelectedIndex, 0, Metrics.Length - 1)];
        _host.UpdateSettings(s with { Notifications = n, IconMetric = metric });
        UpdateEnabledState();
    }

    private void UpdateEnabledState()
    {
        bool on = _enabled.IsChecked == true;
        _quietStart.IsEnabled = on;
        _quietEnd.IsEnabled = on;
        _defer.IsEnabled = on;
        _info.IsEnabled = on;
    }

    private void OpenDataFolder()
    {
        string? dir = Path.GetDirectoryName(_host.DatabasePath);
        if (dir is null || !Directory.Exists(dir))
        {
            return;
        }

        try
        {
            // Only on the user's click; nothing to do with the sampling loop.
            using var _ = Process.Start(new ProcessStartInfo("explorer.exe") { ArgumentList = { dir }, UseShellExecute = false });
        }
        catch (System.ComponentModel.Win32Exception)
        {
            // Nothing to do if Explorer could not be opened.
        }
    }

    private static ComboBox Hours()
    {
        var box = new ComboBox { Width = 70, Margin = new Thickness(6, 0, 6, 0) };
        for (int h = 0; h < 24; h++)
        {
            box.Items.Add(h.ToString("00", System.Globalization.CultureInfo.InvariantCulture) + ":00");
        }

        return box;
    }

    private CheckBox Check(string text) => new()
    {
        Content = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, Foreground = _theme.Text, FontSize = 12 },
        Margin = new Thickness(0, 3, 0, 3),
        Focusable = false,
    };

    private TextBlock Text(string text, double size) => new()
    {
        Text = text,
        FontSize = size,
        Foreground = _theme.Text,
        VerticalAlignment = VerticalAlignment.Center,
    };

    private TextBlock Hint(string text) => new()
    {
        Text = text,
        FontSize = 11,
        Foreground = _theme.Sub,
        TextWrapping = TextWrapping.Wrap,
        Margin = new Thickness(2, 4, 0, 0),
    };

    private static TextBlock Section(string text) => new()
    {
        Text = text,
        FontSize = 12,
        FontWeight = FontWeights.SemiBold,
        Margin = new Thickness(2, 10, 0, 4),
    };

    private static StackPanel Row(params UIElement[] children)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        foreach (var c in children)
        {
            row.Children.Add(c);
        }

        return row;
    }

    private Border Card(params UIElement[] children)
    {
        var body = new StackPanel();
        foreach (var c in children)
        {
            body.Children.Add(c);
        }

        return new Border { Background = _theme.Card, CornerRadius = new CornerRadius(8), Padding = new Thickness(10, 8, 10, 8), Child = body };
    }
}
