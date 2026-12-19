using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;

namespace Me71Tuner.App;

/// <summary>Shared colors for the app's charts, matching the dark theme.</summary>
public static class ChartColors
{
    public static readonly Brush Background = Frozen(Color.FromRgb(0x1F, 0x22, 0x27));
    public static readonly Brush Grid = Frozen(Color.FromRgb(0x33, 0x38, 0x40));
    public static readonly Brush Axis = Frozen(Color.FromRgb(0x5A, 0x61, 0x6B));
    public static readonly Brush Text = Frozen(Color.FromRgb(0xE4, 0xE6, 0xEA));
    public static readonly Brush Subtle = Frozen(Color.FromRgb(0x9A, 0xA1, 0xAC));
    public static readonly Brush Accent = Frozen(Color.FromRgb(0x4E, 0xA1, 0xFF));
    public static readonly Brush Stock = Frozen(Color.FromRgb(0x8A, 0x90, 0x99));
    public static readonly Brush Highlight = Frozen(Color.FromRgb(0xFF, 0xD1, 0x66));

    /// <summary>Blue (low) through teal, green and amber to red (high). t is 0..1.</summary>
    public static Color Heat(double t, byte alpha = 255)
    {
        if (double.IsNaN(t))
        {
            t = 0;
        }
        t = Math.Clamp(t, 0, 1);
        Color[] stops =
        [
            Color.FromRgb(0x2B, 0x5C, 0xD6),
            Color.FromRgb(0x1F, 0xA6, 0xB8),
            Color.FromRgb(0x3C, 0xB8, 0x5A),
            Color.FromRgb(0xE3, 0xB3, 0x2B),
            Color.FromRgb(0xE0, 0x4B, 0x3A),
        ];
        var pos = t * (stops.Length - 1);
        var i = Math.Min((int)pos, stops.Length - 2);
        var f = pos - i;
        var a = stops[i];
        var b = stops[i + 1];
        return Color.FromArgb(alpha, (byte)(a.R + ((b.R - a.R) * f)), (byte)(a.G + ((b.G - a.G) * f)), (byte)(a.B + ((b.B - a.B) * f)));
    }

    private static Brush Frozen(Color c)
    {
        var b = new SolidColorBrush(c);
        b.Freeze();
        return b;
    }
}

public enum MapGraphMode
{
    Surface,
    Lines,
}

/// <summary>
/// Graph of the selected map. One-row maps and curves are drawn as a line (yours over stock, dashed). Two-axis maps
/// are drawn as a 3D surface colored by value that you rotate by dragging (double-click resets the view), or as one
/// line per row. Cells picked in the table are marked.
/// </summary>
public sealed class MapGraph : FrameworkElement
{
    private double[,]? _values;
    private double[,]? _stock;
    private IReadOnlyList<double> _x = [];
    private IReadOnlyList<double> _y = [];
    private string _title = "";
    private string _units = "";
    private string _xUnits = "";
    private string _yUnits = "";
    private HashSet<(int Row, int Col)> _marked = [];
    private double _yaw = -35;
    private double _pitch = 30;
    private Point? _dragFrom;
    private (int Row, int Col, Point At)? _hover;
    private List<(int Row, int Col, Point At)> _hitPoints = [];
    private double[,]? _overlay;
    private string _overlayLabel = "";
    private int[,]? _trace;
    private IReadOnlyList<(int Row, int Col, double Weight)>? _live;
    private (int Row, int Col)? _dragging;
    private Rect _plot;
    private (double Min, double Max) _plotRange;

    /// <summary>Called when a point is dragged to a new value on a line graph (row, column, value).</summary>
    public Action<int, int, double>? PointDragged { get; set; }

    /// <summary>A second set of values drawn dashed over the map (another map or a compare file), or null.</summary>
    public void SetOverlay(double[,]? values, string label)
    {
        _overlay = values is not null && _values is not null && values.GetLength(0) == Rows && values.GetLength(1) == Cols ? values : null;
        _overlayLabel = label;
        InvalidateVisual();
    }

    /// <summary>Logged samples per cell, drawn as circles sized by count, or null.</summary>
    /// <summary>Live view: rings on the cells the engine is using right now (bigger = counts more).</summary>
    public void SetLive(IReadOnlyList<(int Row, int Col, double Weight)>? cells)
    {
        _live = cells;
        InvalidateVisual();
    }

