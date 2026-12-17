using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;

namespace Vigilo.App.Ui;

/// <summary>Onaylı tasarımdaki çizgi ikonları (24×24 SVG yolları), WPF Path olarak.</summary>
internal static class Icons
{
    public const string Eye = "M2 12s3.6-7 10-7 10 7 10 7-3.6 7-10 7S2 12 2 12z M15 12a3 3 0 1 1-6 0a3 3 0 1 1 6 0z";
    public const string Copy = "M10 8h8a2 2 0 0 1 2 2v8a2 2 0 0 1-2 2h-8a2 2 0 0 1-2-2v-8a2 2 0 0 1 2-2z M16 8V6a2 2 0 0 0-2-2H6a2 2 0 0 0-2 2v8a2 2 0 0 0 2 2h2";
    public const string Pause = "M9 5v14 M15 5v14";
    public const string Play = "M7 5l12 7-12 7z";
    public const string Check = "M5 12l5 5 9-10";
    public const string History = "M3 12a9 9 0 1 0 3-6.7 M3 4v5h5 M12 7v5l3 2";
    /// <summary>Logo: göz ve içinden geçen nabız çizgisi (tools/logo/make_icon.py B ile aynı biçim).</summary>
    public const string Logo = "M2 12s3.6-7 10-7 10 7 10 7-3.6 7-10 7S2 12 2 12z M3 12h5.5l1.5-3 2 6 1.5-3h7.5";
    public const string Gear = "M12 15a3 3 0 1 0 0-6a3 3 0 0 0 0 6z M19.4 15a1.7 1.7 0 0 0 .3 1.8l.1.1a2 2 0 1 1-2.8 2.8l-.1-.1a1.7 1.7 0 0 0-1.8-.3a1.7 1.7 0 0 0-1 1.5V21a2 2 0 1 1-4 0v-.1a1.7 1.7 0 0 0-1.1-1.5a1.7 1.7 0 0 0-1.8.3l-.1.1a2 2 0 1 1-2.8-2.8l.1-.1a1.7 1.7 0 0 0 .3-1.8a1.7 1.7 0 0 0-1.5-1H3a2 2 0 1 1 0-4h.1a1.7 1.7 0 0 0 1.5-1.1a1.7 1.7 0 0 0-.3-1.8l-.1-.1a2 2 0 1 1 2.8-2.8l.1.1a1.7 1.7 0 0 0 1.8.3H9a1.7 1.7 0 0 0 1-1.5V3a2 2 0 1 1 4 0v.1a1.7 1.7 0 0 0 1 1.5a1.7 1.7 0 0 0 1.8-.3l.1-.1a2 2 0 1 1 2.8 2.8l-.1.1a1.7 1.7 0 0 0-.3 1.8V9a1.7 1.7 0 0 0 1.5 1H21a2 2 0 1 1 0 4h-.1a1.7 1.7 0 0 0-1.5 1z";
    public const string Shield = "M12 3l8 3v6c0 4.5-3.4 8.3-8 9-4.6-.7-8-4.5-8-9V6z M9 12l2 2 4-4";

    // Yol verisi bir kez ayrıştırılır ve dondurulur; panel her açılışta yeniden ayrıştırmaz. Yalnızca UI iş parçacığı.
    private static readonly Dictionary<string, Geometry> Parsed = new(StringComparer.Ordinal);

    public static FrameworkElement Create(string data, Brush stroke, double size, double strokeWidth = 2)
    {
        if (!Parsed.TryGetValue(data, out var geometry))
        {
            geometry = Geometry.Parse(data);
            geometry.Freeze();
            Parsed[data] = geometry;
        }

        var path = new Path
        {
            Data = geometry,
            Stroke = stroke,
            StrokeThickness = strokeWidth,
            StrokeStartLineCap = PenLineCap.Round,
            StrokeEndLineCap = PenLineCap.Round,
            StrokeLineJoin = PenLineJoin.Round,
        };
        var canvas = new Canvas { Width = 24, Height = 24 };
        canvas.Children.Add(path);
        return new Viewbox { Width = size, Height = size, Child = canvas };
    }
}
