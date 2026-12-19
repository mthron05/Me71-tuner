using System.Globalization;
using System.Text;

namespace Me71Tuner.Core.Tuning;

public enum InterpolateDirection
{
    /// <summary>Along each row, between the first and last selected column.</summary>
    Rows,

    /// <summary>Along each column, between the first and last selected row.</summary>
    Columns,

    /// <summary>Bilinear across the selected block, from its four corners.</summary>
    Both,
}

/// <summary>One cell's change from a range operation.</summary>
public sealed record CellChange(int Row, int Col, double Old, double New);

/// <summary>
/// Range editing for one map, like TunerPro's table tools: set, add, change by %, interpolate and smooth a block of
/// cells. Every write goes through the session, so values are rounded to what the ECU can store. Interpolation uses
/// the axis breakpoints (not just cell positions) when the axis rises.
/// </summary>
public static class MapEditing
{
    public static IReadOnlyList<CellChange> Set(TuneSession session, string map, IEnumerable<(int Row, int Col)> cells, double value) =>
        Apply(session, map, cells, (_, _, _) => value);

    public static IReadOnlyList<CellChange> Add(TuneSession session, string map, IEnumerable<(int Row, int Col)> cells, double delta) =>
        Apply(session, map, cells, (_, _, v) => v + delta);

    public static IReadOnlyList<CellChange> Percent(TuneSession session, string map, IEnumerable<(int Row, int Col)> cells, double percent)
    {
        if (percent <= -100)
        {
            throw new ArgumentException("The change must be above -100%.");
        }
        return Apply(session, map, cells, (_, _, v) => v * (1 + (percent / 100)));
    }

    public static IReadOnlyList<CellChange> Interpolate(TuneSession session, string map, IEnumerable<(int Row, int Col)> cells, InterpolateDirection direction)
    {
        var list = cells.Distinct().ToList();
        if (list.Count < 2)
        {
            throw new ArgumentException("Select at least two cells to interpolate between.");
        }
        var r0 = list.Min(c => c.Row);
        var r1 = list.Max(c => c.Row);
        var c0 = list.Min(c => c.Col);
        var c1 = list.Max(c => c.Col);
        var values = session.ReadWorking(map);
        var x = Positions(session.XAxis(map), values.GetLength(1));
        var y = Positions(session.YAxis(map), values.GetLength(0));
        double Fx(int c) => c1 == c0 ? 0 : (x[c] - x[c0]) / (x[c1] - x[c0]);
        double Fy(int r) => r1 == r0 ? 0 : (y[r] - y[r0]) / (y[r1] - y[r0]);

        if (direction == InterpolateDirection.Rows && c1 == c0)
        {
            throw new ArgumentException("Select cells across at least two columns to interpolate along rows.");
        }
        if (direction == InterpolateDirection.Columns && r1 == r0)
        {
            throw new ArgumentException("Select cells across at least two rows to interpolate along columns.");
        }
        if (direction == InterpolateDirection.Both && (r1 == r0 || c1 == c0))
        {
            direction = r1 == r0 ? InterpolateDirection.Rows : InterpolateDirection.Columns;
        }

        var block = new List<(int, int)>();
        for (var r = r0; r <= r1; r++)
        {
            for (var c = c0; c <= c1; c++)
            {
                block.Add((r, c));
            }
        }
        return Apply(session, map, block, (r, c, _) => direction switch
        {
            InterpolateDirection.Rows => Lerp(values[r, c0], values[r, c1], Fx(c)),
            InterpolateDirection.Columns => Lerp(values[r0, c], values[r1, c], Fy(r)),
            _ => Lerp(Lerp(values[r0, c0], values[r0, c1], Fx(c)), Lerp(values[r1, c0], values[r1, c1], Fx(c)), Fy(r)),
        });
    }