    public void SetTrace(int[,]? hits)
    {
        _trace = hits is not null && _values is not null && hits.GetLength(0) == Rows && hits.GetLength(1) == Cols ? hits : null;
        InvalidateVisual();
    }

    public MapGraphMode Mode { get; set; } = MapGraphMode.Surface;

    public MapGraph()
    {
        ClipToBounds = true;
        Focusable = false;
        Cursor = Cursors.Hand;
    }

    public void Show(string title, double[,] values, double[,] stock, IReadOnlyList<double> x, IReadOnlyList<double> y, string units, string xUnits, string yUnits)
    {
        _title = title;
        _values = values;
        _stock = stock;
        _x = x;
        _y = y;
        _units = units;
        _xUnits = xUnits;
        _yUnits = yUnits;
        _marked = [];
        _hover = null;
        _overlay = null;
        _trace = null;
        _dragging = null;
        InvalidateVisual();
    }

    public void Clear()
    {
        _values = null;
        _stock = null;
        _overlay = null;
        _trace = null;
        InvalidateVisual();
    }

    /// <summary>Updates one cell after an edit, without rebuilding.</summary>
    public void SetCell(int row, int col, double value)
    {
        if (_values is not null && row < _values.GetLength(0) && col < _values.GetLength(1))
        {
            _values[row, col] = value;
            InvalidateVisual();
        }
    }

    public void Mark(IEnumerable<(int Row, int Col)> cells)
    {
        _marked = cells.ToHashSet();
        InvalidateVisual();
    }

    private int Rows => _values?.GetLength(0) ?? 0;

    private int Cols => _values?.GetLength(1) ?? 0;

