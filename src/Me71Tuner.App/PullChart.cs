using System.Globalization;
using System.Windows;
using System.Windows.Media;

namespace Me71Tuner.App;

/// <summary>One line on the chart. Left-axis series share one scale, right-axis series another.</summary>
public sealed record ChartSeries(string Name, Color Color, IReadOnlyList<double> Values, bool RightAxis);

/// <summary>A plain line chart over time: boost (left axis) and duty / PID terms (right axis) for one pull.</summary>
public sealed class PullChart : FrameworkElement
{
    private const double Left = 56, Right = 56, Top = 24, Bottom = 28;

    private IReadOnlyList<double> _time = [];
    private IReadOnlyList<ChartSeries> _series = [];
    private string _leftUnit = "", _rightUnit = "";

    public void Show(IReadOnlyList<double> time, IReadOnlyList<ChartSeries> series, string leftUnit, string rightUnit)
    {
        _time = time;
        _series = series;
        _leftUnit = leftUnit;
        _rightUnit = rightUnit;
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        var w = ActualWidth;
        var h = ActualHeight;
        dc.DrawRectangle(ChartColors.Background, null, new Rect(0, 0, w, h));
        if (_time.Count < 2 || w < Left + Right + 20 || h < Top + Bottom + 20)
        {
            Text(dc, "Pick a pull to see boost, N75 duty and the PID terms over time.", 8, 8, ChartColors.Subtle, false);
            return;
        }
        var plot = new Rect(Left, Top, w - Left - Right, h - Top - Bottom);
        var (lMin, lMax) = Range(_series.Where(s => !s.RightAxis));
        var (rMin, rMax) = Range(_series.Where(s => s.RightAxis));
        var t0 = _time[0];
        var t1 = _time[^1];
        if (t1 <= t0)
        {
            t1 = t0 + 1;
        }

        var grid = new Pen(ChartColors.Grid, 1);
        var axis = new Pen(ChartColors.Axis, 1);
        for (var i = 0; i <= 5; i++)
        {
            var y = plot.Bottom - (plot.Height * i / 5);
            dc.DrawLine(grid, new Point(plot.Left, y), new Point(plot.Right, y));
            Text(dc, Fmt(lMin + ((lMax - lMin) * i / 5)), plot.Left - 4, y - 7, ChartColors.Text, true);
            if (rMax > rMin)
            {
                Text(dc, Fmt(rMin + ((rMax - rMin) * i / 5)), plot.Right + 4, y - 7, ChartColors.Text, false);
            }
        }
        for (var i = 0; i <= 6; i++)
        {
            var x = plot.Left + (plot.Width * i / 6);
            Text(dc, (t0 + ((t1 - t0) * i / 6)).ToString("0.0", CultureInfo.CurrentCulture) + " s", x - 14, plot.Bottom + 6, ChartColors.Text, false);
        }
        dc.DrawRectangle(null, axis, plot);
        Text(dc, _leftUnit, 4, 4, ChartColors.Text, false);
        Text(dc, _rightUnit, w - Right + 4, 4, ChartColors.Text, false);

        var legendX = Left + 40;
        foreach (var s in _series)
        {
            var (min, max) = s.RightAxis ? (rMin, rMax) : (lMin, lMax);
            var pen = new Pen(new SolidColorBrush(s.Color), 1.6);
            var geometry = new StreamGeometry();
            using (var ctx = geometry.Open())
            {
                var started = false;
                for (var i = 0; i < _time.Count && i < s.Values.Count; i++)
                {
                    var v = s.Values[i];
                    if (double.IsNaN(v))
                    {
                        started = false;
                        continue;
                    }
                    var p = new Point(plot.Left + ((_time[i] - t0) / (t1 - t0) * plot.Width),
                        plot.Bottom - ((v - min) / (max - min) * plot.Height));
                    if (!started)
                    {
                        ctx.BeginFigure(p, false, false);
                        started = true;
                    }
                    else
                    {
                        ctx.LineTo(p, true, false);
                    }
                }
            }
            geometry.Freeze();
            dc.DrawGeometry(null, pen, geometry);
            dc.DrawLine(new Pen(new SolidColorBrush(s.Color), 3), new Point(legendX, 12), new Point(legendX + 14, 12));
            legendX += 18 + Text(dc, s.Name + (s.RightAxis ? " (right)" : ""), legendX + 18, 4, ChartColors.Text, false) + 14;
        }
    }

    private static (double Min, double Max) Range(IEnumerable<ChartSeries> series)
    {
        var values = series.SelectMany(s => s.Values).Where(v => !double.IsNaN(v)).ToList();
        if (values.Count == 0)
        {
            return (0, 1);
        }
        var min = values.Min();
        var max = values.Max();
        var pad = Math.Max((max - min) * 0.05, 1);
        return (min - pad, max + pad);
    }

    private static string Fmt(double v) => Math.Abs(v) >= 100 ? v.ToString("0", CultureInfo.CurrentCulture) : v.ToString("0.#", CultureInfo.CurrentCulture);

    private double Text(DrawingContext dc, string text, double x, double y, Brush brush, bool alignRight)
    {
        var ft = new FormattedText(text, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, new Typeface("Segoe UI"), 11, brush,
            VisualTreeHelper.GetDpi(this).PixelsPerDip);
        dc.DrawText(ft, new Point(alignRight ? x - ft.Width : x, y));
        return ft.Width;
    }
}
