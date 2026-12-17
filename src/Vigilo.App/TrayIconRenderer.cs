using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using Vigilo.Core.Dashboard;

namespace Vigilo.App;

/// <summary>
/// Draws the tray icon: the value on a colored rounded square. A new icon is created only when the text or level
/// changes; the previous icon's GDI handle is released (no leak).
/// </summary>
internal sealed class TrayIconRenderer : IDisposable
{
    private readonly int _size;
    private Icon? _current;
    private nint _currentHandle;
    private string? _lastText;
    private IndicatorLevel _lastLevel;
    private (Icon? Icon, nint Handle) _pendingRelease;

    // Drawing objects are created once; they are not reallocated as the icon changes.
    private readonly Font _font2;
    private readonly Font _font3;
    private readonly StringFormat _format = new() { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };

    public TrayIconRenderer()
    {
        int metric = NativeMethods.GetSystemMetrics(NativeMethods.SmCxSmIcon);
        _size = metric > 0 ? metric : 16;
        _font2 = new Font("Segoe UI", _size * 0.68f, FontStyle.Bold, GraphicsUnit.Pixel);
        _font3 = new Font("Segoe UI", _size * 0.50f, FontStyle.Bold, GraphicsUnit.Pixel);
    }

    /// <summary>Creates a new icon if needed. Returns null if nothing changed.</summary>
    public Icon? Render(string text, IndicatorLevel level)
    {
        if (_current is not null && text == _lastText && level == _lastLevel)
        {
            return null;
        }

        var (background, foreground) = Colors(level);
        using var bitmap = new Bitmap(_size, _size, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(bitmap))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
            g.Clear(Color.Transparent);
            float radius = _size * 0.18f;
            using (var path = RoundedRect(new RectangleF(0, _size * 0.08f, _size, _size * 0.84f), radius))
            using (var brush = new SolidBrush(background))
            {
                g.FillPath(brush, path);
            }

            using var textBrush = new SolidBrush(foreground);
            g.DrawString(text, text.Length >= 3 ? _font3 : _font2, textBrush, new RectangleF(-1, 0, _size + 2, _size + 1), _format);
        }

        nint handle = bitmap.GetHicon();
        var icon = Icon.FromHandle(handle);

        // The previous icon is released after the tray has taken the new one (Release).
        _pendingRelease = (_current, _currentHandle);
        _current = icon;
        _currentHandle = handle;
        _lastText = text;
        _lastLevel = level;
        return icon;
    }

    /// <summary>Called after the tray has been given the new icon; destroys the old GDI handle.</summary>
    public void ReleasePrevious()
    {
        var (icon, handle) = _pendingRelease;
        _pendingRelease = default;
        icon?.Dispose();
        if (handle != 0)
        {
            NativeMethods.DestroyIcon(handle);
        }
    }

    public void Dispose()
    {
        ReleasePrevious();
        _current?.Dispose();
        if (_currentHandle != 0)
        {
            NativeMethods.DestroyIcon(_currentHandle);
        }

        _current = null;
        _currentHandle = 0;
        _font2.Dispose();
        _font3.Dispose();
        _format.Dispose();
    }

    internal static (Color Background, Color Foreground) Colors(IndicatorLevel level) => level switch
    {
        IndicatorLevel.Normal => (Color.FromArgb(0x16, 0xa3, 0x4a), Color.White),
        IndicatorLevel.Hot => (Color.FromArgb(0xf5, 0x9e, 0x0b), Color.FromArgb(0x1a, 0x1a, 0x1a)),
        IndicatorLevel.Critical => (Color.FromArgb(0xdc, 0x26, 0x26), Color.White),
        _ => (Color.FromArgb(0x6b, 0x72, 0x80), Color.White),
    };

    private static GraphicsPath RoundedRect(RectangleF r, float radius)
    {
        float d = radius * 2;
        var path = new GraphicsPath();
        path.AddArc(r.X, r.Y, d, d, 180, 90);
        path.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        path.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }
}