    private bool IsCurve => Rows == 1 || Cols == 1;

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        if (e.ClickCount == 2)
        {
            _yaw = -35;
            _pitch = 30;
            InvalidateVisual();
            return;
        }
        var at = e.GetPosition(this);
        if ((IsCurve || Mode == MapGraphMode.Lines) && PointDragged is not null && _hover is { } hv && (hv.At - at).Length < 14)
        {
            _dragging = (hv.Row, hv.Col);
            CaptureMouse();
            return;
        }
        _dragFrom = at;
        CaptureMouse();
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        if (_dragging is { } d && _values is not null)
        {
            _dragging = null;
            ReleaseMouseCapture();
            PointDragged?.Invoke(d.Row, d.Col, _values[d.Row, d.Col]);
            return;
        }
        _dragFrom = null;
        ReleaseMouseCapture();
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        var p = e.GetPosition(this);
        if (_dragging is { } drag && _values is not null && _plot.Height > 0)
        {
            var (min, max) = _plotRange;
            var y = Math.Clamp(p.Y, _plot.Top, _plot.Bottom);
            _values[drag.Row, drag.Col] = min + ((_plot.Bottom - y) / _plot.Height * (max - min));
            InvalidateVisual();
            return;
        }
        if (_dragFrom is { } from && !(IsCurve || Mode == MapGraphMode.Lines))
        {
            _yaw += (p.X - from.X) * 0.5;
            _pitch = Math.Clamp(_pitch + ((p.Y - from.Y) * 0.4), 5, 85);
            _dragFrom = p;
            InvalidateVisual();
            return;
        }
        var nearest = _hitPoints.Count == 0 ? ((int, int, Point)?)null : _hitPoints.MinBy(h => (h.At - p).LengthSquared);
        var next = nearest is { } n && (n.Item3 - p).Length < 14 ? nearest : null;
        if (next != _hover)
        {
            _hover = next;
            InvalidateVisual();
        }
    }

    protected override void OnMouseLeave(MouseEventArgs e)
    {
        _hover = null;
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        var w = ActualWidth;
        var h = ActualHeight;
        dc.DrawRectangle(ChartColors.Background, null, new Rect(0, 0, w, h));
        _hitPoints = [];
        if (_values is null || Rows == 0 || Cols == 0 || w < 120 || h < 90)
        {
            Text(dc, "Pick a map to see its graph.", 10, 10, ChartColors.Subtle, 12);
            return;
        }
        if (Rows == 1 && Cols == 1)
        {
            Text(dc, $"{_title}: a single value ({Fmt(_values[0, 0])} {_units}), nothing to graph.", 10, 10, ChartColors.Subtle, 12);
            return;
        }
        if (IsCurve || Mode == MapGraphMode.Lines)
        {
            DrawLines(dc, w, h);
        }
        else
        {
            DrawSurface(dc, w, h);
        }
        if (_live is { } live)
        {
            var livePen = new Pen(new SolidColorBrush(Color.FromRgb(0x3D, 0xF5, 0x8A)), 2.5);
            foreach (var (r, c, weight) in live)
            {
                foreach (var hit in _hitPoints.Where(p => p.Row == r && p.Col == c))
                {
                    var radius = 5 + (9 * weight);
                    dc.DrawEllipse(new SolidColorBrush(Color.FromArgb((byte)(60 + (140 * weight)), 0x3D, 0xF5, 0x8A)), livePen, hit.At, radius, radius);
                }
            }
        }
        if (_hover is { } hv)
        {
            var v = _values[hv.Row, hv.Col];
            var s = _stock![hv.Row, hv.Col];
            var label = $"{(Rows > 1 ? $"{_yUnits} {Fmt(AxisAt(_y, hv.Row))}, " : "")}{(Cols > 1 ? $"{_xUnits} {Fmt(AxisAt(_x, hv.Col))}" : "")}: {Fmt(v)} {_units}"
                + (Math.Abs(v - s) > 1e-9 ? $"  (stock {Fmt(s)})" : "");
            var ft = Format(label, ChartColors.Text, 12);
            var box = new Rect(Math.Min(hv.At.X + 10, w - ft.Width - 16), Math.Max(hv.At.Y - 30, 4), ft.Width + 12, ft.Height + 6);
            dc.DrawRoundedRectangle(new SolidColorBrush(Color.FromArgb(235, 0x2E, 0x32, 0x38)), new Pen(ChartColors.Axis, 1), box, 4, 4);
            dc.DrawText(ft, new Point(box.X + 6, box.Y + 3));
            dc.DrawEllipse(ChartColors.Highlight, null, hv.At, 4, 4);
        }
    }

    private void DrawLines(DrawingContext dc, double w, double h)
    {
        const double left = 58, right = 16, top = 28, bottom = 34;
        var plot = new Rect(left, top, Math.Max(10, w - left - right), Math.Max(10, h - top - bottom));
        // Along the longer axis: a curve's points, or each row's columns.
        var alongColumns = Rows == 1 || (Cols > 1 && Mode == MapGraphMode.Lines);
        var count = alongColumns ? Cols : Rows;
        var lines = alongColumns ? Rows : Cols;
        var axis = alongColumns ? _x : _y;
        var axisUnits = alongColumns ? _xUnits : _yUnits;
        double AxisValue(int i) => axis.Count > i && !double.IsNaN(axis[i]) ? axis[i] : i;
        double Value(double[,] m, int line, int i) => alongColumns ? m[line, i] : m[i, line];

        var (min, max) = _dragging is not null ? _plotRange : Range(includeStock: true);
        _plot = plot;
        _plotRange = (min, max);
        var a0 = Enumerable.Range(0, count).Min(AxisValue);
        var a1 = Enumerable.Range(0, count).Max(AxisValue);
        if (a1 <= a0)
        {
            a1 = a0 + 1;
        }
        Point P(int i, double v) => new(plot.Left + ((AxisValue(i) - a0) / (a1 - a0) * plot.Width), plot.Bottom - ((v - min) / (max - min) * plot.Height));

        var gridPen = new Pen(ChartColors.Grid, 1);
        for (var k = 0; k <= 5; k++)
        {
            var y = plot.Bottom - (plot.Height * k / 5);
            dc.DrawLine(gridPen, new Point(plot.Left, y), new Point(plot.Right, y));
            Text(dc, Fmt(min + ((max - min) * k / 5)), 4, y - 8, ChartColors.Subtle, 11, rightAlignTo: plot.Left - 6);
        }
        var ticks = Math.Min(count, 12);
        for (var k = 0; k < ticks; k++)
        {
            var i = ticks == 1 ? 0 : (int)Math.Round((double)k * (count - 1) / (ticks - 1));
            var x = P(i, min).X;
            dc.DrawLine(gridPen, new Point(x, plot.Top), new Point(x, plot.Bottom));
            Text(dc, Fmt(AxisValue(i)), x - 14, plot.Bottom + 6, ChartColors.Subtle, 11);
        }
        dc.DrawRectangle(null, new Pen(ChartColors.Axis, 1), plot);
        Text(dc, $"{_title}   {_units}   vs {axisUnits}", plot.Left, 6, ChartColors.Text, 12);

        var stockPen = new Pen(ChartColors.Stock, 1.2) { DashStyle = DashStyles.Dash };
        if (_overlay is { } overlay)
        {
            var overlayPen = new Pen(ChartColors.Highlight, 1.4) { DashStyle = DashStyles.DashDot };
            for (var line = 0; line < lines; line++)
            {
                DrawPolyline(dc, overlayPen, Enumerable.Range(0, count).Select(i => P(i, Value(overlay, line, i))));
            }
        }
        if (_trace is { } trace)
        {
            var maxHits = Math.Max(1, trace.Cast<int>().Max());
            for (var line = 0; line < lines; line++)
            {
                for (var i = 0; i < count; i++)
                {
                    var (r, c) = alongColumns ? (line, i) : (i, line);
                    if (trace[r, c] > 0)
                    {
                        var radius = 3 + (9 * Math.Sqrt((double)trace[r, c] / maxHits));
                        dc.DrawEllipse(new SolidColorBrush(Color.FromArgb(70, 0xFF, 0xFF, 0xFF)), new Pen(ChartColors.Text, 0.8), P(i, _values![r, c]), radius, radius);
                    }
                }
            }
        }
        for (var line = 0; line < lines; line++)
        {
            var color = lines == 1 ? ((SolidColorBrush)ChartColors.Accent).Color : ChartColors.Heat(lines == 1 ? 0.5 : (double)line / (lines - 1));
            var differs = Enumerable.Range(0, count).Any(i => Math.Abs(Value(_values!, line, i) - Value(_stock!, line, i)) > 1e-9);
            if (differs)
            {
                DrawPolyline(dc, stockPen, Enumerable.Range(0, count).Select(i => P(i, Value(_stock!, line, i))));
            }
            var pen = new Pen(new SolidColorBrush(color), lines == 1 ? 2.2 : 1.6);
            DrawPolyline(dc, pen, Enumerable.Range(0, count).Select(i => P(i, Value(_values!, line, i))));
            for (var i = 0; i < count; i++)
            {
                var (r, c) = alongColumns ? (line, i) : (i, line);
                var p = P(i, _values![r, c]);
                _hitPoints.Add((r, c, p));
                if (_marked.Contains((r, c)))
                {
                    dc.DrawEllipse(ChartColors.Highlight, null, p, 4.5, 4.5);
                }
                else if (count <= 40)
                {
                    dc.DrawEllipse(new SolidColorBrush(color), null, p, 2.2, 2.2);
                }
            }
        }
        if (lines > 1)
        {
            var otherUnits = alongColumns ? _yUnits : _xUnits;
            var other = alongColumns ? _y : _x;
            Text(dc, $"one line per {otherUnits} ({Fmt(AxisAt(other, 0))} blue to {Fmt(AxisAt(other, lines - 1))} red); dashed = stock",
                plot.Right - 330, 6, ChartColors.Subtle, 11);
        }
        else
        {
            Text(dc, "dashed = stock" + (PointDragged is not null ? ", drag a point to change it" : ""), plot.Right - 230, 6, ChartColors.Subtle, 11);
        }
        if (_overlay is not null)
        {
            Text(dc, "dash-dot (yellow) = " + _overlayLabel, plot.Left + 4, plot.Top + 4, ChartColors.Highlight, 11);
        }
        if (_trace is not null)
        {
            Text(dc, "circles = logged samples", plot.Left + 4, plot.Top + 20, ChartColors.Text, 11);
        }
    }

    private void DrawSurface(DrawingContext dc, double w, double h)
    {
        var (min, max) = Range(includeStock: false);
        if (_overlay is { } ov)
        {
            var o = ov.Cast<double>().Where(v => !double.IsNaN(v)).ToList();
            if (o.Count > 0)
            {
                min = Math.Min(min, o.Min());
                max = Math.Max(max, o.Max());
            }
        }
        var yaw = _yaw * Math.PI / 180;
        var pitch = _pitch * Math.PI / 180;
        var scale = Math.Min(w, h - 30) * 0.42;
        var center = new Point(w / 2, (h / 2) + 18);

        // Normalised cube: x and y from -1 to 1 by index, z from -0.6 to 0.6 by value.
        (Point P, double Depth) Project(double nx, double ny, double nz)
        {
            var x1 = (nx * Math.Cos(yaw)) - (ny * Math.Sin(yaw));
            var y1 = (nx * Math.Sin(yaw)) + (ny * Math.Cos(yaw));
            var sy = (y1 * Math.Sin(pitch)) - (nz * Math.Cos(pitch));
            var depth = (y1 * Math.Cos(pitch)) + (nz * Math.Sin(pitch));
            return (new Point(center.X + (x1 * scale), center.Y + (sy * scale)), depth);
        }
        double Nx(int c) => Cols == 1 ? 0 : -1 + (2.0 * c / (Cols - 1));
        double Ny(int r) => Rows == 1 ? 0 : -1 + (2.0 * r / (Rows - 1));
        double Nz(double v) => -0.6 + (1.2 * (v - min) / (max - min));
        double T(double v) => (v - min) / (max - min);

        // Floor grid and axis labels.
        var floorPen = new Pen(ChartColors.Grid, 1);
        for (var c = 0; c < Cols; c++)
        {
            dc.DrawLine(floorPen, Project(Nx(c), -1, -0.6).P, Project(Nx(c), 1, -0.6).P);
        }
        for (var r = 0; r < Rows; r++)
        {
            dc.DrawLine(floorPen, Project(-1, Ny(r), -0.6).P, Project(1, Ny(r), -0.6).P);
        }
        var xStep = Math.Max(1, Cols / 6);
        for (var c = 0; c < Cols; c += xStep)
        {
            var p = Project(Nx(c), 1.12, -0.6).P;
            Text(dc, Fmt(AxisAt(_x, c)), p.X - 12, p.Y - 6, ChartColors.Subtle, 10);
        }
        var yStep = Math.Max(1, Rows / 6);
        for (var r = 0; r < Rows; r += yStep)
        {
            var p = Project(1.14, Ny(r), -0.6).P;
            Text(dc, Fmt(AxisAt(_y, r)), p.X - 4, p.Y - 6, ChartColors.Subtle, 10);
        }
        var xl = Project(0, 1.3, -0.6).P;
        Text(dc, _xUnits, xl.X - 20, xl.Y, ChartColors.Text, 11);
        var yl = Project(1.35, 0, -0.6).P;
        Text(dc, _yUnits, yl.X, yl.Y, ChartColors.Text, 11);

        // Quads back to front.
        var quads = new List<(double Depth, Point[] Pts, double T, bool Marked)>();
        for (var r = 0; r < Rows - 1; r++)
        {
            for (var c = 0; c < Cols - 1; c++)
            {
                var corners = new[] { (r, c), (r, c + 1), (r + 1, c + 1), (r + 1, c) };
                var projected = corners.Select(k => Project(Nx(k.Item2), Ny(k.Item1), Nz(_values![k.Item1, k.Item2]))).ToArray();
                var avg = corners.Average(k => _values![k.Item1, k.Item2]);
                quads.Add((projected.Average(p => p.Depth), projected.Select(p => p.P).ToArray(), T(avg), corners.Any(k => _marked.Contains(k))));
            }
        }
        var edge = new Pen(new SolidColorBrush(Color.FromArgb(110, 10, 12, 16)), 0.8);
        var markedPen = new Pen(ChartColors.Highlight, 1.6);
        foreach (var q in quads.OrderBy(q => q.Depth))
        {
            var g = new StreamGeometry();
            using (var ctx = g.Open())
            {
                ctx.BeginFigure(q.Pts[0], true, true);
                ctx.PolyLineTo(q.Pts.Skip(1).ToList(), true, true);
            }
            g.Freeze();
            dc.DrawGeometry(new SolidColorBrush(ChartColors.Heat(q.T, 235)), q.Marked ? markedPen : edge, g);
        }
        if (_overlay is { } overlay)
        {
            var overlayPen = new Pen(ChartColors.Highlight, 1.1);
            for (var r = 0; r < Rows; r++)
            {
                for (var c = 0; c < Cols; c++)
                {
                    var p = Project(Nx(c), Ny(r), Nz(overlay[r, c])).P;
                    if (c + 1 < Cols)
                    {
                        dc.DrawLine(overlayPen, p, Project(Nx(c + 1), Ny(r), Nz(overlay[r, c + 1])).P);
                    }
                    if (r + 1 < Rows)
                    {
                        dc.DrawLine(overlayPen, p, Project(Nx(c), Ny(r + 1), Nz(overlay[r + 1, c])).P);
                    }
                }
            }
            Text(dc, "yellow wireframe = " + _overlayLabel, 10, 40, ChartColors.Highlight, 10);
        }
        var maxTrace = _trace is null ? 1 : Math.Max(1, _trace.Cast<int>().Max());
        for (var r = 0; r < Rows; r++)
        {
            for (var c = 0; c < Cols; c++)
            {
                var p = Project(Nx(c), Ny(r), Nz(_values![r, c])).P;
                _hitPoints.Add((r, c, p));
                if (_trace is { } trace && trace[r, c] > 0)
                {
                    var radius = 2.5 + (8 * Math.Sqrt((double)trace[r, c] / maxTrace));
                    dc.DrawEllipse(new SolidColorBrush(Color.FromArgb(90, 0xFF, 0xFF, 0xFF)), new Pen(ChartColors.Text, 0.8), p, radius, radius);
                }
                if (_marked.Contains((r, c)))
                {
                    dc.DrawEllipse(ChartColors.Highlight, null, p, 4, 4);
                }
            }
        }

        // Title and color scale.
        Text(dc, $"{_title}   {_units}", 10, 6, ChartColors.Text, 12);
        Text(dc, "drag to rotate, double-click to reset", 10, 24, ChartColors.Subtle, 10);
        var barX = w - 34;
        var barTop = 30.0;
        var barH = Math.Max(40, h - 70);
        for (var i = 0; i < 40; i++)
        {
            var t = 1 - (i / 39.0);
            dc.DrawRectangle(new SolidColorBrush(ChartColors.Heat(t)), null, new Rect(barX, barTop + (barH * i / 40), 12, (barH / 40) + 0.6));
        }
        Text(dc, Fmt(max), barX - 4, barTop - 16, ChartColors.Subtle, 10, rightAlignTo: barX + 14);
        Text(dc, Fmt(min), barX - 4, barTop + barH + 2, ChartColors.Subtle, 10, rightAlignTo: barX + 14);
    }

    private (double Min, double Max) Range(bool includeStock)
    {
        var all = _values!.Cast<double>().Concat(includeStock ? _stock!.Cast<double>() : Enumerable.Empty<double>())
            .Concat(includeStock && _overlay is not null ? _overlay.Cast<double>() : Enumerable.Empty<double>()).Where(v => !double.IsNaN(v)).ToList();
        var min = all.Count == 0 ? 0 : all.Min();
        var max = all.Count == 0 ? 1 : all.Max();
        if (max - min < 1e-9)
        {
            var pad = Math.Abs(max) > 1e-9 ? Math.Abs(max) * 0.1 : 1;
            return (min - pad, max + pad);
        }
        var margin = (max - min) * 0.05;
        return (min - margin, max + margin);
    }

    private static double AxisAt(IReadOnlyList<double> axis, int i) => axis.Count > i ? axis[i] : i;

    private static void DrawPolyline(DrawingContext dc, Pen pen, IEnumerable<Point> points)
    {
        var list = points.ToList();
        if (list.Count < 2)
        {
            return;
        }
        var g = new StreamGeometry();
        using (var ctx = g.Open())
        {
            ctx.BeginFigure(list[0], false, false);
            ctx.PolyLineTo(list.Skip(1).ToList(), true, true);
        }
        g.Freeze();
        dc.DrawGeometry(null, pen, g);
    }

    private static string Fmt(double v) =>
        double.IsNaN(v) ? "-" : Math.Abs(v) >= 1000 ? v.ToString("0", CultureInfo.CurrentCulture)
        : Math.Abs(v) >= 10 ? v.ToString("0.#", CultureInfo.CurrentCulture)
        : v.ToString("0.###", CultureInfo.CurrentCulture);

    private FormattedText Format(string text, Brush brush, double size) =>
        new(text, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, new Typeface("Segoe UI"), size, brush, VisualTreeHelper.GetDpi(this).PixelsPerDip);

    private void Text(DrawingContext dc, string text, double x, double y, Brush brush, double size, double? rightAlignTo = null)
    {
        var ft = Format(text, brush, size);
        dc.DrawText(ft, new Point(rightAlignTo is { } r ? r - ft.Width : x, y));
    }
}
