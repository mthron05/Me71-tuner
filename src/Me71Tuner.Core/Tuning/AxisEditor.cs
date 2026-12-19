using Me71Tuner.Core.Rom;
using Me71Tuner.Core.Xdf;

namespace Me71Tuner.Core.Tuning;

/// <summary>A map that reads an axis, and on which side.</summary>
public sealed record AxisUser(string Map, bool IsXAxis);

/// <summary>What an axis change did.</summary>
/// <param name="Values">The axis values actually stored (after rounding to what the ECU can hold).</param>
/// <param name="Users">Every map that reads this axis (they all change, because the ECU stores the axis once).</param>
/// <param name="Reinterpolated">Maps whose values were re-interpolated onto the new axis.</param>
/// <param name="Notes">Anything the user should know, e.g. maps that couldn't be re-interpolated.</param>
public sealed record AxisEditResult(IReadOnlyList<double> Values, IReadOnlyList<AxisUser> Users, IReadOnlyList<string> Reinterpolated, IReadOnlyList<string> Notes);

/// <summary>
/// Changing a breakpoint axis. In ME7 an axis is stored once and shared by every map that points at it, so
/// changing it changes where all of those maps' values apply. With re-interpolation on, each of those maps gets
/// new values read off its old surface at the new breakpoints, so the engine sees the same numbers it did before
/// at every operating point inside the old range (values beyond the old range hold the last value, as the ECU does).
/// </summary>
public static class AxisEditor
{
    /// <summary>Maps (available ones) that use the axis stored at <paramref name="axis"/>.</summary>
    public static IReadOnlyList<AxisUser> Users(TuneSession session, EmbeddedData axis)
    {
        var users = new List<AxisUser>();
        foreach (var map in session.Maps.Where(m => m.IsAvailable))
        {
            var t = map.Table!;
            if (t.XAxis?.Data is { } x && x.Address == axis.Address)
            {
                users.Add(new AxisUser(map.Map.Name, true));
            }
            if (t.YAxis?.Data is { } y && y.Address == axis.Address)
            {
                users.Add(new AxisUser(map.Map.Name, false));
            }
        }
        return users;
    }

    /// <summary>The stored axis of a map, or null when it's fixed labels (not editable).</summary>
    public static XdfAxis? Axis(TuneSession session, string map, bool xAxis)
    {
        var t = session.Get(map).Table;
        var axis = xAxis ? t?.XAxis : t?.YAxis;
        return axis?.Data is null ? null : axis;
    }

    /// <summary>Sets a map's X or Y axis to new values (real units, one per breakpoint).</summary>
    public static AxisEditResult SetMapAxis(TuneSession session, string map, bool xAxis, IReadOnlyList<double> values, bool reinterpolate)
    {
        var axis = Axis(session, map, xAxis) ?? throw new InvalidOperationException($"{map} has no stored {(xAxis ? "X" : "Y")} axis to change.");
        return Set(session, axis.Data!, axis.Math, values, reinterpolate);
    }

    /// <summary>
    /// When <paramref name="table"/> is itself an axis that maps read (XDFs often list axes as separate entries),
    /// sets one of its values through the axis path so connected maps follow. Returns null when it isn't an axis.
    /// </summary>
    public static AxisEditResult? SetAxisTableCell(TuneSession session, XdfTable table, int index, double value, bool reinterpolate)
    {
        if (Users(session, table.Data).Count == 0 || table.Rows != 1 && table.Columns != 1)
        {
            return null;
        }
        var count = table.Rows * table.Columns;
        var values = Enumerable.Range(0, count)
            .Select(i => table.Math.Evaluate(session.Working.ReadRaw(table.Data, table.Rows == 1 ? 0 : i, table.Rows == 1 ? i : 0)))
            .ToArray();
        values[index] = value;
        return Set(session, table.Data, table.Math, values, reinterpolate, table);
    }

    /// <summary>Sets a stored axis (by its data) to new values; every map that reads it follows.</summary>
    public static AxisEditResult SetStored(TuneSession session, EmbeddedData data, Expression math, IReadOnlyList<double> values, bool reinterpolate) =>
        Set(session, data, math, values, reinterpolate);