    /// <summary>Blends each selected cell toward the average of its neighbours: 0 changes nothing, 1 is a full average.</summary>
    public static IReadOnlyList<CellChange> Smooth(TuneSession session, string map, IEnumerable<(int Row, int Col)> cells, double strength)
    {
        if (strength is < 0 or > 1)
        {
            throw new ArgumentException("Smoothing strength must be between 0 and 1.");
        }
        var values = session.ReadWorking(map);
        var rows = values.GetLength(0);
        var cols = values.GetLength(1);
        return Apply(session, map, cells, (r, c, v) =>
        {
            double sum = 0;
            var n = 0;
            for (var dr = -1; dr <= 1; dr++)
            {
                for (var dc = -1; dc <= 1; dc++)
                {
                    var rr = r + dr;
                    var cc = c + dc;
                    if ((dr != 0 || dc != 0) && rr >= 0 && rr < rows && cc >= 0 && cc < cols)
                    {
                        sum += values[rr, cc];
                        n++;
                    }
                }
            }
            return n == 0 ? v : ((1 - strength) * v) + (strength * (sum / n));
        });
    }

    /// <summary>Every cell of the rows (or columns) that the selection touches.</summary>
    public static IReadOnlyList<(int Row, int Col)> WholeRows(TuneSession session, string map, IEnumerable<(int Row, int Col)> cells)
    {
        var cols = session.ReadWorking(map).GetLength(1);
        return cells.Select(c => c.Row).Distinct().SelectMany(r => Enumerable.Range(0, cols).Select(c => (r, c))).ToList();
    }

    public static IReadOnlyList<(int Row, int Col)> WholeColumns(TuneSession session, string map, IEnumerable<(int Row, int Col)> cells)
    {
        var rows = session.ReadWorking(map).GetLength(0);
        return cells.Select(c => c.Col).Distinct().SelectMany(c => Enumerable.Range(0, rows).Select(r => (r, c))).ToList();
    }

    /// <summary>Tab-separated text of the selection's bounding block (cells outside the selection are left empty), for Excel.</summary>
    public static string ToTsv(double[,] values, IEnumerable<(int Row, int Col)> cells, int decimals)
    {
        var list = cells.Distinct().ToList();
        if (list.Count == 0)
        {
            return "";
        }
        var set = list.ToHashSet();
        var format = "F" + Math.Clamp(decimals, 0, 6).ToString(CultureInfo.InvariantCulture);
        var sb = new StringBuilder();
        for (var r = list.Min(c => c.Row); r <= list.Max(c => c.Row); r++)
        {
            var line = new List<string>();
            for (var c = list.Min(x => x.Col); c <= list.Max(x => x.Col); c++)
            {
                line.Add(set.Contains((r, c)) ? values[r, c].ToString(format, CultureInfo.CurrentCulture) : "");
            }
            sb.Append(string.Join('\t', line)).Append("\r\n");
        }
        return sb.ToString();
    }

    /// <summary>Reads a pasted block (tabs, commas or semicolons between cells; one row per line). Empty cells are null.</summary>
    public static double?[,] ParseBlock(string text)
    {
        var lines = text.Replace("\r\n", "\n").Split('\n').Select(l => l.TrimEnd('\r')).ToList();
        while (lines.Count > 0 && string.IsNullOrWhiteSpace(lines[^1]))
        {
            lines.RemoveAt(lines.Count - 1);
        }
        if (lines.Count == 0)
        {
            throw new ArgumentException("The clipboard has no values.");
        }
        var separator = lines.Any(l => l.Contains('\t')) ? new[] { '\t' } : lines.Any(l => l.Contains(';')) ? new[] { ';' } : new[] { ',' };
        var split = lines.Select(l => l.Split(separator)).ToList();
        var width = split.Max(s => s.Length);
        var block = new double?[split.Count, width];
        for (var r = 0; r < split.Count; r++)
        {
            for (var c = 0; c < split[r].Length; c++)
            {
                var cell = split[r][c].Trim();
                if (cell.Length == 0)
                {
                    continue;
                }
                if (!double.TryParse(cell, NumberStyles.Float, CultureInfo.CurrentCulture, out var v)
                    && !double.TryParse(cell, NumberStyles.Float, CultureInfo.InvariantCulture, out v))
                {
                    throw new ArgumentException($"\"{cell}\" (row {r + 1}, column {c + 1}) isn't a number.");
                }
                block[r, c] = v;
            }
        }
        return block;
    }

