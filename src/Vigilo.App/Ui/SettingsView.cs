using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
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
    private readonly CheckBox _autoUpdate;
    private readonly Button _updateButton;
    private readonly TextBlock _updateStatus;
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
        _metric = ThemedComboBox(170, new Thickness(6, 2, 0, 2));
        foreach (var m in Metrics)
        {
            _metric.Items.Add(TrayIndicator.MetricLabel(m));
        }

        Children.Add(Card(Row(Text("Simgede göster:", 12), _metric)));

        Children.Add(Section("Güncellemeler ve hakkında"));
        var version = Assembly.GetExecutingAssembly().GetName().Version;
        var about = new StackPanel();
        about.Children.Add(Text("Vigilo " + (version is null ? "" : version.Major + "." + version.Minor + "." + version.Build), 12));
        about.Children.Add(Hint("Telemetri göndermez. Yalnızca güncelleme kontrolü açıkken GitHub'dan sürüm numarasını sorar."));
        _autoUpdate = Check("Açılışta güncellemeleri kontrol et");
        about.Children.Add(_autoUpdate);

        _updateStatus = Hint("");
        _updateStatus.Visibility = Visibility.Collapsed;
        about.Children.Add(_updateStatus);

        var actions = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 6, 0, 0) };
        _updateButton = CreateThemedButton("Güncellemeleri kontrol et", _theme, accent: false);
        _updateButton.Margin = new Thickness(0, 0, 6, 0);
        _updateButton.Click += (_, _) =>
        {
            if (_host.AvailableUpdate is not null)
            {
                _host.InstallUpdate();
            }
            else
            {
                _host.CheckForUpdates();
            }
        };

        var open = CreateThemedButton("Veri klasörünü aç", _theme, accent: false);
        open.Click += (_, _) => OpenDataFolder();
        actions.Children.Add(_updateButton);
        actions.Children.Add(open);
        about.Children.Add(actions);
        Children.Add(Card(about));

        _host.UpdateStateChanged += RefreshUpdateState;
        Load();
        _enabled.Click += (_, _) => Save();
        _defer.Click += (_, _) => Save();
        _info.Click += (_, _) => Save();
        _autoUpdate.Click += (_, _) => Save();
        _quietStart.SelectionChanged += (_, _) => Save();
        _quietEnd.SelectionChanged += (_, _) => Save();
        _metric.SelectionChanged += (_, _) => Save();
    }

    public void Detach() => _host.UpdateStateChanged -= RefreshUpdateState;

    /// <summary>The view shows the current settings every time it opens (the icon value may have changed from the menu).</summary>
    public void Load()
    {
        _loading = true;
        var s = _host.Settings;
        _enabled.IsChecked = s.Notifications.Enabled;
        _defer.IsChecked = s.Notifications.DeferInFullScreen;
        _info.IsChecked = s.Notifications.IncludesInfo();
        _autoUpdate.IsChecked = s.AutoCheckUpdates;
        _quietStart.SelectedIndex = SettingsEdits.HourOf(s.Notifications.QuietStartMinute);
        _quietEnd.SelectedIndex = SettingsEdits.HourOf(s.Notifications.QuietEndMinute);
        _metric.SelectedIndex = Math.Max(0, Array.IndexOf(Metrics, s.IconMetric));
        UpdateEnabledState();
        RefreshUpdateState();
        _loading = false;
    }

    private void RefreshUpdateState()
    {
        bool busy = _host.UpdateBusy;
        _updateButton.IsEnabled = !busy;
        if (_host.AvailableUpdate is { } info)
        {
            _updateButton.Content = busy ? "Güncelleniyor…" : "Güncelle (" + info.Tag + ")";
            _updateButton.Background = _theme.CopyActive;
            _updateButton.BorderBrush = _theme.Accent;
        }
        else
        {
            _updateButton.Content = busy ? "Kontrol ediliyor…" : "Güncellemeleri kontrol et";
            _updateButton.Background = _theme.Panel;
            _updateButton.BorderBrush = _theme.Stroke;
        }

        string? status = _host.UpdateStatus;
        _updateStatus.Text = status ?? "";
        _updateStatus.Visibility = string.IsNullOrEmpty(status) ? Visibility.Collapsed : Visibility.Visible;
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
        _host.UpdateSettings(s with { Notifications = n, IconMetric = metric, AutoCheckUpdates = _autoUpdate.IsChecked == true });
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

    internal static Button CreateThemedButton(string text, Theme theme, bool accent)
    {
        var template = new ControlTemplate(typeof(Button));
        var border = new FrameworkElementFactory(typeof(Border));
        border.SetValue(Border.CornerRadiusProperty, new CornerRadius(5));
        border.SetValue(Border.BorderThicknessProperty, new Thickness(1));
        border.SetBinding(Border.BackgroundProperty, new Binding(nameof(Control.Background)) { RelativeSource = RelativeSource.TemplatedParent });
        border.SetBinding(Border.BorderBrushProperty, new Binding(nameof(Control.BorderBrush)) { RelativeSource = RelativeSource.TemplatedParent });
        border.SetBinding(Border.PaddingProperty, new Binding(nameof(Control.Padding)) { RelativeSource = RelativeSource.TemplatedParent });
        var presenter = new FrameworkElementFactory(typeof(ContentPresenter));
        presenter.SetValue(HorizontalAlignmentProperty, HorizontalAlignment.Center);
        presenter.SetValue(VerticalAlignmentProperty, VerticalAlignment.Center);
        border.AppendChild(presenter);
        template.VisualTree = border;

        Brush normalBg = accent ? theme.Accent : theme.Panel;
        Brush normalBorder = accent ? theme.Accent : theme.Stroke;
        Brush normalFg = accent ? Brushes.White : theme.Text;

        var button = new Button
        {
            Content = text,
            HorizontalAlignment = HorizontalAlignment.Left,
            Padding = new Thickness(10, 4, 10, 4),
            FontSize = 11.5,
            Background = normalBg,
            BorderBrush = normalBorder,
            Foreground = normalFg,
            Cursor = Cursors.Hand,
            Template = template,
        };
        button.MouseEnter += (_, _) =>
        {
            if (button.IsEnabled && !accent)
            {
                button.Background = theme.CopyActive;
            }
        };
        button.MouseLeave += (_, _) =>
        {
            if (!accent && !ReferenceEquals(button.BorderBrush, theme.Accent))
            {
                button.Background = theme.Panel;
            }
        };
        return button;
    }

    private ComboBox Hours()
    {
        var box = ThemedComboBox(74, new Thickness(6, 0, 6, 0));
        for (int h = 0; h < 24; h++)
        {
            box.Items.Add(h.ToString("00", System.Globalization.CultureInfo.InvariantCulture) + ":00");
        }

        return box;
    }

    private ComboBox ThemedComboBox(double width, Thickness margin)
    {
        var box = new ComboBox
        {
            Width = width,
            Margin = margin,
            HorizontalAlignment = HorizontalAlignment.Left,
            Background = _theme.Panel,
            BorderBrush = _theme.Stroke,
            Foreground = _theme.Text,
            FontSize = 12,
            Padding = new Thickness(8, 3, 22, 3),
            Template = BuildComboBoxTemplate(_theme),
            ItemContainerStyle = BuildComboBoxItemStyle(_theme),
        };
        return box;
    }

    private static ControlTemplate BuildComboBoxTemplate(Theme theme)
    {
        var template = new ControlTemplate(typeof(ComboBox));
        var root = new FrameworkElementFactory(typeof(Grid));

        var toggle = new FrameworkElementFactory(typeof(ToggleButton));
        toggle.SetValue(FrameworkElement.NameProperty, "Toggle");
        toggle.SetValue(FocusableProperty, false);
        toggle.SetValue(ButtonBase.ClickModeProperty, ClickMode.Press);
        toggle.SetBinding(ToggleButton.IsCheckedProperty, new Binding(nameof(ComboBox.IsDropDownOpen))
        {
            RelativeSource = RelativeSource.TemplatedParent,
            Mode = BindingMode.TwoWay,
        });

        var toggleTemplate = new ControlTemplate(typeof(ToggleButton));
        var toggleBorder = new FrameworkElementFactory(typeof(Border));
        toggleBorder.SetValue(Border.CornerRadiusProperty, new CornerRadius(5));
        toggleBorder.SetValue(Border.BackgroundProperty, theme.Panel);
        toggleBorder.SetValue(Border.BorderBrushProperty, theme.Stroke);
        toggleBorder.SetValue(Border.BorderThicknessProperty, new Thickness(1));
        var arrow = new FrameworkElementFactory(typeof(TextBlock));
        arrow.SetValue(TextBlock.TextProperty, "▾");
        arrow.SetValue(TextBlock.ForegroundProperty, theme.Sub);
        arrow.SetValue(TextBlock.FontSizeProperty, 11.0);
        arrow.SetValue(HorizontalAlignmentProperty, HorizontalAlignment.Right);
        arrow.SetValue(VerticalAlignmentProperty, VerticalAlignment.Center);
        arrow.SetValue(MarginProperty, new Thickness(0, 0, 7, 0));
        toggleBorder.AppendChild(arrow);
        toggleTemplate.VisualTree = toggleBorder;
        toggle.SetValue(Control.TemplateProperty, toggleTemplate);

        var content = new FrameworkElementFactory(typeof(ContentPresenter));
        content.SetValue(IsHitTestVisibleProperty, false);
        content.SetBinding(ContentPresenter.ContentProperty, new Binding(nameof(ComboBox.SelectionBoxItem)) { RelativeSource = RelativeSource.TemplatedParent });
        content.SetBinding(MarginProperty, new Binding(nameof(Control.Padding)) { RelativeSource = RelativeSource.TemplatedParent });
        content.SetValue(VerticalAlignmentProperty, VerticalAlignment.Center);
        content.SetValue(HorizontalAlignmentProperty, HorizontalAlignment.Left);

        var popup = new FrameworkElementFactory(typeof(Popup));
        popup.SetValue(Popup.PlacementProperty, PlacementMode.Bottom);
        popup.SetValue(Popup.AllowsTransparencyProperty, true);
        popup.SetValue(Popup.FocusableProperty, false);
        popup.SetValue(Popup.PopupAnimationProperty, PopupAnimation.Fade);
        popup.SetBinding(Popup.IsOpenProperty, new Binding(nameof(ComboBox.IsDropDownOpen)) { RelativeSource = RelativeSource.TemplatedParent });

        var dropBorder = new FrameworkElementFactory(typeof(Border));
        dropBorder.SetValue(Border.BackgroundProperty, theme.Panel);
        dropBorder.SetValue(Border.BorderBrushProperty, theme.Stroke);
        dropBorder.SetValue(Border.BorderThicknessProperty, new Thickness(1));
        dropBorder.SetValue(Border.CornerRadiusProperty, new CornerRadius(5));
        dropBorder.SetValue(Border.PaddingProperty, new Thickness(2));
        dropBorder.SetBinding(FrameworkElement.MinWidthProperty, new Binding(nameof(FrameworkElement.ActualWidth)) { RelativeSource = RelativeSource.TemplatedParent });

        var scroll = new FrameworkElementFactory(typeof(ScrollViewer));
        scroll.SetValue(FrameworkElement.MaxHeightProperty, 200.0);
        scroll.SetValue(ScrollViewer.VerticalScrollBarVisibilityProperty, ScrollBarVisibility.Auto);
        var items = new FrameworkElementFactory(typeof(ItemsPresenter));
        scroll.AppendChild(items);
        dropBorder.AppendChild(scroll);
        popup.AppendChild(dropBorder);

        root.AppendChild(toggle);
        root.AppendChild(content);
        root.AppendChild(popup);
        template.VisualTree = root;
        return template;
    }

    private static Style BuildComboBoxItemStyle(Theme theme)
    {
        var itemTemplate = new ControlTemplate(typeof(ComboBoxItem));
        var border = new FrameworkElementFactory(typeof(Border));
        border.SetValue(Border.CornerRadiusProperty, new CornerRadius(4));
        border.SetValue(Border.PaddingProperty, new Thickness(7, 4, 7, 4));
        border.SetBinding(Border.BackgroundProperty, new Binding(nameof(Background)) { RelativeSource = RelativeSource.TemplatedParent });
        var presenter = new FrameworkElementFactory(typeof(ContentPresenter));
        border.AppendChild(presenter);
        itemTemplate.VisualTree = border;

        var style = new Style(typeof(ComboBoxItem));
        style.Setters.Add(new Setter(Control.ForegroundProperty, theme.Text));
        style.Setters.Add(new Setter(Control.BackgroundProperty, Brushes.Transparent));
        style.Setters.Add(new Setter(Control.TemplateProperty, itemTemplate));
        style.Setters.Add(new Setter(FrameworkElement.CursorProperty, Cursors.Hand));

        var hover = new Trigger { Property = UIElement.IsMouseOverProperty, Value = true };
        hover.Setters.Add(new Setter(Control.BackgroundProperty, theme.CopyActive));
        style.Triggers.Add(hover);

        var selected = new Trigger { Property = ComboBoxItem.IsSelectedProperty, Value = true };
        selected.Setters.Add(new Setter(Control.BackgroundProperty, theme.Card));
        style.Triggers.Add(selected);
        return style;
    }

    private CheckBox Check(string text) => new()
    {
        Content = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, Foreground = _theme.Text, FontSize = 12 },
        Margin = new Thickness(0, 3, 0, 3),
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