    private static AxisEditResult Set(TuneSession session, EmbeddedData data, Expression math, IReadOnlyList<double> values, bool reinterpolate, XdfTable? asTable = null)
    {
        var count = asTable is null ? data.Columns : asTable.Rows * asTable.Columns;
        if (values.Count != count)
        {
            throw new ArgumentException($"The axis has {count} points; {values.Count} values were given.");
        }
        var raw = values.Select(v => MapValues.ToRaw(math, data, v)).ToArray();
        var stored = raw.Select(r => math.Evaluate(r)).ToArray();
        for (var i = 1; i < stored.Length; i++)
        {
            if (!(stored[i] > stored[i - 1]))
            {
                throw new ArgumentException(
                    $"Axis values must rise from one point to the next (point {i + 1}: {stored[i]:G6} is not above {stored[i - 1]:G6}). The ECU's lookup needs a rising axis.");
            }
        }

        var users = Users(session, data);
        var notes = new List<string>();

        // Snapshot every user's surface on its current axes before anything moves.
        var snapshots = new List<(string Map, double[,] Values, IReadOnlyList<double> X, IReadOnlyList<double> Y)>();
        if (reinterpolate)
        {
            foreach (var name in users.Select(u => u.Map).Distinct())
            {
                var t = session.Get(name).Table!;
                if (t.Data.Address == data.Address)
                {
                    continue;
                }
                snapshots.Add((name, session.ReadWorking(name), session.XAxis(name), session.YAxis(name)));
            }
        }

        for (var i = 0; i < raw.Length; i++)
        {
            if (asTable is null)
            {
                session.Working.WriteRaw(data, 0, i, raw[i]);
            }
            else
            {
                session.Working.WriteRaw(data, asTable.Rows == 1 ? 0 : i, asTable.Rows == 1 ? i : 0, raw[i]);
            }
        }

        var done = new List<string>();
        foreach (var (name, old, oldX, oldY) in snapshots)
        {
            if (!Rising(oldX) || !Rising(oldY))
            {
                notes.Add($"{name}: its old axis wasn't rising, so its values were left as they are.");
                continue;
            }
            var newX = session.XAxis(name);
            var newY = session.YAxis(name);
            var rows = old.GetLength(0);
            var cols = old.GetLength(1);
            var changed = false;
            for (var r = 0; r < rows; r++)
            {
                for (var c = 0; c < cols; c++)
                {
                    var v = Interpolate(old, oldX, oldY, rows == 1 ? oldY.ElementAtOrDefault(0) : newY[r], newX[c]);
                    if (Math.Abs(v - old[r, c]) > 1e-9)
                    {
                        try
                        {
                            session.SetValue(name, r, c, v);
                            changed = true;
                        }
                        catch (ArgumentOutOfRangeException)
                        {
                            notes.Add($"{name}: a re-interpolated value ({v:G6}) didn't fit, so that cell was left as it was.");
                        }
                    }
                }
            }
            if (changed)
            {
                done.Add(name);
            }
        }
        return new AxisEditResult(stored, users, done, notes);
    }

    private static bool Rising(IReadOnlyList<double> axis)
    {
        for (var i = 1; i < axis.Count; i++)
        {
            if (!(axis[i] > axis[i - 1]))
            {
                return false;
            }
        }
        return true;
    }

    /// <summary>Bilinear lookup on a grid with rising axes, holding the edge values outside the range (as ME7 does).</summary>
    internal static double Interpolate(double[,] grid, IReadOnlyList<double> x, IReadOnlyList<double> y, double atY, double atX)
    {
        var rows = grid.GetLength(0);
        var cols = grid.GetLength(1);
        var (c0, c1, fx) = Locate(x, cols, atX);
        var (r0, r1, fy) = rows == 1 ? (0, 0, 0.0) : Locate(y, rows, atY);
        var top = grid[r0, c0] + ((grid[r0, c1] - grid[r0, c0]) * fx);
        var bottom = grid[r1, c0] + ((grid[r1, c1] - grid[r1, c0]) * fx);
        return top + ((bottom - top) * fy);
    }

    private static (int Lo, int Hi, double Fraction) Locate(IReadOnlyList<double> axis, int count, double at)
    {
        if (count == 1 || axis.Count < count)
        {
            return (0, 0, 0);
        }
        if (at <= axis[0])
        {
            return (0, 0, 0);
        }
        if (at >= axis[count - 1])
        {
            return (count - 1, count - 1, 0);
        }
        var i = 0;
        while (i < count - 2 && at > axis[i + 1])
        {
            i++;
        }
        return (i, i + 1, (at - axis[i]) / (axis[i + 1] - axis[i]));
    }
}