    /// <summary>Pastes a block with its top-left at (row, col). Cells past the map's edge are skipped and counted.</summary>
    public static (IReadOnlyList<CellChange> Changes, int Skipped) Paste(TuneSession session, string map, double?[,] block, int row, int col)
    {
        var values = session.ReadWorking(map);
        var targets = new List<(int, int)>();
        var skipped = 0;
        for (var r = 0; r < block.GetLength(0); r++)
        {
            for (var c = 0; c < block.GetLength(1); c++)
            {
                if (block[r, c] is null)
                {
                    continue;
                }
                if (row + r >= values.GetLength(0) || col + c >= values.GetLength(1))
                {
                    skipped++;
                    continue;
                }
                targets.Add((row + r, col + c));
            }
        }
        var changes = Apply(session, map, targets, (r, c, _) => block[r - row, c - col]!.Value);
        return (changes, skipped);
    }

    /// <summary>One map as CSV with its axes: first row is the X axis, first column the Y axis.</summary>
    public static string ToCsv(TuneSession session, string map)
    {
        session.TryGetTable(map, out var table);
        var values = session.ReadWorking(map);
        var x = session.XAxis(map);
        var y = session.YAxis(map);
        static string F(double v) => v.ToString("0.######", CultureInfo.InvariantCulture);
        var sb = new StringBuilder();
        sb.Append(Csv(map)).Append(',').Append(Csv($"{table.Units} (rows: {table.YAxis?.Units}, columns: {table.XAxis?.Units})")).Append("\r\n");
        sb.Append(',').Append(string.Join(',', Enumerable.Range(0, table.Columns).Select(c => c < x.Count ? F(x[c]) : c.ToString(CultureInfo.InvariantCulture)))).Append("\r\n");
        for (var r = 0; r < table.Rows; r++)
        {
            sb.Append(table.Rows > 1 && r < y.Count ? F(y[r]) : "");
            for (var c = 0; c < table.Columns; c++)
            {
                sb.Append(',').Append(F(values[r, c]));
            }
            sb.Append("\r\n");
        }
        return sb.ToString();
    }

    private static string Csv(string text) => "\"" + text.Replace("\"", "\"\"") + "\"";

    private static double Lerp(double a, double b, double t) => a + ((b - a) * t);

    /// <summary>Axis breakpoints when they rise strictly; otherwise plain cell positions.</summary>
    private static double[] Positions(IReadOnlyList<double> axis, int count)
    {
        var rising = axis.Count >= count && count > 0
            && Enumerable.Range(1, count - 1).All(i => axis[i] > axis[i - 1]) && axis.Take(count).All(v => !double.IsNaN(v));
        return Enumerable.Range(0, count).Select(i => rising ? axis[i] : i).ToArray();
    }

    private static List<CellChange> Apply(TuneSession session, string map, IEnumerable<(int Row, int Col)> cells, Func<int, int, double, double> f)
    {
        var values = session.ReadWorking(map);
        var changes = new List<CellChange>();
        foreach (var (r, c) in cells.Distinct().ToList())
        {
            if (r < 0 || c < 0 || r >= values.GetLength(0) || c >= values.GetLength(1))
            {
                continue;
            }
            var old = values[r, c];
            var target = f(r, c, old);
            if (double.IsNaN(target) || double.IsInfinity(target))
            {
                continue;
            }
            var stored = session.SetValue(map, r, c, target);
            if (Math.Abs(stored - old) > 1e-12)
            {
                changes.Add(new CellChange(r, c, old, stored));
            }
        }
        return changes;
    }
}
