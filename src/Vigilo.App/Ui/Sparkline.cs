using System.Windows;
using System.Windows.Media;
using Vigilo.Core.Dashboard;

namespace Vigilo.App.Ui;

/// <summary>
/// Mini chart of the last 10 minutes. Drawn with a single StreamGeometry instead of a heavy charting library;
/// redrawn only while the panel is open and the data changes.
/// </summary>
internal sealed class Sparkline : FrameworkElement
{
    private float[] _values = [];
    private int _count;
    private float _min;
    private float _max = 1;
    private Brush _line = Brushes.SteelBlue;
    private Brush _fill = Brushes.Transparent;
    private Pen _pen = new(Brushes.SteelBlue, 1.5);

    public void SetBrush(Brush line)
    {
        if (ReferenceEquals(line, _line))
        {
            return;
        }

        _line = line;
        _pen = new Pen(line, 1.5) { LineJoin = PenLineJoin.Round };
        _pen.Freeze();
        var fill = line.Clone();
        fill.Opacity = 0.16;
        fill.Freeze();
        _fill = fill;
        InvalidateVisual();
    }

    /// <param name="values">Values from oldest to newest (NaN = gap).</param>
    /// <param name="min">Lower bound of the scale; 0 if NaN.</param>
    /// <param name="max">Upper bound of the scale; the largest value if NaN.</param>
    public void SetValues(ReadOnlySpan<float> values, float min, float max)
    {
        if (_values.Length < values.Length)
        {
            _values = new float[values.Length];
        }

        values.CopyTo(_values);
        _count = values.Length;

        float dataMax = float.NaN;
        for (int i = 0; i < _count; i++)
        {
            if (!float.IsNaN(_values[i]) && (float.IsNaN(dataMax) || _values[i] > dataMax))
            {
                dataMax = _values[i];
            }
        }

        _min = float.IsNaN(min) ? 0 : min;
        _max = float.IsNaN(max) ? (float.IsNaN(dataMax) || dataMax <= _min ? _min + 1 : dataMax * 1.1f) : max;
        if (_max <= _min)
        {
            _max = _min + 1;
        }

        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth, h = ActualHeight;
        if (_count < 2 || w <= 0 || h <= 0)
        {
            return;
        }

        var segments = SparklineSegments.Find(_values.AsSpan(0, _count));
        if (segments.Count == 0)
        {
            return;
        }

        var line = new StreamGeometry();
        var area = new StreamGeometry();
        using (var lc = line.Open())
        using (var ac = area.Open())
        {
            foreach (var seg in segments)
            {
                double firstX = seg.Start * w / (_count - 1);
                double lastX = seg.End * w / (_count - 1);
                for (int i = seg.Start; i <= seg.End; i++)
                {
                    double x = i * w / (_count - 1);
                    double norm = Math.Clamp((_values[i] - _min) / (_max - _min), 0, 1);
                    var p = new Point(x, h - 1 - (norm * (h - 2)));
                    if (i == seg.Start)
                    {
                        lc.BeginFigure(p, false, false);
                        ac.BeginFigure(new Point(x, h), true, true);
                        ac.LineTo(p, false, false);
                    }
                    else
                    {
                        lc.LineTo(p, true, true);
                        ac.LineTo(p, false, false);
                    }
                }

                ac.LineTo(new Point(lastX, h), false, false);
                ac.LineTo(new Point(firstX, h), false, false);
            }
        }

        line.Freeze();
        area.Freeze();
        dc.DrawGeometry(_fill, null, area);
        dc.DrawGeometry(null, _pen, line);
    }
}
