using System.Windows.Media;
using Microsoft.Win32;

namespace Vigilo.App.Ui;

/// <summary>Panel renkleri (onaylı tasarımdaki koyu/açık temalar). Windows'un görev çubuğu temasını izler.</summary>
internal sealed record Theme(
    Brush Panel,
    Brush Card,
    Brush Stroke,
    Brush Text,
    Brush Sub,
    Brush Accent,
    Brush Warm,
    Brush Ok,
    Brush Live,
    Brush CopyActive)
{
    public static Theme Dark { get; } = new(
        B(0x20, 0x20, 0x20), B(0x2b, 0x2b, 0x2b), B(0x3a, 0x3a, 0x3a), B(0xf3, 0xf3, 0xf3), B(0xb4, 0xb4, 0xb4),
        B(0x60, 0xa5, 0xfa), B(0xfb, 0xbf, 0x24), B(0x4a, 0xde, 0x80), B(0x22, 0xc5, 0x5e), B(0x2f, 0x3b, 0x4a));

    public static Theme Light { get; } = new(
        B(0xf9, 0xf9, 0xf9), B(0xff, 0xff, 0xff), B(0xe0, 0xe0, 0xe0), B(0x1a, 0x1a, 0x1a), B(0x5c, 0x5c, 0x5c),
        B(0x25, 0x63, 0xeb), B(0xb4, 0x53, 0x09), B(0x15, 0x80, 0x3d), B(0x22, 0xc5, 0x5e), B(0xe3, 0xec, 0xf7));

    public static Theme Current()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            return key?.GetValue("SystemUsesLightTheme") is int light && light == 1 ? Light : Dark;
        }
        catch (System.Security.SecurityException)
        {
            return Dark;
        }
    }

    private static SolidColorBrush B(byte r, byte g, byte b)
    {
        var brush = new SolidColorBrush(Color.FromRgb(r, g, b));
        brush.Freeze();
        return brush;
    }
}
