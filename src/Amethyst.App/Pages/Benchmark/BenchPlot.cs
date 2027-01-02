using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace Amethyst.App.Pages.Benchmark;

public enum PlotKind { Line, Bars, Points }

/// <summary>
/// One series against one axis that starts at zero. Pointing at it shows the exact value. Thousands of points are drawn as the range within each
/// pixel, so a single long frame is never lost.
/// </summary>
public sealed class BenchPlot : FrameworkElement
{
    private const double Left = 64, Bottom = 26, Above = 8;
    private readonly IReadOnlyList<double> _x, _y;
    private readonly IReadOnlyList<string>? _labels;
    private readonly PlotKind _kind;
    private readonly Func<double, string> _value, _position;
    private readonly double _top;
    private double _pointer = -1;

    /// <param name="labels">Names of the positions, for values that aren't along a continuous scale.</param>
    /// <param name="position">How a position reads, for the axis and when pointing at a value.</param>
    public BenchPlot(IReadOnlyList<double> x, IReadOnlyList<double> y, PlotKind kind, Func<double, string> value, Func<double, string> position, IReadOnlyList<string>? labels = null)
    {
        (_x, _y, _kind, _value, _position, _labels) = (x, y, kind, value, position, labels);
        _top = Nice(y.Count == 0 ? 1 : y.Max());
        Height = 160;
        MouseMove += (_, e) => { _pointer = e.GetPosition(this).X; InvalidateVisual(); };
        MouseLeave += (_, _) => { _pointer = -1; InvalidateVisual(); };
    }

    /// <summary>The next of 1, 1.5, 2, 3, 4, 5, 6, 8 and 10 times a power of ten.</summary>
    private static double Nice(double v)
    {
        if (v <= 0 || !double.IsFinite(v)) return 1;
        var unit = Math.Pow(10, Math.Floor(Math.Log10(v)));
        foreach (var m in new[] { 1, 1.5, 2, 3, 4, 5, 6, 8, 10 }) if (v <= m * unit * 1.0001) return m * unit;
        return 10 * unit;
    }

    private FormattedText Text(string s, string brush, double size = 11) => new(s, CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
        new Typeface((FontFamily)Application.Current.Resources["Font.Ui"], FontStyles.Normal, FontWeights.Normal, FontStretches.Normal), size, Brushes2.Get(brush), VisualTreeHelper.GetDpi(this).PixelsPerDip);

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth - Left, h = ActualHeight - Bottom - Above;
        if (w < 40 || _y.Count == 0) return;
        dc.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, ActualWidth, ActualHeight));
        double Y(double v) => Above + h - Math.Clamp(v / _top, 0, 1) * h;
        var grid = new Pen(Brushes2.Get("Border"), 1);
        foreach (var part in new[] { 0, 0.5, 1 })
        {
            var y = Math.Round(Y(part * _top)) + 0.5;
            dc.DrawLine(grid, new(Left, y), new(Left + w, y));
            var t = Text(_value(part * _top), "Text.Muted");
            dc.DrawText(t, new(Left - 8 - t.Width, y - t.Height / 2));
        }
        double min = _x[0], max = _x[^1], slot = w / _y.Count;
        double X(int i) => _kind == PlotKind.Bars ? Left + (i + 0.5) * slot : _x.Count == 1 ? Left + w / 2 : Left + 4 + (_x[i] - min) / (max - min is > 0 and var d ? d : 1) * (w - 8);
        string At(int i) => _labels?[i] ?? _position(_x[i]);

        // Labels below, as many as fit without touching.
        var last = double.NegativeInfinity;
        var every = _kind == PlotKind.Line && _labels == null ? Math.Max(1, (_x.Count - 1) / 6) : 1;
        for (var i = 0; i < _x.Count; i += every)
        {
            var t = Text(At(i), "Text.Muted");
            var x = Math.Clamp(X(i) - t.Width / 2, 0, Math.Max(0, ActualWidth - t.Width));
            if (x < last + 10) continue;
            dc.DrawText(t, new(x, Above + h + 10));
            last = x + t.Width;
        }

        switch (_kind)
        {
            case PlotKind.Bars:
                var bar = Math.Clamp(slot - 2, 1, 44);
                for (var i = 0; i < _y.Count; i++)
                {
                    var top = Y(_y[i]);
                    // Rounded at the value, square on the axis.
                    var r = Math.Min(4, Math.Min(bar / 2, Above + h - top));
                    dc.PushClip(new RectangleGeometry(new Rect(Left, 0, w, Above + h)));
                    dc.DrawRoundedRectangle(Brushes2.Accent, null, new Rect(X(i) - bar / 2, top, bar, Above + h - top + r), r, r);
                    dc.Pop();
                }
                break;
            default:
                dc.DrawGeometry(null, new Pen(Brushes2.Accent, _y.Count > 2000 ? 1 : 2) { LineJoin = PenLineJoin.Round }, Line(X, Y, w));
                if (_kind == PlotKind.Points) for (var i = 0; i < _y.Count; i++) dc.DrawEllipse(Brushes2.Accent, new Pen(Brushes2.Get("Bg.Surface"), 2), new(X(i), Y(_y[i])), 5, 5);
                break;
        }

        if (_pointer < Left) return;
        var hit = _kind == PlotKind.Bars ? Math.Clamp((int)((_pointer - Left) / slot), 0, _y.Count - 1) : Nearest(min + (_pointer - Left - 4) / (w - 8) * (max - min));
        // Where many values share a pixel, the highest is the one that can be seen.
        for (int i = hit, n = (int)(_y.Count / w / 2); i <= Math.Min(_y.Count - 1, hit + n); i++) if (_y[i] > _y[hit]) hit = i;
        var p = new Point(X(hit), Y(_y[hit]));
        dc.DrawLine(new Pen(Brushes2.Get("Border.Strong"), 1), new(p.X, Above), new(p.X, Above + h));
        if (_kind != PlotKind.Bars) dc.DrawEllipse(Brushes2.Accent, new Pen(Brushes2.Get("Bg.Surface"), 2), p, 5, 5);
        var tip = Text($"{_value(_y[hit])}   {At(hit)}", "Text.Strong", 12);
        var at = Math.Clamp(p.X + 10 + tip.Width + 12 > ActualWidth ? p.X - tip.Width - 22 : p.X + 10, 0, Math.Max(0, ActualWidth - tip.Width - 12));
        dc.DrawRoundedRectangle(Brushes2.Get("Bg.Raised"), new Pen(Brushes2.Get("Border.Strong"), 1), new Rect(at, Above, tip.Width + 12, tip.Height + 6), 4, 4);
        dc.DrawText(tip, new(at + 6, Above + 3));
    }

    private int Nearest(double x)
    {
        int low = 0, high = _x.Count - 1;
        while (high - low > 1) { var mid = (low + high) / 2; if (_x[mid] < x) low = mid; else high = mid; }
        return Math.Abs(_x[low] - x) <= Math.Abs(_x[high] - x) ? low : high;
    }

    private StreamGeometry Line(Func<int, double> x, Func<double, double> y, double width)
    {
        var g = new StreamGeometry();
        using (var c = g.Open())
        {
            c.BeginFigure(new(x(0), y(_y[0])), false, false);
            if (_y.Count <= width * 2) for (var i = 1; i < _y.Count; i++) c.LineTo(new(x(i), y(_y[i])), true, true);
            else
                for (var i = 0; i < _y.Count;)
                {
                    var pixel = (int)x(i);
                    double low = _y[i], high = _y[i];
                    for (; i < _y.Count && (int)x(i) == pixel; i++) { low = Math.Min(low, _y[i]); high = Math.Max(high, _y[i]); }
                    c.LineTo(new(pixel + 0.5, y(low)), true, true);
                    c.LineTo(new(pixel + 0.5, y(high)), true, true);
                }
        }
        g.Freeze();
        return g;
    }
}
